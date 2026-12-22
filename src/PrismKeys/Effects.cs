namespace PrismKeys;

/// <summary>Anything that can colour the keys. Render is called from the player thread.</summary>
public interface ILightSource
{
    /// <param name="time">Seconds since the source started, already scaled by the user's speed.</param>
    void Render(double time, Span<Rgb> keys);
}

/// <summary>Sources that respond to key presses. The player only watches the keys while one of these is active.</summary>
public interface IKeyReactive { void KeyPressed(int key); }

public enum EffectGroup { PlayByThemselves, ReactToKeys }

public abstract class KeyEffect : ILightSource, System.ComponentModel.INotifyPropertyChanged
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    public abstract string About { get; }
    public virtual (string Label, Rgb Default)[] ColorSlots => Array.Empty<(string, Rgb)>();

    bool favorite;
    public bool Favorite
    {
        get => favorite;
        set { if (favorite == value) return; favorite = value; PropertyChanged?.Invoke(this, new(nameof(Favorite))); } // the star on the card follows
    }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The heading it is listed under, in this order.</summary>
    public EffectGroup Group => this is IKeyReactive ? EffectGroup.ReactToKeys : EffectGroup.PlayByThemselves;
    public override string ToString() => Name; // what screen readers say

    public double Speed = 1;
    public Rgb[] Colors;

    protected KeyEffect() => Colors = DefaultColors();
    public Rgb[] DefaultColors() => ColorSlots.Select(s => s.Default).ToArray();

    public abstract void Render(double time, Span<Rgb> keys);

    public static KeyEffect[] CreateAll() =>
        new KeyEffect[]
        {
            new ChristmasWave(), new TwinkleLights(), new Snow(), new Fireworks(),
            new RainbowWave(), new Vortex(), new Aurora(), new Plasma(), new TwinWaves(),
            new Sunrise(), new Eclipse(), new Rain(), new Fire(), new Fireplace(), new Stars(), new Pulse(), new Heartbeat(), new Love(), new Scanner(), new BrokenNeon(), new DiscoBall(), new BouncingBall(), new Snake(), new Clock(), new Weather(), new ScreenColors(), new Equalizer(), new MusicPulse(),
            new Ripple(), new ColorWaves(), new KeyTrails(), new Crossfire(), new Lightning(), new DarkLightning(), new Sparks(), new PaintSplash(), new SoapBubbles(), new Magnet(),
            new Water(), new Gravity(), new BlackHoles(), new HeatMap(), new TodaysMap(), new Eraser(), new ExplosiveEnter(), new WordTrail(), new Speedometer(),
        };

    /// <summary>Fractional part, always in [0, 1).</summary>
    protected static double Frac(double v) => v - Math.Floor(v);
}

/// <summary>
/// Measured frame by frame from a video of a Christmas wave on another keyboard: bands leave a diagonal line
/// that runs from the F row down to the arrows and travel outwards on both sides. One cycle is 68.5 frames at 30 fps.
/// </summary>
public sealed class ChristmasWave : KeyEffect
{
    public const double Period = 68.5 / 30;
    const double AxisTop = 6.5, AxisSlope = 8.0 / 5.25; // F5/F6 at the top, the Down arrow at the bottom, on the F75; other sizes stretch it
    const double CyclesPerKey = 0.0265;

    // Position in the cycle -> colour slot (0 red, 1 green, 2 white)
    static readonly (double At, int Slot)[] Stops =
        { (0, 2), (.26, 2), (.335, 0), (.47, 1), (.635, 0), (.81, 1), (.94, 0), (1, 2) };

    public override string Id => "christmas";
    public override string Name => Lang.T("Christmas wave", "Val de Crăciun");
    public override string About => Lang.T("Red, green and white bands flowing diagonally, both ways.", "Benzi roșii, verzi și albe care curg pe diagonală, în ambele părți.");
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("First band", "Prima bandă"), new Rgb(255, 0, 0)), (Lang.T("Second band", "A doua bandă"), new Rgb(0, 255, 0)), (Lang.T("Gap between them", "Pauza dintre ele"), new Rgb(255, 255, 255)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        double across = Keys.Current.Across, slope = AxisSlope * across / Keys.Current.Down;
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double distance = Math.Abs(k.CenterX - slope * (k.CenterY - .5) - AxisTop * across);
            keys[i] = At(Frac(time / Period - distance * CyclesPerKey));
        }
    }

    Rgb At(double p)
    {
        int s = 1;
        while (Stops[s].At < p) s++;
        var (a, b) = (Stops[s - 1], Stops[s]);
        return Rgb.Lerp(Colors[a.Slot], Colors[b.Slot], (p - a.At) / (b.At - a.At));
    }
}

public sealed class RainbowWave : KeyEffect
{
    public override string Id => "wave";
    public override string Name => Lang.T("Rainbow wave", "Val curcubeu");
    public override string About => Lang.T("Every color passes from left to right.", "Toate culorile trec de la stânga la dreapta.");

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            keys[i] = Rgb.FromHue((k.CenterX + k.CenterY * .5) / 18 - time / 3);
        }
    }
}

public sealed class Rain : KeyEffect
{
    const double Tail = 3.2;
    readonly Random random = new();
    readonly List<(double X, double Y, double Speed)> drops = new();
    double last, nextDrop;

    public override string Id => "rain";
    public override string Name => Lang.T("Rain", "Ploaie");
    public override string About => Lang.T("Drops falling in columns, leaving a trail.", "Picături care cad pe coloane, cu urmă în spate.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Drops", "Picături"), new Rgb(40, 140, 255)), (Lang.T("Background", "Fundal"), new Rgb(0, 0, 14)) };

    public override void Render(double time, Span<Rgb> keys)
    {
        double dt = Math.Clamp(time - last, 0, .2);
        if (time < last) nextDrop = 0;
        last = time;
        for (nextDrop -= dt; nextDrop <= 0; nextDrop += (.05 + random.NextDouble() * .12) / Keys.Current.Across)
            drops.Add((random.NextDouble() * Keys.Width, -.5, 5 + random.NextDouble() * 4));
        for (int d = drops.Count - 1; d >= 0; d--)
        {
            var drop = drops[d];
            drop.Y += drop.Speed * dt;
            if (drop.Y > Keys.Height + Tail) drops.RemoveAt(d); else drops[d] = drop;
        }

        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double level = 0;
            foreach (var drop in drops)
            {
                double behind = drop.Y - k.CenterY;
                if (drop.X < k.X || drop.X >= k.X + k.W || behind < -.5 || behind > Tail) continue;
                level = Math.Max(level, 1 - Math.Max(0, behind) / Tail);
            }
            keys[i] = Rgb.Lerp(Colors[1], Colors[0], level * level);
        }
    }
}

public sealed class Fire : KeyEffect
{
    static readonly Rgb[] Heat = { new(10, 0, 0), new(150, 8, 0), new(255, 50, 0), new(255, 130, 0), new(255, 210, 60) };

    public override string Id => "fire";
    public override string Name => Lang.T("Fire", "Foc");
    public override string About => Lang.T("Flames that start at the space bar and die out toward the F row.", "Flăcări care pornesc de la bara de spațiu și se sting spre rândul F.");

    public override void Render(double time, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double noise = .65 * Noise.At(k.CenterX * .55, k.CenterY * .6 + time * 2.6) + .35 * Noise.At(k.CenterX * 1.3 + 40, k.CenterY + time * 4.5);
            double heat = Math.Clamp(noise * 1.15 + (k.CenterY / Keys.Height - .5) * .75, 0, .999) * (Heat.Length - 1);
            keys[i] = Rgb.Lerp(Heat[(int)heat], Heat[(int)heat + 1], heat - (int)heat);
        }
    }
}

public sealed class Pulse : KeyEffect
{
    public override string Id => "pulse";
    public override string Name => Lang.T("Pulse", "Puls");
    public override string About => Lang.T("The whole keyboard fades slowly from one color to another and back.", "Toată tastatura trece încet de la o culoare la alta și înapoi.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Bright", "Aprins"), new Rgb(255, 40, 90)), (Lang.T("Dim", "Stins"), new Rgb(12, 0, 24)) };

    public override void Render(double time, Span<Rgb> keys) =>
        keys.Fill(Rgb.Lerp(Colors[1], Colors[0], .5 - .5 * Math.Cos(time * Math.PI * 2 / 3)));
}

public sealed class Ripple : KeyEffect, IKeyReactive
{
    const double Life = 1.3, Reach = 13;
    readonly object gate = new();
    readonly List<(int Key, double Start)> waves = new();
    double now;

    public override string Id => "ripple";
    public override string Name => Lang.T("Key ripple", "Undă din tastă");
    public override string About => Lang.T("Every key you press sends out a ring of light. Key presses are only used for the effect and are never saved.", "Fiecare tastă apăsată trimite un cerc de lumină. Tastele sunt folosite doar pentru efect, nu se salvează nicăieri.");
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Ripple", "Undă"), new Rgb(0, 230, 200)), (Lang.T("Background", "Fundal"), new Rgb(6, 4, 20)) };

    public void KeyPressed(int key)
    {
        lock (gate)
        {
            if (waves.Count >= 24) waves.RemoveAt(0);
            waves.Add((key, now));
        }
    }

    public override void Render(double time, Span<Rgb> keys)
    {
        lock (gate)
        {
            now = time;
            waves.RemoveAll(w => time - w.Start > Life || w.Start > time);
            for (int i = 0; i < keys.Length; i++)
            {
                var k = Keys.All[i];
                double level = 0;
                foreach (var w in waves)
                {
                    var from = Keys.All[w.Key];
                    double age = (time - w.Start) / Life;
                    double distance = Math.Sqrt(Math.Pow(k.CenterX - from.CenterX, 2) + Math.Pow(k.CenterY - from.CenterY, 2));
                    double ring = 1 - Math.Abs(distance - age * Reach) / 1.5;
                    level = Math.Max(level, ring * (1 - age));
                }
                keys[i] = Rgb.Lerp(Colors[1], Colors[0], level);
            }
        }
    }
}

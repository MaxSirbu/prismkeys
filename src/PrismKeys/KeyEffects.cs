namespace PrismKeys;

/// <summary>
/// For effects driven by key presses. Presses arrive from other threads, wait in a queue and are handed to the effect
/// at the next frame; nothing is kept beyond what the effect is still drawing.
/// </summary>
public abstract class ReactiveEffect : SteppedEffect, IKeyReactive
{
    readonly Queue<int> pressed = new();

    protected static string Privacy => Lang.T(" Key presses are only used for the effect and are never saved.",
        " Tastele sunt folosite doar pentru efect, nu se salvează nicăieri.");

    public void KeyPressed(int key) { lock (pressed) if (pressed.Count < 100) pressed.Enqueue(key); }

    protected sealed override void Restart()
    {
        lock (pressed) pressed.Clear();
        Clear();
    }

    protected sealed override void Step(double time, double dt, Span<Rgb> keys)
    {
        while (true)
        {
            int key;
            lock (pressed) if (!pressed.TryDequeue(out key)) break;
            Pressed(key, time);
        }
        Draw(time, dt, keys);
    }

    protected abstract void Clear();
    protected abstract void Pressed(int key, double time);
    protected abstract void Draw(double time, double dt, Span<Rgb> keys);

    protected static double Distance(LedKey a, LedKey b) =>
        Math.Sqrt((a.CenterX - b.CenterX) * (a.CenterX - b.CenterX) + (a.CenterY - b.CenterY) * (a.CenterY - b.CenterY));
}

public sealed class KeyTrails : ReactiveEffect
{
    readonly double[] glow = new double[Keys.Count], hue = new double[Keys.Count];
    double nextHue;

    public override string Id => "trails";
    public override string Name => Lang.T("Key trails", "Urme de taste");
    public override string About => Lang.T("Every key you press lights up in a different color and slowly fades.",
        "Fiecare tastă apăsată se aprinde în altă culoare și se stinge încet.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Background", "Fundal"), new Rgb(3, 3, 8)) };

    protected override void Clear() => Array.Clear(glow);

    protected override void Pressed(int key, double time)
    {
        nextHue += .085;
        for (int i = 0; i < glow.Length; i++)
        {
            double near = i == key ? 1 : .35 * Math.Max(0, 1 - Distance(Keys.All[i], Keys.All[key]) / 1.8);
            if (near > glow[i]) (glow[i], hue[i]) = (near, nextHue);
        }
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = Rgb.Lerp(Colors[0], Rgb.FromHue(hue[i]), glow[i]);
            glow[i] *= Math.Exp(-dt * 1.1);
        }
    }
}

public sealed class Crossfire : ReactiveEffect
{
    const double Life = .9;
    readonly List<(int Key, double Start)> shots = new();

    public override string Id => "crossfire";
    public override string Name => Lang.T("Laser cross", "Cruce laser");
    public override string About => Lang.T("Every key you press shoots light along its row and its column.",
        "Fiecare tastă apăsată trimite lumină pe rândul și pe coloana ei.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Beam", "Rază"), new Rgb(255, 0, 90)), (Lang.T("Background", "Fundal"), new Rgb(0, 2, 16)) };

    protected override void Clear() => shots.Clear();
    protected override void Pressed(int key, double time) => shots.Add((key, time));

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        shots.RemoveAll(s => time - s.Start >= Life);
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double level = 0;
            foreach (var (key, start) in shots)
            {
                var from = Keys.All[key];
                double age = time - start, away;
                if (Keys.Current.RowOf[i] == Keys.Current.RowOf[key]) away = Math.Abs(k.CenterX - from.CenterX) / 24;
                else if (Math.Abs(k.CenterX - from.CenterX) <= k.W / 2 + .01) away = Math.Abs(k.CenterY - from.CenterY) / 12;
                else continue;
                double since = age - away; // seconds since the beam got here
                if (since >= 0) level = Math.Max(level, Math.Exp(-since * 4.5) * Math.Min(1, (Life - age) * 5));
            }
            keys[i] = Rgb.Lerp(Colors[1], Rgb.Lerp(Colors[0], new Rgb(255, 255, 255), Math.Max(0, level - .75) * 2), level);
        }
    }
}

public sealed class PaintSplash : ReactiveEffect
{
    readonly Random random = new();
    readonly Rgb[] shown = new Rgb[Keys.Count], next = new Rgb[Keys.Count];
    readonly double[] wet = new double[Keys.Count], due = new double[Keys.Count];
    double hue;

    public override string Id => "paint";
    public override string Name => Lang.T("Paint splash", "Stropi de vopsea");
    public override string About => Lang.T("Every key you press throws a splash of paint over the keys around it. It dries slowly.",
        "Fiecare tastă apăsată împroașcă vopsea pe tastele din jur. Se usucă încet.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[] { (Lang.T("Canvas", "Pânză"), new Rgb(5, 4, 8)) };

    protected override void Clear()
    {
        Array.Clear(shown);
        Array.Clear(next);
        Array.Clear(wet);
        Array.Fill(due, double.PositiveInfinity);
    }

    protected override void Pressed(int key, double time)
    {
        hue += .382; // golden ratio: neighbouring splashes never look alike
        var color = Rgb.FromHue(hue);
        for (int i = 0; i < next.Length; i++)
        {
            double away = Distance(Keys.All[i], Keys.All[key]) - (Keys.All[i].W - 1) / 2;
            if (i != key && away > 1.5 + random.NextDouble() * 1.4) continue; // ragged edge
            next[i] = color;
            due[i] = i == key ? time : time + away * .05;
        }
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            if (time >= due[i])
            {
                (shown[i], wet[i]) = (next[i], 1);
                due[i] = double.PositiveInfinity;
            }
            keys[i] = Rgb.Lerp(Colors[0], shown[i], wet[i]);
            wet[i] *= Math.Exp(-dt * .16);
        }
    }
}

public sealed class HeatMap : ReactiveEffect
{
    readonly double[] heat = new double[Keys.Count];

    public override string Id => "heat";
    public override string Name => Lang.T("Hot keys", "Taste încinse");
    public override string About => Lang.T("Keys heat up the more you press them, then cool down.",
        "Tastele se încălzesc cu cât le apeși mai des, apoi se răcesc.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Cold", "Rece"), new Rgb(0, 10, 70)), (Lang.T("Warm", "Cald"), new Rgb(255, 150, 0)), (Lang.T("Hot", "Fierbinte"), new Rgb(255, 0, 0)) };

    protected override void Clear() => Array.Clear(heat);

    protected override void Pressed(int key, double time)
    {
        for (int i = 0; i < heat.Length; i++)
            heat[i] = Math.Min(1, heat[i] + (i == key ? .3 : .12 * Math.Max(0, 1 - Distance(Keys.All[i], Keys.All[key]) / 2)));
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = heat[i] < .5 ? Rgb.Lerp(Colors[0], Colors[1], heat[i] * 2) : Rgb.Lerp(Colors[1], Colors[2], heat[i] * 2 - 1);
            heat[i] *= Math.Exp(-dt * .13);
        }
    }
}

public class Lightning : ReactiveEffect
{
    readonly Random random = new();
    readonly double[] bolt = new double[Keys.Count];
    double flash;

    public override string Id => "lightning";
    public override string Name => Lang.T("Lightning", "Fulger");
    public override string About => Lang.T("A bolt of lightning strikes every key you press, and the whole sky flashes.",
        "Un fulger lovește fiecare tastă apăsată, iar tot cerul se luminează.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Lightning", "Fulger"), new Rgb(190, 215, 255)), (Lang.T("Sky", "Cer"), new Rgb(5, 0, 30)) };

    /// <summary>How much of the flash reaches the sky, how bright a bolt starts, how fast it fades.</summary>
    protected virtual (double Flash, double Strength, double Fade) Storm => (.2, 1.7, 3.2);

    protected override void Clear()
    {
        Array.Clear(bolt);
        flash = 0;
    }

    /// <summary>Walks back from the key to the farther edge, one row at a time, wandering sideways.</summary>
    protected override void Pressed(int key, double time)
    {
        flash = 1;
        bolt[key] = 1;
        var rows = Keys.Current.Rows;
        int row = Keys.Current.RowOf[key], step = row < rows.Length / 2 ? 1 : -1;
        double x = Keys.All[key].CenterX;
        for (row += step; row >= 0 && row < rows.Length; row += step)
        {
            double to = Math.Clamp(x + (random.NextDouble() < .5 ? -1 : 1) * (.4 + random.NextDouble() * 1.9), .5, Math.Max(.5, Keys.Width - .5));
            double left = Math.Min(x, to), right = Math.Max(x, to);
            foreach (int i in rows[row])
                if (Keys.All[i].CenterX + Keys.All[i].W / 2 > left && Keys.All[i].CenterX - Keys.All[i].W / 2 < right) bolt[i] = 1;
            x = to;
        }
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        var storm = Storm;
        for (int i = 0; i < keys.Length; i++)
        {
            double flicker = .75 + .25 * Noise.Hash(i, (int)(time * 25));
            keys[i] = Rgb.Lerp(Colors[1], Colors[0], Math.Max(Math.Min(1, bolt[i] * storm.Strength) * flicker, flash * storm.Flash));
            bolt[i] *= Math.Exp(-dt * storm.Fade);
        }
        flash *= Math.Exp(-dt * 7);
    }
}

/// <summary>The same storm at night: the sky stays just bright enough to make out the keys.</summary>
public sealed class DarkLightning : Lightning
{
    public override string Id => "lightning-dark";
    public override string Name => Lang.T("Dark lightning", "Fulger în întuneric");
    public override string About => Lang.T("Lightning over a barely lit keyboard, so the bolts stand out.",
        "Fulgere peste o tastatură abia luminată, ca să iasă bine în evidență.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Lightning", "Fulger"), new Rgb(190, 215, 255)), (Lang.T("Sky", "Cer"), new Rgb(3, 3, 6)) };

    protected override (double Flash, double Strength, double Fade) Storm => (0, 2, 4);
}

public sealed class Sparks : ReactiveEffect
{
    readonly Random random = new();
    readonly List<(double X, double Y, double Vx, double Vy, double Age, double Life)> sparks = new();
    readonly double[] struck = new double[Keys.Count];

    public override string Id => "sparks";
    public override string Name => Lang.T("Sparks", "Scântei");
    public override string About => Lang.T("Sparks fly out of every key you press and fall as they die.",
        "Din fiecare tastă apăsată sar scântei, care cad în timp ce se sting.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Sparks", "Scântei"), new Rgb(255, 110, 0)), (Lang.T("Background", "Fundal"), new Rgb(8, 1, 0)) };

    protected override void Clear()
    {
        sparks.Clear();
        Array.Clear(struck);
    }

    protected override void Pressed(int key, double time)
    {
        struck[key] = 1;
        if (sparks.Count > 300) return;
        for (int n = 0; n < 12; n++)
        {
            double angle = (n + random.NextDouble()) / 12 * Math.PI * 2, speed = 5 + random.NextDouble() * 9;
            sparks.Add((Keys.All[key].CenterX, Keys.All[key].CenterY, Math.Cos(angle) * speed, Math.Sin(angle) * speed * .7 - 2, 0, .5 + random.NextDouble() * .7));
        }
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        for (int n = sparks.Count - 1; n >= 0; n--)
        {
            var s = sparks[n];
            s.Age += dt;
            if (s.Age >= s.Life) { sparks.RemoveAt(n); continue; }
            double drag = Math.Exp(-dt * 2);
            (s.Vx, s.Vy) = (s.Vx * drag, s.Vy * drag + 9 * dt);
            (s.X, s.Y) = (s.X + s.Vx * dt, s.Y + s.Vy * dt);
            sparks[n] = s;
        }
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double level = struck[i], white = struck[i];
            foreach (var s in sparks)
            {
                double across = Math.Max(0, Math.Abs(k.CenterX - s.X) - k.W / 2 + .5), down = k.CenterY - s.Y;
                double near = 1.25 - Math.Sqrt(across * across + down * down), left = 1 - s.Age / s.Life;
                if (near <= 0) continue;
                level = Math.Max(level, Math.Min(1, near * 1.3) * Math.Min(1, left * 1.5));
                white = Math.Max(white, near * (left - .5));
            }
            keys[i] = Rgb.Lerp(Colors[1], Rgb.Lerp(Colors[0], new Rgb(255, 255, 220), Math.Min(1, white)), level);
            struck[i] *= Math.Exp(-dt * 7);
        }
    }
}

public sealed class BlackHoles : ReactiveEffect
{
    const double Life = 2.2;
    readonly List<(int Key, double Start)> holes = new();

    public override string Id => "holes";
    public override string Name => Lang.T("Black holes", "Găuri negre");
    public override string About => Lang.T("Every key you press opens a dark hole in a moving rainbow, then it closes.",
        "Fiecare tastă apăsată deschide o gaură neagră într-un curcubeu în mișcare, apoi se închide la loc.") + Privacy;

    protected override void Clear() => holes.Clear();
    protected override void Pressed(int key, double time) => holes.Add((key, time));

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        holes.RemoveAll(h => time - h.Start >= Life);
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double light = 1;
            foreach (var (key, start) in holes)
            {
                double age = time - start, radius = 3 * Math.Min(1, age / .18) * (1 - Noise.Smooth(age / Life));
                double inside = Distance(k, Keys.All[key]) - radius;
                light = Math.Min(light, i == key && radius > .15 ? 0 : Math.Clamp(inside / .9 + .5, 0, 1));
            }
            keys[i] = Rgb.FromHue(k.CenterX * .05 + k.CenterY * .04 - time * .15).Scale(light);
        }
    }
}

public sealed class Speedometer : ReactiveEffect
{
    const double Window = 2, FullSpeed = 9; // seconds looked back; keys per second that fill the keyboard
    readonly Queue<double> recent = new();
    readonly double[] struck = new double[Keys.Count];
    double level, peak;

    public override string Id => "speedometer";
    public override string Name => Lang.T("Speedometer", "Vitezometru");
    public override string About => Lang.T("The faster you type, the more the keyboard fills up. A white line marks your recent best.",
        "Cu cât scrii mai repede, cu atât se umple mai mult tastatura. O linie albă arată cel mai bun nivel recent.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
    {
        (Lang.T("Slow", "Încet"), new Rgb(0, 255, 40)), (Lang.T("Medium", "Mediu"), new Rgb(255, 190, 0)),
        (Lang.T("Fast", "Repede"), new Rgb(255, 0, 0)), (Lang.T("Background", "Fundal"), new Rgb(0, 4, 10)),
    };

    protected override void Clear()
    {
        recent.Clear();
        Array.Clear(struck);
        level = peak = 0;
    }

    protected override void Pressed(int key, double time)
    {
        recent.Enqueue(time);
        struck[key] = 1;
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        while (recent.Count > 0 && time - recent.Peek() > Window) recent.Dequeue();
        double target = Math.Min(1, recent.Count / Window / FullSpeed);
        level += (target - level) * (1 - Math.Exp(-dt * 5));
        peak = Math.Max(level, peak - dt * .07);
        double edge = level * Keys.Width, mark = peak * Keys.Width;
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double at = k.CenterX / Keys.Width, left = k.CenterX - k.W / 2;
            var color = at < .5 ? Rgb.Lerp(Colors[0], Colors[1], at * 2) : Rgb.Lerp(Colors[1], Colors[2], at * 2 - 1);
            color = Rgb.Lerp(Colors[3], color, Math.Clamp((edge - left) / k.W, 0, 1));
            if (peak > .02 && mark >= left && mark < left + k.W) color = Rgb.Lerp(color, new Rgb(255, 255, 255), .75);
            keys[i] = Rgb.Lerp(color, new Rgb(255, 255, 255), struck[i]);
            struck[i] *= Math.Exp(-dt * 8);
        }
    }
}

/// <summary>A small pool simulated on a grid of half-key cells, so waves bounce off the edges and cross each other.</summary>
public sealed class Water : ReactiveEffect
{
    const double Cell = .5, Tick = 1 / 60.0, WaveSpeed = 6.5;
    readonly int W, H;
    readonly double[,] height, speed;
    double owed;

    public Water()
    {
        (W, H) = ((int)(Keys.Width / Cell) + 1, (int)(Keys.Height / Cell) + 1);
        (height, speed) = (new double[H, W], new double[H, W]);
    }

    public override string Id => "water";
    public override string Name => Lang.T("Water", "Apă");
    public override string About => Lang.T("The keyboard is a pool: every key you press drops a stone, and the waves bounce off the edges.",
        "Tastatura e un bazin: fiecare tastă apăsată aruncă o piatră, iar valurile se lovesc de margini și se întorc.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
    {
        (Lang.T("Deep water", "Adânc"), new Rgb(0, 5, 60)), (Lang.T("Water", "Apă"), new Rgb(0, 130, 255)),
        (Lang.T("Foam", "Spumă"), new Rgb(220, 255, 255)),
    };

    protected override void Clear()
    {
        Array.Clear(height);
        Array.Clear(speed);
        owed = 0;
    }

    protected override void Pressed(int key, double time)
    {
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                double dx = x * Cell - Keys.All[key].CenterX, dy = y * Cell - Keys.All[key].CenterY;
                height[y, x] = Math.Clamp(height[y, x] + 2 * Math.Exp(-(dx * dx + dy * dy) / 1.4), -3, 3);
            }
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        for (owed += dt; owed >= Tick; owed -= Tick) Flow();
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            int x = Math.Clamp((int)Math.Round(k.CenterX / Cell), 0, W - 1), y = Math.Clamp((int)Math.Round(k.CenterY / Cell), 0, H - 1);
            double swell = .05 * Math.Sin(k.CenterX * .7 + time * 1.3) + .05 * Math.Sin(k.CenterY * 1.1 - time * .9);
            // Small waves are drawn larger than they are, on dark water, so they can be followed until they die out
            double level = .16 + swell + 1.9 * Math.Sign(height[y, x]) * Math.Pow(Math.Abs(height[y, x]), .55);
            keys[i] = level < 1 ? Rgb.Lerp(Colors[0], Colors[1], Math.Max(0, level)) : Rgb.Lerp(Colors[1], Colors[2], Math.Min(1, level - 1));
        }
    }

    void Flow()
    {
        double pull = WaveSpeed * WaveSpeed / (Cell * Cell) * Tick, calm = Math.Exp(-Tick * .7);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                double here = height[y, x]; // past an edge the water is as high as at the edge, which reflects waves
                double around = height[Math.Max(0, y - 1), x] + height[Math.Min(H - 1, y + 1), x] + height[y, Math.Max(0, x - 1)] + height[y, Math.Min(W - 1, x + 1)];
                speed[y, x] = (speed[y, x] + (around - 4 * here) * pull - here * 3 * Tick) * calm;
            }
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++) height[y, x] += speed[y, x] * Tick;
    }
}

/// <summary>Every key pressed sends a new color over the whole keyboard, as a wave that starts at that key.</summary>
public sealed class ColorWaves : ReactiveEffect
{
    const double Pace = 14, Edge = 1.6; // keys per second; how soft the front is
    readonly double farthest = Math.Sqrt(Keys.Width * Keys.Width + Keys.Height * Keys.Height) + .35; // no key is farther than this
    readonly Rgb[] under = new Rgb[Keys.Count]; // what each key shows once every wave has passed
    readonly List<(LedKey From, double Start, Rgb Color)> waves = new();
    double hue;

    public override string Id => "colorwaves";
    public override string Name => Lang.T("Color waves", "Valuri de culoare");
    public override string About => Lang.T("Every key you press sends a new color across the keyboard, as a wave that starts at that key.",
        "Fiecare tastă apăsată trimite o culoare nouă peste toată tastatura, ca un val care pornește de la ea.") + Privacy;

    protected override void Clear()
    {
        waves.Clear();
        hue = .58;
        Array.Fill(under, Rgb.FromHue(hue));
    }

    protected override void Pressed(int key, double time)
    {
        hue += .382; // the golden angle, so each color is far from the last few
        waves.Add((Keys.All[key], time, Rgb.FromHue(hue)));
        if (waves.Count > 40) Settle(waves[0]);
    }

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        while (waves.Count > 0 && (time - waves[0].Start) * Pace > farthest + Edge) Settle(waves[0]); // it has passed every key
        for (int i = 0; i < keys.Length; i++)
        {
            var color = under[i];
            double front = 0;
            foreach (var w in waves)
            {
                double past = (time - w.Start) * Pace - Distance(Keys.All[i], w.From);
                if (past < 0) continue;
                color = Rgb.Lerp(color, w.Color, past / Edge);
                front = Math.Max(front, 1 - past / Edge);
            }
            keys[i] = Rgb.Lerp(color, new Rgb(255, 255, 255), .3 * front); // the front of the wave is a little brighter
        }
    }

    void Settle((LedKey From, double Start, Rgb Color) wave)
    {
        for (int i = 0; i < under.Length; i++) under[i] = wave.Color;
        waves.Remove(wave);
    }
}

/// <summary>Every key pressed lets a drop of light fall to the bottom row, where the drops gather and slowly melt.</summary>
public sealed class Gravity : ReactiveEffect
{
    const double Fall = 22, Bin = .25; // keys per second squared; width of a slice of the pool
    readonly double[] glow = new double[Keys.Count], pool = new double[(int)Math.Ceiling(Keys.Width / Bin)];
    readonly List<(double X, double Y, double Speed)> drops = new();

    public override string Id => "gravity";
    public override string Name => Lang.T("Gravity", "Gravitație");
    public override string About => Lang.T("Every key you press drops a bead of light that falls to the bottom row, where they gather and slowly melt.",
        "Fiecare tastă apăsată lasă să cadă o picătură de lumină până pe rândul de jos, unde picăturile se adună și se topesc încet.") + Privacy;
    public override (string, Rgb)[] ColorSlots => new[]
        { (Lang.T("Drops", "Picături"), new Rgb(150, 230, 255)), (Lang.T("Pool", "Bălta"), new Rgb(0, 80, 255)), (Lang.T("Background", "Fundal"), new Rgb(2, 2, 12)) };

    protected override void Clear()
    {
        drops.Clear();
        Array.Clear(glow);
        Array.Clear(pool);
    }

    protected override void Pressed(int key, double time) => drops.Add((Keys.All[key].CenterX, Keys.All[key].CenterY, 0));

    protected override void Draw(double time, double dt, Span<Rgb> keys)
    {
        for (int b = 0; b < pool.Length; b++) pool[b] *= Math.Exp(-dt * .35); // it melts
        for (int d = drops.Count - 1; d >= 0; d--)
        {
            var (x, y, speed) = drops[d];
            speed += Fall * dt;
            y += speed * dt;
            if (y < Keys.Height - .5) { drops[d] = (x, y, speed); continue; }
            drops.RemoveAt(d);
            for (int b = 0; b < pool.Length; b++) // it lands and spreads a little to both sides
            {
                double off = ((b + .5) * Bin - x) / .7;
                pool[b] += .85 * Math.Exp(-off * off);
            }
        }

        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double lit = 0;
            foreach (var (x, y, _) in drops)
            {
                double dx = Math.Max(0, Math.Abs(x - k.CenterX) - k.W / 2), dy = Math.Max(0, Math.Abs(y - k.CenterY) - k.H / 2);
                lit = Math.Max(lit, 1 - Math.Sqrt(dx * dx + dy * dy) / .6);
            }
            glow[i] = Math.Max(glow[i] * Math.Exp(-dt * 9), lit); // a short tail above each drop

            double gathered = 0;
            if (Keys.Current.Floor[i])
            {
                int from = Math.Min(pool.Length - 1, (int)(k.X / Bin)), to = Math.Min(pool.Length, (int)Math.Round((k.X + k.W) / Bin));
                double most = 0;
                for (int b = from; b < to; b++) (gathered, most) = (gathered + pool[b], Math.Max(most, pool[b]));
                gathered = Math.Min(1, (gathered / Math.Max(1, to - from) + most) / 2); // a drop at one end of the space bar still shows on it
            }
            keys[i] = Rgb.Lerp(Rgb.Lerp(Colors[2], Colors[1], gathered), Colors[0], glow[i]);
        }
    }
}

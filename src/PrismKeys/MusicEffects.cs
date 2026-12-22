namespace PrismKeys;

/// <summary>Effects that follow the sound the computer plays. They listen only while one of them is playing.</summary>
public abstract class MusicEffect : SteppedEffect
{
    protected readonly float[] Heard = new float[SoundReader.Bands];
    readonly float[] target = new float[SoundReader.Bands];

    /// <summary>Where the loudness per band comes from. Tests put their own sound here.</summary>
    internal Action<float[]> Listen = SoundReader.Shared.CopyLatest;

    protected override void Restart() => Array.Clear(Heard);

    /// <summary>Bands rise at once and fall gently, as the needles of a meter do.</summary>
    protected void Hear(double dt)
    {
        Listen(target);
        float fall = (float)(1 - Math.Exp(-dt * 6));
        for (int b = 0; b < Heard.Length; b++) Heard[b] = target[b] >= Heard[b] ? target[b] : Heard[b] + (target[b] - Heard[b]) * fall;
    }

    /// <summary>Loudness at a place between 0 (lowest pitch) and 1 (highest), between bands.</summary>
    protected double At(double place)
    {
        double at = Math.Clamp(place, 0, 1) * (Heard.Length - 1);
        int low = (int)at;
        return low >= Heard.Length - 1 ? Heard[^1] : Heard[low] + (Heard[low + 1] - Heard[low]) * (at - low);
    }
}

/// <summary>A spectrum: each column is a band of pitches, low on the left, and fills up from the space bar row.</summary>
public sealed class Equalizer : MusicEffect
{
    readonly double[] peak = new double[Math.Max(2, (int)Math.Round(Keys.Width) + 1)];

    public override string Id => "equalizer";
    public override string Name => Lang.T("Equalizer", "Egalizator");
    public override string About => Lang.T(
        "Bars that follow the music and any other sound your computer plays: low notes on the left, high ones on the right. The microphone is not used.",
        "Bare care urmăresc muzica și orice alt sunet din calculator: notele joase la stânga, cele înalte la dreapta. Microfonul nu este folosit.");
    public override (string, Rgb)[] ColorSlots => new[]
    {
        (Lang.T("Bottom", "Jos"), new Rgb(0, 255, 140)), (Lang.T("Middle", "Mijloc"), new Rgb(255, 210, 0)),
        (Lang.T("Top", "Sus"), new Rgb(255, 20, 60)), (Lang.T("Background", "Fundal"), new Rgb(0, 6, 14)),
    };

    protected override void Restart()
    {
        base.Restart();
        Array.Clear(peak);
    }

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        Hear(dt);
        for (int c = 0; c < peak.Length; c++)
            peak[c] = Math.Max(At(c / (peak.Length - 1.0)), peak[c] - dt * .35); // a cap on each bar that sinks slowly

        int rows = Keys.Current.Rows.Length;
        double middle = Math.Max(.1, (rows - 1) * .4); // the row with the middle colour: the third of six
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double place = k.CenterX / Keys.Width, height = At(place) * rows;
            int row = rows - 1 - Keys.Current.RowOf[i];                // 0 is the space bar row
            double fill = Math.Clamp(height - row, 0, 1);              // part of this key under the bar
            var bar = row < middle ? Rgb.Lerp(Colors[0], Colors[1], row / middle) : Rgb.Lerp(Colors[1], Colors[2], (row - middle) / (rows - 1 - middle));
            var color = Rgb.Lerp(Colors[3], bar, fill);
            double cap = peak[(int)Math.Round(place * (peak.Length - 1))] * rows;
            if (cap > 1 && (int)Math.Ceiling(cap) - 1 == row && fill < .5) color = Rgb.Lerp(color, Colors[2], .7);
            keys[i] = color;
        }
    }
}

/// <summary>Rings of colour from the middle of the keyboard: bass at the centre, high notes at the edges.</summary>
public sealed class MusicPulse : MusicEffect
{
    public override string Id => "music-pulse";
    public override string Name => Lang.T("Music pulse", "Puls muzical");
    public override string About => Lang.T(
        "The keyboard pulses with the sound your computer plays: bass in the middle, high notes toward the edges. The microphone is not used.",
        "Tastatura pulsează după sunetul din calculator: basul în mijloc, notele înalte spre margini. Microfonul nu este folosit.");

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        Hear(dt);
        double middleX = 7.5 * Keys.Current.Across, middleY = 3.2 * Keys.Current.Down, farthest = Math.Max(8.4 * Keys.Current.Across, Keys.Height * .8);
        for (int i = 0; i < keys.Length; i++)
        {
            var k = Keys.All[i];
            double dx = k.CenterX - middleX, dy = (k.CenterY - middleY) * 1.6;
            double distance = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / farthest);
            double loud = At(distance * .85);
            var color = Rgb.FromHue(time * .05 + distance * .35);
            keys[i] = color.Scale(.04 + .96 * Math.Pow(loud, 1.6)); // a faint glow while it is quiet
        }
    }
}

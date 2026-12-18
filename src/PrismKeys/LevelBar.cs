namespace PrismKeys;

/// <summary>Shows a level, such as the volume, on the number keys for a moment, over whatever is playing. 1 is 10%, 0 is 100%.</summary>
public sealed class LevelBar
{
    public static readonly Rgb Volume = new(40, 170, 255), Muted = new(255, 30, 30), Brightness = new(255, 176, 0);
    const double Shown = 2, Fade = .4; // seconds

    static readonly int[] Row = "1234567890".Select(c => Keys.IndexOf(c.ToString())).ToArray();
    static readonly int[] Around = new[] { "`", "-", "=", "Backspace" }.Select(Keys.IndexOf).ToArray(); // dark, so the bar stands out

    readonly object gate = new();
    double level, since = double.NegativeInfinity;
    Rgb color;

    public void Show(double level, Rgb color, double now)
    {
        lock (gate) (this.level, this.color, since) = (Math.Clamp(level, 0, 1), color, now);
    }

    /// <param name="strength">How bright the bar is drawn, from 0 to 1.</param>
    public void Draw(Span<Rgb> keys, double now, double strength)
    {
        double level, age;
        Rgb color;
        lock (gate) (level, color, age) = (this.level, this.color, now - since);
        if (age < 0 || age > Shown + Fade) return;
        double seen = age < Shown ? 1 : 1 - (age - Shown) / Fade;
        for (int j = 0; j < Row.Length; j++)
        {
            double fill = Math.Clamp(level * Row.Length - j, 0, 1);
            var bar = color.Scale(strength * (j == 0 && fill == 0 ? .15 : fill)); // a faint first key at 0, so the bar is still seen
            keys[Row[j]] = Rgb.Lerp(keys[Row[j]], bar, seen);
        }
        foreach (int k in Around) keys[k] = Rgb.Lerp(keys[k], Rgb.Black, seen);
    }
}

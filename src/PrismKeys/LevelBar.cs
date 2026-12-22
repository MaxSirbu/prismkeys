namespace PrismKeys;

/// <summary>Shows a level, such as the volume, on the number keys for a moment, over whatever is playing. 1 is 10%, 0 is 100%.</summary>
public sealed class LevelBar
{
    public static readonly Rgb Volume = new(40, 170, 255), Muted = new(255, 30, 30), Brightness = new(255, 176, 0);
    const double Shown = 2, Fade = .4; // seconds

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
        var digits = Keys.Current.Digits;
        for (int j = 0; j < 10; j++)
        {
            double fill = Math.Clamp(level * 10 - j, 0, 1);
            var bar = color.Scale(strength * (j == 0 && fill == 0 ? .15 : fill)); // a faint first key at 0, so the bar is still seen
            int key = digits[(j + 1) % 10]; // 1 to 9, then 0
            keys[key] = Rgb.Lerp(keys[key], bar, seen);
        }
        foreach (int k in Keys.Current.BesideDigits) keys[k] = Rgb.Lerp(keys[k], Rgb.Black, seen); // dark, so the bar stands out
    }
}

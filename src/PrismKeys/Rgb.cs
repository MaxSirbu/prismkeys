using System.Globalization;

namespace PrismKeys;

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb Black = new(0, 0, 0);
    public bool IsBlack => (R | G | B) == 0;

    public static Rgb Lerp(Rgb a, Rgb b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new(Mix(a.R, b.R, t), Mix(a.G, b.G, t), Mix(a.B, b.B, t));
    }

    static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);

    public Rgb Scale(double f) => Lerp(Black, this, f);

    public static Rgb FromHue(double h)
    {
        h = (h - Math.Floor(h)) * 6;
        byte Channel(double offset)
        {
            double v = Math.Abs((h + offset) % 6 - 3) - 1;
            return (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        }
        return new(Channel(0), Channel(4), Channel(2));
    }

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParse(string? s, out Rgb c)
    {
        c = Black;
        s = s?.Trim().TrimStart('#');
        if (s?.Length != 6 || !int.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int v)) return false;
        c = new((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    /// <summary>Scale for the keyboard's brightness: what is lit stays lit, however faintly, until the level is 0.</summary>
    public Rgb Dim(double level)
    {
        if (level <= 0) return Black;
        var c = Scale(level);
        return new(Math.Max(c.R, Math.Min(R, (byte)1)), Math.Max(c.G, Math.Min(G, (byte)1)), Math.Max(c.B, Math.Min(B, (byte)1)));
    }

    public static Rgb Parse(string s) => TryParse(s, out var c) ? c : throw new FormatException($"Bad color: {s}");
}

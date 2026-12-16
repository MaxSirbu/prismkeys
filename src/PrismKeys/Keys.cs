namespace PrismKeys;

/// <summary>One LED key. X/Y/W are in key units (1 = a letter key); Led is the index in the live colour packet.</summary>
public sealed record LedKey(string Id, string Label, int Led, int Vk, double X, double Y, double W)
{
    public double CenterX => X + W / 2;
    public double CenterY => Y + 0.5;
}

/// <summary>Physical layout of the Aula F75. LED indexes and virtual keys match KB.ini in the vendor's software.</summary>
public static class Keys
{
    public const double Width = 16, Height = 6.25;
    public static readonly LedKey[] All = Build();
    public static int Count => All.Length;

    static readonly Dictionary<string, int> ById =
        All.Select((k, i) => (k.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.OrdinalIgnoreCase);

    public static int IndexOf(string id) => ById.TryGetValue(id, out var i) ? i : -1;

    static LedKey[] Build()
    {
        var keys = new List<LedKey>(80);
        double x = 0, y = 0;

        void Row(double top) { x = 0; y = top; }
        void K(string id, int led, int vk, double w = 1, string? label = null)
        {
            keys.Add(new LedKey(id, label ?? id, led, vk, x, y, w));
            x += w;
        }

        Row(0);
        K("Esc", 0, 0x1B);
        x = 2; for (int i = 1; i <= 4; i++) K("F" + i, 6 + 6 * i, 0x6F + i);
        x = 6.25; for (int i = 5; i <= 8; i++) K("F" + i, 6 + 6 * i, 0x6F + i);
        x = 10.5; for (int i = 9; i <= 12; i++) K("F" + i, 6 + 6 * i, 0x6F + i);

        Row(1.25);
        K("`", 1, 0xC0);
        for (int i = 0; i < 10; i++) K("1234567890"[i].ToString(), 7 + 6 * i, "1234567890"[i]);
        K("-", 67, 0xBD); K("=", 73, 0xBB); K("Backspace", 79, 0x08, 2); K("Delete", 85, 0x2E, 1, "Del");

        Row(2.25);
        K("Tab", 2, 0x09, 1.5);
        for (int i = 0; i < 10; i++) K("QWERTYUIOP"[i].ToString(), 8 + 6 * i, "QWERTYUIOP"[i]);
        K("[", 68, 0xDB); K("]", 74, 0xDD); K("\\", 80, 0xDC, 1.5); K("PgUp", 86, 0x21);

        Row(3.25);
        K("CapsLock", 3, 0x14, 1.75, "Caps");
        for (int i = 0; i < 9; i++) K("ASDFGHJKL"[i].ToString(), 9 + 6 * i, "ASDFGHJKL"[i]);
        K(";", 63, 0xBA); K("'", 69, 0xDE); K("Enter", 81, 0x0D, 2.25); K("PgDn", 87, 0x22);

        Row(4.25);
        K("LShift", 4, 0xA0, 2.25, "Shift");
        for (int i = 0; i < 7; i++) K("ZXCVBNM"[i].ToString(), 10 + 6 * i, "ZXCVBNM"[i]);
        K(",", 52, 0xBC); K(".", 58, 0xBE); K("/", 64, 0xBF); K("RShift", 70, 0xA1, 1.75, "Shift");
        K("Up", 82, 0x26, 1, "↑"); K("End", 88, 0x23);

        Row(5.25);
        K("LCtrl", 5, 0xA2, 1.25, "Ctrl"); K("LWin", 11, 0x5B, 1.25, "Win"); K("LAlt", 17, 0xA4, 1.25, "Alt");
        K("Space", 35, 0x20, 6.25, ""); K("Fn", 53, 0, 1.25); K("RCtrl", 59, 0xA3, 1.25, "Ctrl");
        x = 13; K("Left", 77, 0x25, 1, "←"); K("Down", 83, 0x28, 1, "↓"); K("Right", 89, 0x27, 1, "→");
        return keys.ToArray();
    }
}

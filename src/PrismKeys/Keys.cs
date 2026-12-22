namespace PrismKeys;

/// <summary>One key with a light. X, Y, W and H are in key units: 1 is a letter key.</summary>
public sealed record LedKey(string Id, string Label, int Vk, double X, double Y, double W, double H = 1)
{
    public double CenterX => X + W / 2;
    public double CenterY => Y + H / 2;
}

/// <summary>The keys of the keyboard the effects are made for right now.</summary>
public static class Keys
{
    static volatile KeyLayout current = KeyShapes.AulaF75;

    /// <summary>Changed only through Player.ChangeLayout, between two frames; effects are made anew after that, because they remember things per key.</summary>
    public static KeyLayout Current { get => current; internal set => current = value; }

    public static LedKey[] All => current.All;
    public static int Count => current.All.Length;
    public static double Width => current.Width;
    public static double Height => current.Height;
    public static int IndexOf(string id) => current.IndexOf(id);
}

/// <summary>What is known about a key wherever it sits: its label, its Windows key code and its number in the USB standard for keyboards.</summary>
public sealed record KeyInfo(string Id, string Label, int Vk, int Usb)
{
    /// <summary>The number the key's place on the keyboard has in Windows, whatever language is set; 0x100 is added for the second key of a kind.</summary>
    public int Scan => Usb is > 0 and < 0x68 ? Scans[Usb] : Usb is >= 0xE0 and <= 0xE7 ? Scans[Usb - 0xE0 + 0x68] : 0;

    // by USB number: 0 to 0x67, then the eight modifiers
    static readonly int[] Scans =
    {
        0, 0, 0, 0, 0x1E, 0x30, 0x2E, 0x20, 0x12, 0x21, 0x22, 0x23, 0x17, 0x24, 0x25, 0x26,
        0x32, 0x31, 0x18, 0x19, 0x10, 0x13, 0x1F, 0x14, 0x16, 0x2F, 0x11, 0x2D, 0x15, 0x2C, 0x02, 0x03,
        0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x1C, 0x01, 0x0E, 0x0F, 0x39, 0x0C, 0x0D, 0x1A,
        0x1B, 0x2B, 0x2B, 0x27, 0x28, 0x29, 0x33, 0x34, 0x35, 0x3A, 0x3B, 0x3C, 0x3D, 0x3E, 0x3F, 0x40,
        0x41, 0x42, 0x43, 0x44, 0x57, 0x58, 0x137, 0x46, 0x145, 0x152, 0x147, 0x149, 0x153, 0x14F, 0x151, 0x14D,
        0x14B, 0x150, 0x148, 0x45, 0x135, 0x37, 0x4A, 0x4E, 0x11C, 0x4F, 0x50, 0x51, 0x4B, 0x4C, 0x4D, 0x47,
        0x48, 0x49, 0x52, 0x53, 0x56, 0x15D, 0, 0,
        0x1D, 0x2A, 0x38, 0x15B, 0x11D, 0x36, 0x138, 0x15C,
    };

    public static readonly KeyInfo[] All = Build();
    static readonly Dictionary<string, KeyInfo> ById = All.ToDictionary(k => k.Id, StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<int, KeyInfo> ByUsb = All.Where(k => k.Usb != 0).ToDictionary(k => k.Usb);

    public static KeyInfo Of(string id) => ById.TryGetValue(id, out var k) ? k : new(id, "", 0, 0);
    public static bool Known(string id) => ById.ContainsKey(id);

    /// <summary>The key id for a usage on the USB keyboard page, or null.</summary>
    public static string? FromUsb(int usage) => usage == 0x32 ? "\\" : ByUsb.TryGetValue(usage, out var k) ? k.Id : null; // 0x32: the same key on ISO boards

    static KeyInfo[] Build()
    {
        var keys = new List<KeyInfo>();
        void K(string id, int usb, int vk, string? label = null) => keys.Add(new(id, label ?? id, vk, usb));

        for (char c = 'A'; c <= 'Z'; c++) K(c.ToString(), 0x04 + c - 'A', c);
        for (int i = 0; i < 10; i++) K("1234567890"[i].ToString(), 0x1E + i, "1234567890"[i]);
        for (int i = 1; i <= 12; i++) K("F" + i, 0x39 + i, 0x6F + i);
        for (int i = 13; i <= 24; i++) K("F" + i, 0x5B + i, 0x6F + i);
        K("Enter", 0x28, 0x0D); K("Esc", 0x29, 0x1B); K("Backspace", 0x2A, 0x08); K("Tab", 0x2B, 0x09); K("Space", 0x2C, 0x20, "");
        K("-", 0x2D, 0xBD); K("=", 0x2E, 0xBB); K("[", 0x2F, 0xDB); K("]", 0x30, 0xDD); K("\\", 0x31, 0xDC);
        K(";", 0x33, 0xBA); K("'", 0x34, 0xDE); K("`", 0x35, 0xC0); K(",", 0x36, 0xBC); K(".", 0x37, 0xBE); K("/", 0x38, 0xBF);
        K("CapsLock", 0x39, 0x14, "Caps");
        K("PrtSc", 0x46, 0x2C); K("ScrLk", 0x47, 0x91); K("Pause", 0x48, 0x13);
        K("Insert", 0x49, 0x2D, "Ins"); K("Home", 0x4A, 0x24); K("PgUp", 0x4B, 0x21); K("Delete", 0x4C, 0x2E, "Del"); K("End", 0x4D, 0x23); K("PgDn", 0x4E, 0x22);
        K("Right", 0x4F, 0x27, "→"); K("Left", 0x50, 0x25, "←"); K("Down", 0x51, 0x28, "↓"); K("Up", 0x52, 0x26, "↑");
        K("NumLock", 0x53, 0x90, "Num"); K("Num/", 0x54, 0x6F, "/"); K("Num*", 0x55, 0x6A, "*"); K("Num-", 0x56, 0x6D, "-"); K("Num+", 0x57, 0x6B, "+");
        K("NumEnter", 0x58, 0, "↵"); // Windows reports it as Enter
        for (int i = 0; i < 10; i++) K("Num" + "1234567890"[i], 0x59 + i, 0x60 + "1234567890"[i] - '0', "1234567890"[i].ToString());
        K("Num.", 0x63, 0x6E, "."); K("Num=", 0x67, 0x92, "=");
        K("IsoKey", 0x64, 0xE2, "<"); // the one next to a short left Shift
        K("Menu", 0x65, 0x5D);
        K("LCtrl", 0xE0, 0xA2, "Ctrl"); K("LShift", 0xE1, 0xA0, "Shift"); K("LAlt", 0xE2, 0xA4, "Alt"); K("LWin", 0xE3, 0x5B, "Win");
        K("RCtrl", 0xE4, 0xA3, "Ctrl"); K("RShift", 0xE5, 0xA1, "Shift"); K("RAlt", 0xE6, 0xA5, "Alt"); K("RWin", 0xE7, 0x5C, "Win");
        K("Fn", 0, 0);
        return keys.ToArray();
    }
}

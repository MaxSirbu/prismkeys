namespace PrismKeys;

/// <summary>
/// A keyboard that takes the same live colour packets as the Aula F75 (USB 258A:010C). They tell each other apart by the
/// last two bytes of the model they report. LED numbers go down the columns, six to a column.
/// The three F75s come from KB.ini in the vendor's software; the others from OpenRGB's list of these keyboards.
/// </summary>
public sealed record AulaModel(string Name, int[] Codes, KeyLayout Layout, (string Id, int Led)[] Leds)
{
    const string Letters = "Esc:0 `:1 Tab:2 CapsLock:3 LShift:4 LCtrl:5 1:7 Q:8 A:9 Z:10 LWin:11 2:13 W:14 S:15 X:16 LAlt:17 3:19 E:20 D:21 C:22 4:25 R:26 F:27 V:28 5:31 T:32 G:33 B:34 Space:35 "
        + "6:37 Y:38 H:39 N:40 7:43 U:44 J:45 M:46 8:49 I:50 K:51 ,:52 9:55 O:56 L:57 .:58 0:61 P:62 ;:63 /:64 -:67 [:68 ':69 =:73 ]:74 Backspace:79 \\:80 Enter:81 ";
    const string Functions = "F1:12 F2:18 F3:24 F4:30 F5:36 F6:42 F7:48 F8:54 F9:60 F10:66 F11:72 F12:78 "; // from the third column
    const string FunctionsClose = "F1:6 F2:12 F3:18 F4:24 F5:30 F6:36 F7:42 F8:48 F9:54 F10:60 F11:66 F12:72 "; // right after Esc
    const string Pad = "NumLock:91 Num7:92 Num4:93 Num1:94 Num/:97 Num8:98 Num5:99 Num2:100 Num0:101 Num*:103 Num9:104 Num6:105 Num3:106 Num.:107 Num-:109 Num+:110 NumEnter:112 ";
    const string F75Leds = Letters + Functions + "Delete:85 PgUp:86 PgDn:87 End:88 RShift:70 Up:82 Fn:53 RCtrl:59 Left:77 Down:83 Right:89";

    public static readonly AulaModel F75 = Make("Aula F75", KeyShapes.AulaF75, F75Leds, 0x00CD);

    public static readonly AulaModel[] All =
    {
        F75,
        Make("Aula F75 (wired)", KeyShapes.AulaF75, F75Leds, 0x00E1),
        Make("Aula F75 KR", KeyShapes.AulaF75, F75Leds, 0x0191),
        Make("Aula F87 Pro", "tkl", Letters + Functions + "PrtSc:84 ScrLk:90 Pause:96 Insert:85 Home:91 PgUp:97 Delete:86 End:92 PgDn:98 RShift:82 Up:94 RAlt:53 Fn:59 Menu:65 RCtrl:83 Left:89 Down:95 Right:101", 0x0B),
        Make("Aula F99", "96", Letters + FunctionsClose + Pad + "Delete:78 Home:90 End:96 PgUp:102 PgDn:108 RShift:82 Up:88 RAlt:53 Fn:59 RCtrl:65 Left:83 Down:89 Right:95", 0xA4),
        Make("Leobog Hi75C Pro", "75k", Letters + Functions + "Delete:85 End:86 PgUp:87 PgDn:88 RShift:70 Up:82 RAlt:53 Fn:59 RCtrl:65 Left:77 Down:83 Right:89", 0xA3),
        Make("Kreo Swarm", "75x", Letters + Functions + "PrtSc:84 Delete:91 PgUp:92 PgDn:93 End:94 RShift:82 Up:88 RAlt:53 Fn:59 RCtrl:65 Left:83 Down:89 Right:95", 0xBE),
        // sold with an ANSI and an ISO board: the lights only the second one has come last
        Make("Redragon K686 Eisa Pro", "96", Letters + FunctionsClose + Pad + "Delete:78 Insert:90 End:96 PgUp:102 PgDn:108 RShift:82 Up:88 RAlt:53 Fn:59 RCtrl:65 Left:83 Down:89 Right:95 \\:75 IsoKey:76", 0x20, 0x05),
    };

    /// <param name="code">The last two bytes of the model the keyboard reports.</param>
    public static AulaModel? Of(int code) => All.FirstOrDefault(m => m.Codes.Contains(code));

    static AulaModel Make(string name, string shape, string leds, params int[] codes)
    {
        var has = Parse(leds).Select(l => l.Id).Where(id => id != "IsoKey").ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Make(name, KeyShapes.Build(KeyShapes.Find(shape)!, has: has, name: name), leds, codes);
    }

    static AulaModel Make(string name, KeyLayout layout, string leds, params int[] codes) => new(name, codes, layout, Parse(leds));

    static (string Id, int Led)[] Parse(string leds) => leds.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(w => (w[..w.LastIndexOf(':')], int.Parse(w[(w.LastIndexOf(':') + 1)..]))).ToArray();
}

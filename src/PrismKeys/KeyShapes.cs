namespace PrismKeys;

/// <summary>The usual shapes of keyboards, from a number pad to a full-size board, and how to tell which one a keyboard has.</summary>
public sealed record KeyShape(string Id, string En, string Ro, string Rows, (double X, double Y)? Knob = null)
{
    public string Name => Lang.T(En, Ro);
}

public static class KeyShapes
{
    const string Numbers = "1 2 3 4 5 6 7 8 9 0 - =", Top = "Q W E R T Y U I O P [ ]", Home = "A S D F G H J K L ; '", Low = "Z X C V B N M , . /";

    // Rows of keys from the left. "Tab:1.5" is 1.5 keys wide, "Num+:1:2" also 2 tall, "~.25" a gap, "@1.5" how far down the row is.
    // "Esc|`" is one place where either key can be: the first one the keyboard says it has.
    static readonly KeyShape[] shapes =
    {
        new("full", "Full size", "Mărime completă", $"""
            @0 Esc ~1 F1 F2 F3 F4 ~.5 F5 F6 F7 F8 ~.5 F9 F10 F11 F12 ~.25 PrtSc ScrLk Pause
            @1.5 ` {Numbers} Backspace:2 ~.25 Insert Home PgUp ~.25 NumLock Num/ Num* Num-
            @2.5 Tab:1.5 {Top} \:1.5 ~.25 Delete End PgDn ~.25 Num7 Num8 Num9 Num+:1:2
            @3.5 CapsLock:1.75 {Home} Enter:2.25 ~3.5 Num4 Num5 Num6
            @4.5 LShift:2.25 {Low} RShift:2.75 ~1.25 Up ~1.25 Num1 Num2 Num3 NumEnter:1:2
            @5.5 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 RAlt:1.25 RWin|Fn:1.25 Menu|Fn:1.25 RCtrl:1.25 ~.25 Left Down Right ~.25 Num0:2 Num.
            """),
        new("96", "96%", "96%", $"""
            @0 Esc ~.25 F1 F2 F3 F4 ~.25 F5 F6 F7 F8 ~.25 F9 F10 F11 F12 ~.25 Delete|PrtSc|Insert ~.25 Home|Insert|PrtSc|Delete End|PgUp|Home PgUp|PgDn|Pause|End PgDn|Pause|End|ScrLk
            @1.25 ` {Numbers} Backspace:2 ~.25 NumLock Num/ Num* Num-
            @2.25 Tab:1.5 {Top} \:1.5 ~.25 Num7 Num8 Num9 Num+:1:2
            @3.25 CapsLock:1.75 {Home} Enter:2.25 ~.25 Num4 Num5 Num6
            @4.25 LShift:2.25 {Low} RShift:1.75 Up ~.25 Num1 Num2 Num3 NumEnter:1:2
            @5.25 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 RAlt|Menu Fn|RWin|Menu RCtrl|Menu Left Down Right ~.25 Num0 Num.
            """),
        new("tkl", "TKL (87 keys)", "TKL (87 de taste)", $"""
            @0 Esc ~1 F1 F2 F3 F4 ~.5 F5 F6 F7 F8 ~.5 F9 F10 F11 F12 ~.25 PrtSc ScrLk Pause
            @1.5 ` {Numbers} Backspace:2 ~.25 Insert Home PgUp
            @2.5 Tab:1.5 {Top} \:1.5 ~.25 Delete End PgDn
            @3.5 CapsLock:1.75 {Home} Enter:2.25
            @4.5 LShift:2.25 {Low} RShift:2.75 ~1.25 Up
            @5.5 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 RAlt:1.25 RWin|Fn:1.25 Menu|Fn:1.25 RCtrl:1.25 ~.25 Left Down Right
            """),
        new("f75", "75% with a knob (Aula F75)", "75% cu rotiță (Aula F75)", $"""
            @0 Esc ~1 F1 F2 F3 F4 ~.25 F5 F6 F7 F8 ~.25 F9 F10 F11 F12
            @1.25 ` {Numbers} Backspace:2 Delete|Home|Insert|PgUp
            @2.25 Tab:1.5 {Top} \:1.5 PgUp|Delete|Home|PgDn
            @3.25 CapsLock:1.75 {Home} Enter:2.25 PgDn|PgUp|End
            @4.25 LShift:2.25 {Low} RShift:1.75 Up End|PgDn|Delete
            @5.25 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 Fn|RAlt:1.25 RCtrl|Fn:1.25 ~.5 Left Down Right
            """, (15.4, .5)),
        new("75k", "75% with a knob and right Alt", "75% cu rotiță și Alt dreapta", $"""
            @0 Esc ~1 F1 F2 F3 F4 ~.25 F5 F6 F7 F8 ~.25 F9 F10 F11 F12
            @1.25 ` {Numbers} Backspace:2 Delete|Home|Insert|PgUp
            @2.25 Tab:1.5 {Top} \:1.5 PgUp|End|Delete|Home|PgDn
            @3.25 CapsLock:1.75 {Home} Enter:2.25 PgDn|PgUp|End
            @4.25 LShift:2.25 {Low} RShift:1.75 Up End|PgDn|Delete
            @5.25 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 RAlt|Menu Fn|RWin|Menu RCtrl|Menu Left Down Right
            """, (15.4, .5)),
        new("75x", "75% with a wide top row", "75% cu rândul de sus despărțit", $"""
            @0 Esc ~.25 F1 F2 F3 F4 ~.25 F5 F6 F7 F8 ~.25 F9 F10 F11 F12 ~.25 PrtSc|Delete|Insert|Pause
            @1.25 ` {Numbers} Backspace:2 ~.25 Delete|Home|PgUp|Insert|End
            @2.25 Tab:1.5 {Top} \:1.5 ~.25 PgUp|Home|Delete|PgDn
            @3.25 CapsLock:1.75 {Home} Enter:2.25 ~.25 PgDn|PgUp|End|Home
            @4.25 LShift:2.25 {Low} RShift:1.75 ~.25 Up End|PgDn|Delete|Insert
            @5.25 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 RAlt|Menu Fn|RWin|Menu RCtrl|Menu ~.25 Left Down Right
            """, (15.75, .5)),
        new("75", "75%", "75%", $"""
            @0 Esc F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12 PrtSc|Insert|Pause Pause|ScrLk|Insert|Delete Delete|Home|Insert|Pause
            @1 ` {Numbers} Backspace:2 Home|PgUp|Insert|Delete
            @2 Tab:1.5 {Top} \:1.5 PgUp|PgDn|Delete|Home
            @3 CapsLock:1.75 {Home} Enter:2.25 PgDn|End|PgUp|Home
            @4 LShift:2.25 {Low} RShift:1.75 Up End|Insert|PgDn|Delete
            @5 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 RAlt|Menu Fn|RWin|Menu RCtrl|Menu Left Down Right
            """),
        new("65", "65%", "65%", $"""
            @0 Esc|` {Numbers} Backspace:2 Delete|Home|`|Insert|PgUp
            @1 Tab:1.5 {Top} \:1.5 PgUp|Home|Delete|PgDn
            @2 CapsLock:1.75 {Home} Enter:2.25 PgDn|PgUp|End
            @3 LShift:2.25 {Low} RShift:1.75 Up End|PgDn|Insert|Delete
            @4 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 RAlt|Menu Fn|RWin|Menu RCtrl|Menu Left Down Right
            """),
        new("64", "60% with arrows", "60% cu săgeți", $"""
            @0 Esc|` {Numbers} Backspace:2
            @1 Tab:1.5 {Top} \:1.5
            @2 CapsLock:1.75 {Home} Enter:2.25
            @3 LShift:2 {Low} RShift|/ Up Delete|RShift|End
            @4 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 RAlt|Menu|Fn Fn|RCtrl|Menu Left Down Right
            """),
        new("60", "60%", "60%", $"""
            @0 Esc|` {Numbers} Backspace:2
            @1 Tab:1.5 {Top} \:1.5
            @2 CapsLock:1.75 {Home} Enter:2.25
            @3 LShift:2.25 {Low} RShift:2.75
            @4 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:6.25 RAlt:1.25 Menu|RWin|Fn:1.25 Fn|Menu|RWin:1.25 RCtrl|Fn:1.25
            """),
        new("40", "40%", "40%", """
            @0 Esc|Tab|` Q W E R T Y U I O P Backspace|Delete:1.75
            @1 Tab|CapsLock|LCtrl|Esc:1.25 A S D F G H J K L Enter|;:2.5
            @2 LShift:1.75 Z X C V B N M , . RShift|/|Up:2
            @3 LCtrl:1.25 LWin:1.25 LAlt:1.25 Space:5 Fn|RAlt|Left RAlt|RWin|Down Menu|Up RCtrl|Right
            """),
        new("pad", "Number pad", "Tastatură numerică", """
            @0 NumLock Num/ Num* Num-
            @1 Num7 Num8 Num9 Num+:1:2
            @2 Num4 Num5 Num6
            @3 Num1 Num2 Num3 NumEnter:1:2
            @4 Num0:2 Num.
            """),
    };

    public static IReadOnlyList<KeyShape> All => shapes;
    public static KeyShape? Find(string? id) => Array.Find(shapes, s => s.Id == id);

    public static readonly KeyLayout AulaF75 = Build(shapes.First(s => s.Id == "f75"), name: "Aula F75");

    /// <param name="has">The keys the keyboard says it has; null: draw the shape with its usual keys.</param>
    public static KeyLayout Build(KeyShape shape, bool iso = false, IReadOnlySet<string>? has = null, string? name = null)
    {
        var places = new List<(string[] Ids, double X, double Y, double W, double H)>();
        double width = 0, height = 0;
        foreach (var row in shape.Rows.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            double x = 0, y = 0;
            foreach (var word in row.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (word[0] == '@') { y = Number(word[1..]); continue; }
                if (word[0] == '~') { x += Number(word[1..]); continue; }
                var parts = word.Split(':');
                double w = parts.Length > 1 ? Number(parts[1]) : 1, h = parts.Length > 2 ? Number(parts[2]) : 1;
                places.Add((parts[0].Split('|').Where(k => has == null || has.Contains(k)).ToArray(), x, y, w, h));
                x += w;
                (width, height) = (Math.Max(width, x), Math.Max(height, y + h));
            }
        }
        // every place takes the first of its keys that is free; when none is, an earlier place makes room if it can take another
        var taken = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool Fill(int place, HashSet<string> tried)
        {
            foreach (var id in places[place].Ids) if (!taken.ContainsKey(id) && tried.Add(id)) { taken[id] = place; return true; }
            foreach (var id in places[place].Ids) if (tried.Add(id) && Fill(taken[id], tried)) { taken[id] = place; return true; }
            return false;
        }
        for (int i = 0; i < places.Count; i++) Fill(i, new(StringComparer.OrdinalIgnoreCase));
        var keys = taken.OrderBy(t => t.Value).Select(t => new LedKey(t.Key, KeyInfo.Of(t.Key).Label, KeyInfo.Of(t.Key).Vk, places[t.Value].X, places[t.Value].Y, places[t.Value].W, places[t.Value].H)).ToList();
        if (iso) MakeIso(keys);
        return new(name ?? shape.Name, keys, width, height, shape.Knob) { Shape = shape.Id };
    }

    static double Number(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>European boards: a tall Enter with the \ key to its left, and one more key beside a short left Shift.</summary>
    static void MakeIso(List<LedKey> keys)
    {
        int enter = keys.FindIndex(k => k.Id == "Enter"), slash = keys.FindIndex(k => k.Id == "\\"), shift = keys.FindIndex(k => k.Id == "LShift");
        if (enter >= 0 && slash >= 0 && keys[enter].W == 2.25)
        {
            var (e, s) = (keys[enter], keys[slash]);
            keys[slash] = s with { X = e.X, Y = e.Y, W = 1 };
            keys[enter] = e with { X = e.X + 1, Y = s.Y, W = 1.25, H = 2 };
        }
        if (shift >= 0 && keys[shift].W >= 2 && !keys.Exists(k => k.Id == "IsoKey"))
        {
            var s = keys[shift];
            keys[shift] = s with { W = s.W - 1 };
            keys.Insert(shift + 1, new("IsoKey", KeyInfo.Of("IsoKey").Label, KeyInfo.Of("IsoKey").Vk, s.X + s.W - 1, s.Y, 1));
        }
    }

    /// <summary>The shape that fits the keys best, drawn with just those keys; fit is 1 when every key finds its place.</summary>
    public static KeyLayout? Match(IReadOnlySet<string> has, string name, out double fit)
    {
        fit = 0;
        KeyLayout? best = null;
        bool iso = has.Contains("IsoKey");
        foreach (var shape in shapes)
        {
            KeyLayout made;
            try { made = Build(shape, iso, has, name); }
            catch (ArgumentException) { continue; } // none of its keys
            int places = shape.Rows.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries).Count(w => w[0] is not ('@' or '~')) + (iso ? 1 : 0);
            double f = made.All.Length / (double)(places + has.Count - made.All.Length); // places both have, of all either has
            if (shape.Id == "tkl" && LinkLayout.ShapeOf(name) == "tkl") f = Math.Min(1, f + .08); // some have no keys above Insert, and are still wide
            if (f > fit + 1e-9) (best, fit) = (made, f);
        }
        return best;
    }
}

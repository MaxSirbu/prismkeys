namespace PrismKeys;

/// <summary>Where every key of one keyboard sits. Effects, the picture in the window and the previews all follow it.</summary>
public sealed class KeyLayout
{
    const double SameRow = .55; // how far apart the tops of keys in one row can be, for boards whose columns are shifted

    public string Name { get; }
    public LedKey[] All { get; }
    public double Width { get; }
    public double Height { get; }
    /// <summary>The middle of the volume knob, for keyboards drawn with one.</summary>
    public (double X, double Y)? Knob { get; }

    /// <summary>The size compared to the Aula F75, on which the effects were made.</summary>
    public double Across => Width / 16;
    public double Down => Height / 6.25;

    /// <summary>The keys of every row from the top, each from left to right, and the row of every key.</summary>
    public int[][] Rows { get; }
    public int[] RowOf { get; }
    /// <summary>The lowest key of every column: where things that fall come to rest.</summary>
    public bool[] Floor { get; }

    /// <summary>The keys that stand for 0 to 9: the number row, else the number pad, else the first keys of the top row.</summary>
    public int[] Digits { get; }
    /// <summary>Keys beside the number row that go dark while it shows a level.</summary>
    public int[] BesideDigits { get; }
    /// <summary>Keys the typing effects need; -1 if the keyboard has no such key.</summary>
    public int Space { get; }
    public int Enter { get; }
    public int Backspace { get; }

    readonly Dictionary<string, int> byId;

    public KeyLayout(string name, IEnumerable<LedKey> keys, double width, double height, (double, double)? knob = null)
    {
        (Name, All, Width, Height, Knob) = (name, keys.ToArray(), width, height, knob);
        if (All.Length == 0) throw new ArgumentException("A keyboard needs keys", nameof(keys));
        byId = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < All.Length; i++) byId.TryAdd(All[i].Id, i);
        if (!byId.ContainsKey("Enter") && byId.TryGetValue("NumEnter", out int only)) All[only] = All[only] with { Vk = 0x0D }; // a separate number pad

        var rows = new List<List<int>>();
        double top = double.NegativeInfinity;
        foreach (int i in Enumerable.Range(0, All.Length).OrderBy(i => All[i].Y))
        {
            if (All[i].Y - top > SameRow) { rows.Add(new()); top = All[i].Y; }
            rows[^1].Add(i);
        }
        Rows = rows.Select(r => r.OrderBy(i => All[i].X).ToArray()).ToArray();
        RowOf = new int[All.Length];
        for (int r = 0; r < Rows.Length; r++) foreach (int i in Rows[r]) RowOf[i] = r;
        Floor = All.Select(k => !All.Any(b => b.CenterY > k.CenterY + .5 && Math.Min(b.X + b.W, k.X + k.W) - Math.Max(b.X, k.X) > .25)).ToArray();

        var digits = Enumerable.Range(0, 10).Select(d => IndexOf(d.ToString())).ToArray();
        if (digits.Contains(-1)) digits = Enumerable.Range(0, 10).Select(d => IndexOf("Num" + d)).ToArray();
        if (digits.Contains(-1))
        {
            var row = Rows.FirstOrDefault(r => r.Length >= 10) ?? Enumerable.Range(0, All.Length).OrderBy(i => RowOf[i]).ThenBy(i => All[i].X).ToArray();
            digits = Enumerable.Range(0, 10).Select(d => row[(d + 9) % 10 % row.Length]).ToArray(); // 1 first, 0 last
        }
        Digits = digits;
        BesideDigits = IndexOf("1") == Digits[1] ? new[] { "`", "-", "=", "Backspace" }.Select(IndexOf).Where(i => i >= 0 && RowOf[i] == RowOf[Digits[1]]).ToArray() : Array.Empty<int>();
        (Space, Enter, Backspace) = (IndexOf("Space"), IndexOf("Enter") >= 0 ? IndexOf("Enter") : IndexOf("NumEnter"), IndexOf("Backspace"));
    }

    public int IndexOf(string id) => byId.TryGetValue(id, out var i) ? i : -1;

    public bool Iso => IndexOf("IsoKey") >= 0;

    /// <summary>Whether both have the same keys in the same places.</summary>
    public bool Same(KeyLayout other) => this == other
        || Width == other.Width && Height == other.Height && Knob == other.Knob && All.AsSpan().SequenceEqual(other.All);

    /// <summary>
    /// A layout from where the lights of a keyboard are, in key units. Only the middle of each key is known,
    /// so the wide ones reach as far as their neighbours let them.
    /// </summary>
    public static KeyLayout FromPlaces(string name, IReadOnlyList<(string Id, double X, double Y)> places)
    {
        double left = places.Min(p => p.X), top = places.Min(p => p.Y);
        var keys = places.Select(p => (p.Id, X: p.X - left, Y: p.Y - top, From: 0.0, To: 0.0)).ToArray();
        var half = new double[keys.Length];
        Array.Fill(half, .5);
        IEnumerable<(int Key, double Away)> Beside(int i) => Enumerable.Range(0, keys.Length).Where(j => j != i && Math.Abs(keys[j].Y - keys[i].Y) < .6).Select(j => (j, Math.Abs(keys[j].X - keys[i].X)));
        for (int i = 0; i < keys.Length; i++) // Ctrl, Win and Alt are as wide as the space between them; the others then take what is left
            if (Beside(i).Where(b => Modifiers.Contains(keys[b.Key].Id)).Select(b => b.Away).DefaultIfEmpty(9).Min() is <= 1.6 and var apart && Modifiers.Contains(keys[i].Id)) half[i] = Math.Max(.5, apart / 2);
        for (int i = 0; i < keys.Length; i++)
        {
            if (!Modifiers.Contains(keys[i].Id))
            {
                double room = Beside(i).Select(b => b.Away - half[b.Key]).DefaultIfEmpty(9).Min();
                half[i] = Wide.Contains(keys[i].Id) ? Math.Clamp(room, .5, keys[i].Id == "Space" ? 3.5 : 1.4) : Math.Clamp(room, .3, .5);
            }
            var k = keys[i];
            keys[i] = (k.Id, k.X, k.Y, k.X - half[i], k.X + half[i]);
        }
        double edge = keys.Min(k => k.From);
        return new(name, keys.Select(k => new LedKey(k.Id, KeyInfo.Of(k.Id).Label, KeyInfo.Of(k.Id).Vk, k.From - edge, k.Y, k.To - k.From)),
            keys.Max(k => k.To) - edge, keys.Max(k => k.Y) + 1);
    }

    static readonly HashSet<string> Wide = new(StringComparer.OrdinalIgnoreCase)
        { "Space", "Backspace", "Tab", "\\", "CapsLock", "Enter", "LShift", "RShift", "Num0" };
    static readonly HashSet<string> Modifiers = new(StringComparer.OrdinalIgnoreCase) { "LCtrl", "LWin", "LAlt", "RAlt", "RWin", "Menu", "RCtrl", "Fn" };
}

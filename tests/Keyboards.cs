// Checks for keyboards other than the F75: their shapes, and every effect on every one of them. No keyboard is needed.
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PrismKeys;

static partial class Program
{
    sealed record Place(double X, double Y, double W, double H, double LightX, double LightY)
    {
        public double CenterX => X + W / 2;
        public double CenterY => Y + H / 2;
    }

    /// <summary>Real keyboards, whose key positions were measured by others.</summary>
    static readonly Lazy<Dictionary<string, Place[]>> Boards = new(() => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "boards.txt")).Where(l => l.Length > 0 && l[0] != '#')
        .Select(l => l.Split(';')).ToDictionary(p => p[0], p => p[1].Split(' ').Select(k =>
        {
            var n = k.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            return new Place(n[0], n[1], n[2], n[3], n.Length > 4 ? n[4] : double.NaN, n.Length > 4 ? n[5] : double.NaN);
        }).ToArray()));

    static IEnumerable<(LedKey A, LedKey B)> Overlaps(KeyLayout layout) => layout.All.SelectMany((a, i) => layout.All.Skip(i + 1).Select(b => (a, b)))
        .Where(p => Math.Min(p.a.X + p.a.W, p.b.X + p.b.W) - Math.Max(p.a.X, p.b.X) > .06 && Math.Min(p.a.Y + p.a.H, p.b.Y + p.b.H) - Math.Max(p.a.Y, p.b.Y) > .06);

    /// <summary>Every shape, ANSI and ISO, then real boards known only by where their lights are.</summary>
    static List<KeyLayout> Layouts()
    {
        var all = new List<KeyLayout>();
        foreach (var shape in KeyShapes.All)
        {
            all.Add(KeyShapes.Build(shape, name: shape.Id));
            var iso = KeyShapes.Build(shape, iso: true, name: shape.Id + "-iso");
            if (iso.Iso) all.Add(iso);
        }
        all.AddRange(AulaModel.All.Skip(3).Select(m => m.Layout));
        foreach (var (name, places) in Boards.Value.Where(b => b.Key is "keychron_v8" or "boardsource_unicorne" or "splitkb_kyria" or "planck_light" or "keychron_q0" or "system76_launch"))
            all.Add(KeyLayout.FromPlaces(name, places.Select((p, i) => ("LED " + i, p.CenterX, p.CenterY)).ToArray()));
        all.Add(KeyLayout.FromPlaces("one key", new[] { ("LED 0", 0.0, 0.0) }));
        all.Add(KeyLayout.FromPlaces("two keys", new[] { ("LED 0", 0.0, 0.0), ("LED 1", 1.0, 0.0) }));
        all.Add(KeyLayout.FromPlaces("macro pad", Enumerable.Range(0, 9).Select(i => ("LED " + i, (double)(i % 3), (double)(i / 3))).ToArray()));
        return all;
    }

    static void Shapes()
    {
        var layouts = Layouts();
        var overlapping = layouts.Where(l => Overlaps(l).Any()).Select(l => $"{l.Name}: {string.Join(" ", Overlaps(l).Take(3).Select(p => p.A.Id + "/" + p.B.Id))}").ToList();
        Check($"no keys overlap on any of {layouts.Count} layouts {string.Join("; ", overlapping)}", overlapping.Count == 0);
        Check("every key is inside its keyboard", layouts.All(l => l.All.All(k => k.X >= -1e-9 && k.Y >= -1e-9 && k.X + k.W <= l.Width + 1e-9 && k.Y + k.H <= l.Height + 1e-9)));
        Check("every key id is used once and known", layouts.All(l => l.All.Select(k => k.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == l.All.Length && l.All.All(k => KeyInfo.Known(k.Id) || k.Id.StartsWith("LED "))));
        int Count(string id, bool iso = false) => KeyShapes.Build(KeyShapes.Find(id)!, iso).All.Length;
        Check($"key counts: full {Count("full")}, ISO {Count("full", true)}, 96% {Count("96")}, TKL {Count("tkl")}, ISO {Count("tkl", true)}, 60% {Count("60")}, 65% {Count("65")}, pad {Count("pad")}",
            (Count("full"), Count("full", true), Count("tkl"), Count("tkl", true), Count("60"), Count("pad")) == (104, 105, 87, 88, 61, 17));
        Check("the Aula models have as many keys as their names say, each with a light", AulaModel.All.All(m => m.Layout.All.All(k => m.Leds.Any(l => l.Id == k.Id)) && m.Leds.All(l => l.Led is >= 0 and < 126)
            && m.Leds.Select(l => l.Led).Distinct().Count() == m.Leds.Length) && AulaModel.Of(0xA4)!.Layout.All.Length == 99 && AulaModel.Of(0x0B)!.Layout.All.Length == 87);

        // The shapes were written by hand, so they are compared with boards that others measured
        // (the V1 has nothing to the right of its Up key, the KBD67 a shorter gap before its arrows)
        foreach (var (shape, board, atLeast) in new[] { ("full", "keychron_v6_ansi", 104), ("96", "gmmk_gmmk2_p96_ansi", 97), ("tkl", "keychron_v3", 87), ("75x", "gmmk_pro_rev1_ansi", 82), ("75x", "keychron_v1", 81), ("65", "kbdfans_kbd67", 65), ("60", "keychron_v4", 61) })
        {
            var made = KeyShapes.Build(KeyShapes.Find(shape)!);
            var real = Boards.Value[board];
            double down = real.Max(p => p.Y + p.H) - made.Height; // boards differ in the gap under the F row
            int same = made.All.Count(k => real.Any(p => Math.Abs(p.X - k.X) < .3 && Math.Abs(p.Y - k.Y - (k.Y > .5 ? down : 0)) < .3 && Math.Abs(p.W - k.W) < .3 && p.H == k.H));
            var others = made.All.Where(k => !real.Any(p => Math.Abs(p.X - k.X) < .3 && Math.Abs(p.Y - k.Y - (k.Y > .5 ? down : 0)) < .3 && Math.Abs(p.W - k.W) < .3 && p.H == k.H)).Select(k => $"{k.Id} {k.X},{k.Y},{k.W}");
            Check($"{shape}: {same} of {made.All.Length} keys sit where they do on the {board} {string.Join("; ", others)}", same >= atLeast);
        }
        var isoMade = KeyShapes.Build(KeyShapes.Find("full")!, iso: true);
        var isoReal = Boards.Value["keychron_v6_iso"];
        var enter = isoMade.All[isoMade.IndexOf("Enter")];
        Check("ISO: Enter, the key beside it and the one beside Shift sit as on a real board", new[] { "Enter", "\\", "IsoKey", "LShift", "Z" }.All(id => isoMade.All[isoMade.IndexOf(id)] is var k
            && isoReal.Any(p => Math.Abs(p.CenterX - k.CenterX) < .2 && Math.Abs(p.Y - k.Y) < .3 && p.H == k.H)) && enter.H == 2);

        // From nothing but the middles of the lights
        foreach (var (name, places) in Boards.Value)
        {
            var made = KeyLayout.FromPlaces(name, places.Select((p, i) => ("LED " + i, p.CenterX, p.CenterY)).ToArray());
            double dx = made.All[0].CenterX - places[0].CenterX, off = made.All.Zip(places, (k, p) => Math.Abs(k.CenterX - p.CenterX - dx)).Max();
            if (off > .01 || Overlaps(made).Any()) Check($"{name} built from its lights: off by {off:0.00}, {Overlaps(made).Count()} overlaps", false);
        }
        Check($"{Boards.Value.Count} real boards built from where their lights are", true);
        KeyLayout Named(string board) // with the names of our own shape, so wide keys are known
        {
            var full = KeyShapes.Build(KeyShapes.Find("full")!);
            return KeyLayout.FromPlaces(board, full.All.Select(k => (k.Id, k.CenterX, k.Y + .5)).ToArray());
        }
        var rebuilt = Named("full");
        var narrow = rebuilt.All.Where(k => Math.Abs(k.W - KeyShapes.Build(KeyShapes.Find("full")!).All.First(f => f.Id == k.Id).W) > .3).Select(k => $"{k.Id} {k.W:0.00}").ToArray();
        Check($"wide keys keep their width when only their middle is known {string.Join(", ", narrow)} {string.Join(", ", Overlaps(rebuilt).Select(o => $"{o.A.Id}/{o.B.Id}"))}", narrow.Length <= 2 && !Overlaps(rebuilt).Any());

        // Recognising a shape from the names of the keys
        foreach (var shape in KeyShapes.All)
        {
            var made = KeyShapes.Build(shape);
            var found = KeyShapes.Match(made.All.Select(k => k.Id).ToHashSet(StringComparer.OrdinalIgnoreCase), "x", out double fit);
            Check($"{shape.Id} is recognised from its keys (fit {fit:0.00})", fit > .99 && found!.All.Length == made.All.Length && (found.Width, found.Height) == (made.Width, made.Height)
                || shape.Id is "75k" && fit > .97); // the same keys as another 75%
        }
    }

    /// <summary>One picture of each keyboard as the window draws it, all on one sheet, to look over.</summary>
    static void Sheet(IReadOnlyList<KeyLayout> layouts, string file, Func<Rgb[]> lights)
    {
        const int across = 4, w = 460, h = 230;
        var before = Keys.Current;
        var sheet = new DrawingVisual();
        using (var dc = sheet.RenderOpen())
            for (int n = 0; n < layouts.Count; n++)
            {
                Keys.Current = layouts[n];
                var view = new KeyboardView { Width = w - 10, Height = h - 34 };
                view.Measure(new Size(w - 10, h - 34));
                view.Arrange(new Rect(0, 0, w - 10, h - 34));
                view.Show(lights());
                view.UpdateLayout();
                var bitmap = new RenderTargetBitmap(w - 10, h - 34, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var at = new Point(n % across * w + 5, n / across * h + 5);
                dc.DrawText(new FormattedText($"{layouts[n].Name}, {Keys.Count} keys", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.White, 1), at);
                dc.DrawImage(bitmap, new Rect(at.X, at.Y + 22, w - 10, h - 34));
            }
        Keys.Current = before;
        var all = new RenderTargetBitmap(across * w, (layouts.Count + across - 1) / across * h, 96, 96, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen()) dc.DrawRectangle(Brushes.DimGray, null, new Rect(0, 0, all.PixelWidth, all.PixelHeight));
        all.Render(back);
        all.Render(sheet);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(all) } };
        using var stream = File.Create(Path.Combine(output, file));
        png.Save(stream);
    }

    static void OtherSizes()
    {
        var before = Keys.Current;
        var layouts = Layouts();
        var still = new List<string>();
        var dark = new List<string>();
        var unreached = new List<string>();
        int runs = 0;
        foreach (var layout in layouts)
        {
            Keys.Current = layout;
            var all = WithTestScreen(KeyEffect.CreateAll());
            foreach (var weather in all.OfType<Weather>()) weather.Look = () => new WeatherNow(Sky.Storm, 1, true, 18, 30, DateTime.UtcNow);
            foreach (var e in all)
            {
                var keys = new Rgb[Keys.Count];
                var first = new Rgb[Keys.Count];
                var lit = new bool[Keys.Count];
                bool moved = false;
                try
                {
                    for (int f = 0; f < 700; f++)
                    {
                        if (f % 9 == 0) (e as IKeyReactive)?.KeyPressed(f / 9 % Keys.Count);
                        if (f % 60 == 7 && Keys.Current.Enter >= 0) (e as IKeyReactive)?.KeyPressed(Keys.Current.Enter);
                        e.Render(f / 25.0, keys);
                        if (f == 40) keys.CopyTo(first, 0);
                        if (f > 40) moved |= !keys.AsSpan().SequenceEqual(first);
                        for (int i = 0; i < lit.Length; i++) lit[i] |= Light(keys[i]) > 60;
                    }
                    e.Render(0, keys); // starting over
                }
                catch (Exception x) { Check($"{e.Id} on {layout.Name}: {x.GetType().Name} {x.Message} {x.StackTrace?.Split('\n')[0].Trim()}", false); continue; }
                runs++;
                if (!moved && Keys.Count > 2) still.Add($"{e.Id}/{layout.Name}");
                if (!lit.Any(l => l) && Keys.Count > 2) dark.Add($"{e.Id}/{layout.Name}");
                if ((e.Id is "wave" or "bulbs" or "vortex" or "plasma" or "christmas" or "pulse" or "scanner" or "screen" or "colorwaves" || e.Id == "enter" && Keys.Current.Enter >= 0) && !lit.All(l => l)) unreached.Add($"{e.Id}/{layout.Name} {lit.Count(l => !l)}");
            }
        }
        Keys.Current = before;
        Rgb[] Frame(KeyEffect e, double at) { var keys = new Rgb[Keys.Count]; for (double t = 0; t <= at; t += .04) { if ((int)(t * 25) % 12 == 0) (e as IKeyReactive)?.KeyPressed((int)(t * 71) % Keys.Count); e.Render(t, keys); } return keys; }
        Sheet(layouts, "keyboards.png", () => Frame(new RainbowWave(), 1));
        var few = layouts.Where(l => l.Name is "full" or "96" or "40" or "pad").ToArray();
        Sheet(few.SelectMany(l => Enumerable.Repeat(l, 16)).ToArray(), "sizes.png", Turn(few.Length));
        Func<Rgb[]> Turn(int _)
        {
            int n = 0;
            return () => { var all = KeyEffect.CreateAll(); var shown = new[] { "christmas", "snow", "rain", "fireworks", "eclipse", "neon", "disco", "fireplace", "love", "twins", "snake", "ball", "magnet", "water", "gravity", "lightning" }; string id = shown[n++ % 16]; return Frame(all.First(e => e.Id == id), 2.4); };
        }
        Check($"{runs} runs: every effect on {layouts.Count} keyboards, from 1 to {layouts.Max(l => l.All.Length)} keys", runs == layouts.Count * KeyEffect.CreateAll().Length);
        Check($"they all move {string.Join(", ", still.Take(12))}", still.Count == 0);
        Check($"they all light something {string.Join(", ", dark.Take(12))}", dark.Count == 0);
        Check($"effects that cover everything reach every key {string.Join(", ", unreached.Take(12))}", unreached.Count == 0);
    }

    static int Light(Rgb c) => c.R + c.G + c.B;
}

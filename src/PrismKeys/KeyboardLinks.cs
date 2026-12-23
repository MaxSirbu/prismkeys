using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace PrismKeys;

/// <summary>One light of a keyboard: the key it is under, and where it is on the link's own layout, as far as each is known.</summary>
public sealed record LinkLed(string? Id, double? X = null, double? Y = null, bool IsKey = true);

/// <summary>A keyboard whose lights can be set one by one, however it is reached.</summary>
public interface IKeyboardLink : IDisposable
{
    LinkLed[] Leds { get; }
    /// <summary>The keyboard's shape, as well as it can be told.</summary>
    KeyLayout Layout { get; }
    /// <summary>Shows one colour per LED. Throws one of KeyboardSearch.IsLost's exceptions when the keyboard is gone. Disposing gives the lights back.</summary>
    void Send(ReadOnlySpan<Rgb> leds);
}

/// <param name="Key">Stays the same between runs, to remember the user's choice.</param>
/// <param name="Via">What the lights go through, for the list in the settings.</param>
/// <param name="Open">Returns null if the keyboard does not answer after all.</param>
/// <param name="Certain">False when another kind of keyboard could look the same: then it is only used if the user picks it.</param>
public sealed record FoundKeyboard(string Key, string Name, string Via, Func<IKeyboardLink?> Open, bool Certain = true);

public sealed record Connection(FoundKeyboard Found, IKeyboardLink Link);

/// <summary>Looks for keyboards, first those driven directly, then those reached through another program.</summary>
public static class KeyboardSearch
{
    public const string Automatic = "auto";

    /// <summary>In the order they are tried. The checks put their own here.</summary>
    internal static Func<IEnumerable<FoundKeyboard>>[] Providers =
        { AulaLink.Find, LampArrayLink.Find, VialLink.Find, UsbLink.Find, LogitechUsb.Find, OpenRgbLink.Find, ChromaLink.Find, SteelSeriesLink.Find, LogitechLink.Find };

    static readonly Dictionary<string, FoundKeyboard> inUse = new(); // by key: these are not asked again who they are

    static readonly object asking = new(); // one search at a time, so two questions to a keyboard never mix

    public static List<FoundKeyboard> Find()
    {
        lock (asking) return FindAll();
    }

    static List<FoundKeyboard> FindAll()
    {
        var all = new List<FoundKeyboard>();
        lock (inUse) all.AddRange(inUse.Values);
        foreach (var provider in Providers)
            foreach (var found in Ask(provider))
                if (!all.Exists(f => f.Key == found.Key)) all.Add(found);
        return all;
    }

    /// <param name="choice">A key, or Automatic for the first keyboard that answers.</param>
    public static Connection? Connect(string choice)
    {
        lock (asking) return ConnectTo(choice);
    }

    static Connection? ConnectTo(string choice)
    {
        foreach (var provider in Providers)
            foreach (var found in Ask(provider))
            {
                if (choice == Automatic ? !found.Certain : found.Key != choice) continue;
                try
                {
                    if (found.Open() is not { } opened) continue;
                    IKeyboardLink link = opened is AulaLink ? opened : new BackgroundLink(opened); // the cable to an Aula is quick and steady
                    lock (inUse) inUse[found.Key] = found;
                    return new(found, link);
                }
                catch (Exception e) when (IsLost(e)) { }
            }
        return null;
    }

    public static void Release(Connection? connection)
    {
        if (connection == null) return;
        try { connection.Link.Dispose(); }
        catch (Exception e) when (IsLost(e)) { }
        lock (inUse) inUse.Remove(connection.Found.Key);
    }

    internal static bool InUse(string key) { lock (inUse) return inUse.ContainsKey(key); }

    static List<FoundKeyboard> Ask(Func<IEnumerable<FoundKeyboard>> provider)
    {
        var found = new List<FoundKeyboard>();
        try { foreach (var f in provider()) found.Add(f); }
        catch (Exception e) when (IsLost(e)) { } // one that fails does not hide the others
        return found;
    }

    /// <summary>What can go wrong with a device or a program on the other side, as opposed to a mistake here.</summary>
    public static bool IsLost(Exception e) => e is Win32Exception or IOException or ObjectDisposedException or SocketException or HttpRequestException or OperationCanceledException
        or JsonException or InvalidDataException or UnauthorizedAccessException or DllNotFoundException or TimeoutException
        || e is AggregateException a && a.InnerExceptions.All(IsLost);
}

/// <summary>Which keys give each LED its colour.</summary>
public sealed class LedMap
{
    public KeyLayout Layout { get; }
    readonly int[][] keys;

    public LedMap(KeyLayout layout, LinkLed[] leds)
    {
        Layout = layout;
        keys = new int[leds.Length][];
        for (int i = 0; i < leds.Length; i++)
        {
            int key = leds[i].Id is { } id ? KeyFor(layout, id) : -1;
            if (key < 0 && leds[i] is { X: { } x, Y: { } y }) key = Nearest(layout, x, y);
            if (key >= 0) keys[i] = new[] { key };
        }
        if (keys.All(k => k == null)) // only a few zones, from left to right
            for (int i = 0; i < keys.Length; i++)
            {
                double from = layout.Width * i / keys.Length, to = layout.Width * (i + 1) / keys.Length;
                keys[i] = Enumerable.Range(0, layout.All.Length).Where(k => layout.All[k].CenterX >= from && layout.All[k].CenterX < to).ToArray();
                if (keys[i].Length == 0) keys[i] = new[] { Nearest(layout, (from + to) / 2, layout.Height / 2) };
            }
        else // a light of unknown place, such as a logo, goes with the LED next to it
            for (int i = 0; i < keys.Length; i++)
                keys[i] ??= Enumerable.Range(0, keys.Length).Where(j => keys[j] != null).OrderBy(j => Math.Abs(j - i)).Select(j => keys[j]).First();
    }

    static int KeyFor(KeyLayout layout, string id)
    {
        int key = layout.IndexOf(id);
        if (key < 0 && id == "`" && layout.IndexOf("F1") < 0) key = layout.IndexOf("Esc"); // small keyboards have Esc there
        return key;
    }

    static int Nearest(KeyLayout layout, double x, double y)
    {
        double Away(LedKey k)
        {
            double dx = Math.Max(0, Math.Max(k.X - x, x - k.X - k.W)), dy = Math.Max(0, Math.Max(k.Y - y, y - k.Y - k.H));
            return dx * dx + dy * dy + 1e-3 * Math.Abs(k.CenterX - x);
        }
        return Enumerable.Range(0, layout.All.Length).MinBy(i => Away(layout.All[i]));
    }

    public void Apply(ReadOnlySpan<Rgb> colors, Rgb[] leds)
    {
        for (int i = 0; i < leds.Length; i++)
        {
            var from = keys[i];
            if (from.Length == 1) { leds[i] = colors[from[0]]; continue; }
            int r = 0, g = 0, b = 0;
            foreach (int k in from) { r += colors[k].R; g += colors[k].G; b += colors[k].B; }
            leds[i] = new((byte)(r / from.Length), (byte)(g / from.Length), (byte)(b / from.Length));
        }
    }
}

/// <summary>Works out a keyboard's shape from what it tells about its lights.</summary>
public static class LinkLayout
{
    /// <param name="leds">Places, if any, are in key units.</param>
    /// <param name="exact">Whether the places were measured, or only say which row and column a key is in.</param>
    /// <param name="shape">The shape to use when the lights tell nothing.</param>
    /// <returns>The layout, and the same lights placed on it.</returns>
    public static (KeyLayout Layout, LinkLed[] Leds) Make(string name, LinkLed[] leds, bool exact, string shape = "full")
    {
        leds = leds.ToArray();
        bool placed = leds.Count(l => l is { IsKey: true, X: not null, Y: not null }) >= Math.Max(1, leds.Count(l => l.IsKey) / 2);
        if (placed && exact && !Array.Exists(leds, l => l.Id == "Fn")) // no keyboard reports its Fn key
        {
            double bottom = leds.Where(l => l.IsKey).Max(l => l.Y ?? 0);
            int fn = Array.FindIndex(leds, l => l is { IsKey: true, Id: null } && l.Y > bottom - .4);
            if (fn >= 0 && leds.Any(l => l.Id == "Space")) leds[fn] = leds[fn] with { Id = "Fn" };
        }
        var has = leds.Where(l => l.Id != null && KeyInfo.Known(l.Id)).Select(l => l.Id!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        double fit = 0;
        var match = has.Count >= 8 ? KeyShapes.Match(has, name, out fit) : null;

        if (match != null && fit > .8 && !(placed && exact)) return (match, exact ? leds : leds.Select(l => l with { X = null, Y = null }).ToArray());
        if (match != null && fit > .8 && Agree(match, leds) is { } moved) return (match, moved);
        if (placed) return FromPlaces(name, leds);
        if (match != null) return (match, leds);
        return (KeyShapes.Build(KeyShapes.Find(shape)!, name: name), leds);
    }

    /// <summary>The lights moved onto the shape, or null if their keys are not where the shape has them.</summary>
    static LinkLed[]? Agree(KeyLayout layout, LinkLed[] leds)
    {
        var both = leds.Where(l => l is { Id: not null, X: not null, Y: not null } && layout.IndexOf(l.Id) >= 0).Select(l => (Led: l, Key: layout.All[layout.IndexOf(l.Id!)])).ToArray();
        if (both.Length < 8) return null;
        var (ax, bx) = Line(both.Select(p => (p.Led.X!.Value, p.Key.CenterX)).ToArray());
        var (ay, by) = Line(both.Select(p => (p.Led.Y!.Value, p.Key.CenterY)).ToArray());
        int near = both.Count(p => Math.Abs(ax + bx * p.Led.X!.Value - p.Key.CenterX) < .7 && Math.Abs(ay + by * p.Led.Y!.Value - p.Key.CenterY) < .7);
        if (bx <= 0 || near < both.Length * .9) return null;
        return leds.Select(l => l with { X = ax + bx * l.X, Y = ay + by * l.Y }).ToArray();
    }

    static (double A, double B) Line((double X, double Y)[] points)
    {
        double mx = points.Average(p => p.X), my = points.Average(p => p.Y), spread = points.Sum(p => (p.X - mx) * (p.X - mx));
        double b = spread < 1e-9 ? 1 : points.Sum(p => (p.X - mx) * (p.Y - my)) / spread;
        return (my - b * mx, b);
    }

    static (KeyLayout, LinkLed[]) FromPlaces(string name, LinkLed[] leds)
    {
        var places = new List<(string Id, double X, double Y)>();
        for (int i = 0; i < leds.Length; i++)
        {
            if (leds[i] is not { IsKey: true, X: { } x, Y: { } y }) continue;
            var id = leds[i].Id is { } known && KeyInfo.Known(known) && !places.Exists(p => p.Id == known) ? known : "LED " + i;
            if (!places.Exists(p => Math.Abs(p.X - x) < .4 && Math.Abs(p.Y - y) < .4)) places.Add((id, x, y)); // a second light under the same key
        }
        var layout = KeyLayout.FromPlaces(name, places);
        double dx = layout.All[0].CenterX - places[0].X, dy = layout.All[0].CenterY - places[0].Y;
        return (layout, leds.Select((l, i) => l with { Id = layout.IndexOf("LED " + i) >= 0 ? "LED " + i : l.Id, X = l.X + dx, Y = l.Y + dy }).ToArray());
    }

    /// <summary>The shape the user picked for a keyboard, else the one it was found to have.</summary>
    public static KeyLayout Choose(KeyLayout found, LinkLed[] leds, string? shape, bool? iso)
    {
        var picked = KeyShapes.Find(shape ?? found.Shape);
        if (picked == null || shape == null && (iso == null || iso == found.Iso)) return found;
        var usual = KeyShapes.Build(picked, iso ?? found.Iso, name: found.Name);
        var has = leds.Where(l => l.Id != null).Select(l => l.Id!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!has.Overlaps(usual.All.Select(k => k.Id))) return usual;
        var own = KeyShapes.Build(picked, iso ?? found.Iso, has, found.Name);
        return own.All.Length >= usual.All.Length * .9 ? own : usual;
    }

    /// <summary>The shape of a keyboard whose maker's software does not tell it, from the name of the model.</summary>
    public static string ShapeOf(string model)
    {
        bool Has(params string[] words) => words.Any(w => model.Contains(w, StringComparison.OrdinalIgnoreCase));
        return Has("TKL", "Tenkeyless", "G410", "G413 SE TKL", "G PRO", "PRO Gaming Keyboard", "PRO X", "G515", "80HE") ? "tkl"
            : Has("Mini", "60%", " 60") ? "60"
            : Has("65%", " 65") ? "65"
            : Has("75%", " 75") ? "75x"
            : Has("96%", " 96", " 98") ? "96"
            : "full";
    }
}

/// <summary>Sends on its own thread and only ever the newest colours, so a slow keyboard or program never holds back the picture in the window.</summary>
public sealed class BackgroundLink : IKeyboardLink
{
    readonly IKeyboardLink inner;
    readonly Thread thread;
    readonly object gate = new();
    Rgb[]? next;
    Exception? failed;
    bool quit;

    public LinkLed[] Leds => inner.Leds;
    public KeyLayout Layout => inner.Layout;

    public BackgroundLink(IKeyboardLink inner)
    {
        this.inner = inner;
        thread = new Thread(Run) { IsBackground = true, Name = "Keyboard" };
        thread.Start();
    }

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        lock (gate)
        {
            if (failed != null) throw new IOException("The keyboard is gone", failed);
            next = leds.ToArray();
            Monitor.Pulse(gate);
        }
    }

    void Run()
    {
        try
        {
            while (true)
            {
                Rgb[] colors;
                lock (gate)
                {
                    while (next == null && !quit) Monitor.Wait(gate);
                    if (quit) return;
                    (colors, next) = (next!, null);
                }
                inner.Send(colors);
            }
        }
        catch (Exception e) when (KeyboardSearch.IsLost(e)) { lock (gate) failed = e; }
        finally
        {
            try { inner.Dispose(); }
            catch (Exception e) when (KeyboardSearch.IsLost(e)) { }
        }
    }

    public void Dispose()
    {
        lock (gate) { quit = true; Monitor.Pulse(gate); }
        thread.Join(2500); // long enough to give the lights back
    }
}

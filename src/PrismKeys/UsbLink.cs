using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace PrismKeys;

/// <summary>A keyboard model PrismKeys drives over the cable by itself, from Keyboards.txt.</summary>
/// <param name="Channels">Where its lights are controlled: the number of the USB interface, the usage page and the usage; null for any.</param>
/// <param name="Settings">What differs between models with the same commands, for the class that knows them.</param>
/// <param name="Ansi">The set of lights of a board with a long Enter, Iso of one with a tall Enter. Several, separated by commas, when the keyboard has to say which.</param>
public sealed record UsbModel(string Driver, int Vendor, int Product, (int? Interface, int? Page, int? Usage)[] Channels, string Name, string[] Settings, string[] Ansi, string[] Iso)
{
    /// <param name="Key">Null for a light that is not under a key PrismKeys knows.</param>
    /// <param name="Tall">Only boards with a tall Enter have it.</param>
    public readonly record struct Light(string? Key, int Number, int? Column, int? Row, bool Tall);

    static readonly Lazy<(UsbModel[] Models, Dictionary<string, Light[]> Sets)> data = new(Read);
    public static UsbModel[] All => data.Value.Models;
    public static Light[] Lights(string set) => data.Value.Sets[set];

    static (UsbModel[], Dictionary<string, Light[]>) Read()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PrismKeys.Keyboards.txt")!;
        using var reader = new StreamReader(stream);
        var models = new List<UsbModel>();
        var sets = new Dictionary<string, Light[]>();
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#')) continue;
            if (line.StartsWith("leds "))
            {
                var words = line.Split(' ');
                sets[words[1]] = words.Skip(2).Select(LightOf).ToArray();
                continue;
            }
            var p = line.Split('|').Select(x => x.Trim()).ToArray();
            int Hex(string x) => Convert.ToInt32(x, 16);
            var channels = p[2].Split(' ').Select(c => c.Split(':').Select(x => x == "*" ? (int?)null : Hex(x)).ToArray()).Select(c => (c[0], c[1], c[2])).ToArray();
            var ansi = p[5].Split(',');
            models.Add(new(p[0], Hex(p[1][..4]), Hex(p[1][5..]), channels, p[3], p[4].Split(','), ansi, p[6].Length > 0 && p[6] != p[5] ? p[6].Split(',') : ansi));
        }
        return (models.ToArray(), sets);
    }

    static Light LightOf(string word)
    {
        bool tall = word[0] == '!';
        int at = word.IndexOf('=');
        var key = word[(tall ? 1 : 0)..at];
        key = key == "eq" ? "=" : key == "Numeq" ? "Num=" : key;
        var rest = word[(at + 1)..].Split('@', ',');
        return new(key == "?" ? null : key, int.Parse(rest[0]), rest.Length > 1 ? int.Parse(rest[1]) : null, rest.Length > 1 ? int.Parse(rest[2]) : null, tall);
    }
}

/// <summary>
/// A keyboard of a big maker, driven over the cable without the maker's program. The commands are the ones OpenRGB documents.
/// Only those for live colours are here: none that the keyboard writes to its memory. Nothing is sent to a device that is not
/// one of the listed models, and the keyboard goes back to its own lights at the end wherever there is a command for that.
/// </summary>
public abstract class UsbLink : IKeyboardLink
{
    protected HidInfo Info = null!;
    protected UsbModel Model = null!;
    protected IHidPort Port = null!;
    /// <summary>The keyboard's own number for each light.</summary>
    protected int[] Numbers = Array.Empty<int>();
    /// <summary>Which of the model's sets of lights this one has.</summary>
    protected int Variant;

    Kind kind = null!;
    Rgb[]? sent;
    long sentAt, checkedAt = Environment.TickCount64;

    public LinkLed[] Leds { get; private set; } = Array.Empty<LinkLed>();
    public KeyLayout Layout { get; private set; } = null!;

    /// <summary>Takes the lights over.</summary>
    /// <returns>Whether the keyboard has a tall Enter; null when it does not say.</returns>
    protected abstract bool? Start();
    protected abstract void Show(ReadOnlySpan<Rgb> leds);
    /// <summary>Gives the lights back.</summary>
    protected virtual void End() { }

    // ---- which keyboards there are

    /// <param name="Output">The shortest output and feature reports that hold the commands.</param>
    /// <param name="Programs">The maker's programs, which would write over the lights all the time.</param>
    /// <param name="Certain">False when other makers use the same numbers, so only the user can tell.</param>
    sealed record Kind(Func<UsbLink> Make, int Output, int Feature, string Maker, string[] Programs, bool Certain = true);

    static readonly string[] Synapse = { "RazerAppEngine", "Razer Synapse 3", "Razer Synapse", "RzSDKServer" }, Icue = { "iCUE" }, Armoury = { "LightingService", "ArmouryCrate" },
        Steel = { "SteelSeriesGG", "SteelSeriesEngine" }, Ngenuity = { "NGENUITY", "NGenuity2" }, None = Array.Empty<string>();

    static readonly Dictionary<string, Kind> Kinds = new()
    {
        ["razer"] = new(() => new RazerUsb(), 0, 91, "Razer Synapse", Synapse),
        ["corsair"] = new(() => new CorsairUsb(), 65, 0, "Corsair iCUE", Icue),
        ["corsair2"] = new(() => new CorsairNewUsb(), 65, 0, "Corsair iCUE", Icue),
        ["steelseries"] = new(() => new ApexUsb(), 65, 513, "SteelSeries GG", Steel),
        ["steelm"] = new(() => new ApexM750Usb(), 0, 513, "SteelSeries GG", Steel),
        ["steelzones"] = new(() => new ApexZonesUsb(), 33, 0, "SteelSeries GG", Steel),
        ["hyperx4"] = new(() => new HyperXUsb(), 0, 65, "HyperX NGENUITY", Ngenuity),
        ["hyperxcore"] = new(() => new HyperXCoreUsb(), 65, 0, "HyperX NGENUITY", Ngenuity),
        ["hyperx44"] = new(() => new HyperXOrigins2Usb(), 64, 0, "HyperX NGENUITY", Ngenuity),
        ["hyperxfps"] = new(() => new HyperXPlanesUsb(), 0, 264, "HyperX NGENUITY", Ngenuity),
        ["hyperxelite"] = new(() => new HyperXPlanesUsb(), 0, 264, "HyperX NGENUITY", Ngenuity),
        ["asus"] = new(() => new AsusUsb(), 65, 0, "Armoury Crate", Armoury),
        ["wooting"] = new(() => new WootingUsb(), 129, 8, "Wootility", None),
        ["ducky"] = new(() => new DuckyUsb(), 65, 0, "Ducky", None),
        ["duckyone"] = new(() => new DuckyOneUsb(), 65, 0, "Ducky", None),
        ["skyloong"] = new(() => new SkyloongUsb(), 65, 0, "Skyloong", None, Certain: false),
        ["valkyrie"] = new(() => new ValkyrieUsb(), 0, 65, "Valkyrie", None, Certain: false),
        ["annepro"] = new(() => new AnneProUsb(), 64, 0, "ObinsKit", None),
    };

    /// <summary>Whether one of these programs is open.</summary>
    internal static Func<string[], bool> Running = names =>
    {
        bool found = false;
        foreach (var p in Process.GetProcesses())
        {
            found |= names.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase);
            p.Dispose();
        }
        return found;
    };

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> busy = new();

    /// <summary>The maker's program that has to be closed before this keyboard can be driven, or null.</summary>
    /// <param name="choice">The keyboard the user picked, or Automatic.</param>
    internal static string? InTheWay(string choice) => choice == KeyboardSearch.Automatic ? busy.Values.FirstOrDefault() : busy.GetValueOrDefault(choice);

    /// <summary>Whether the maker's program is open, which would write over the lights all the time.</summary>
    internal static bool IsBusy(string key, string maker, string[] programs)
    {
        if (programs.Length > 0 && Running(programs)) { busy[key] = maker; return true; }
        busy.TryRemove(key, out _);
        return false;
    }

    internal static void StopIfBusy(string maker, string[] programs)
    {
        if (programs.Length > 0 && Running(programs)) throw new IOException(maker + " was opened");
    }

    static IEnumerable<(UsbModel Model, Kind Kind, HidInfo Info)> Channels()
    {
        var all = Hid.List();
        var vendors = all.Select(d => (d.Vendor, d.Product)).ToHashSet();
        foreach (var model in UsbModel.All.Where(m => vendors.Contains((m.Vendor, m.Product))))
        {
            var kind = Kinds[model.Driver];
            foreach (var (number, page, usage) in model.Channels)
            {
                var fit = all.Where(d => (d.Vendor, d.Product) == (model.Vendor, model.Product) && (number == null || Interface(d.Path) == number)
                    && (page == null || d.UsagePage == page) && (usage == null || d.Usage == usage) && d.OutputLength >= kind.Output && d.FeatureLength >= kind.Feature).ToArray();
                foreach (var one in fit.GroupBy(d => Device(d.Path))) yield return (model, kind, one.First()); // one interface can have several channels
                if (fit.Length > 0) break;
            }
        }
    }

    static int? Interface(string path)
    {
        int at = path.IndexOf("&mi_", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? 0 : int.TryParse(path.AsSpan(at + 4, 2), System.Globalization.NumberStyles.HexNumber, null, out int n) ? n : null;
    }

    /// <summary>What the channels of one interface of one device have in common: \\?\hid#vid_1532&amp;pid_0241&amp;mi_02&amp;col01#8&amp;1a2b3c&amp;0&amp;0000#{...}</summary>
    internal static string Device(string path)
    {
        var parts = path.Split('#');
        return parts.Length < 3 ? path : parts[2][..Math.Max(0, parts[2].LastIndexOf('&'))];
    }

    public static IEnumerable<FoundKeyboard> Find()
    {
        var seen = new Dictionary<string, int>();
        foreach (var (model, kind, info) in Channels())
        {
            var key = $"usb:{model.Vendor:X4}:{model.Product:X4}" + (kind.Certain ? "" : ":" + model.Channels[0].Interface);
            int n = seen[key] = seen.GetValueOrDefault(key) + 1;
            if (n > 1) key += "#" + n;
            if (KeyboardSearch.InUse(key) || IsBusy(key, kind.Maker, kind.Programs)) continue;
            yield return new(key, model.Name, "USB", () => Open(model, kind, info), kind.Certain);
        }
    }

    static UsbLink? Open(UsbModel model, Kind kind, HidInfo info)
    {
        if (Hid.Open(info, info.OutputLength > 0 && kind.Output > 0) is not { } port) return null;
        var link = kind.Make();
        (link.Model, link.kind, link.Info, link.Port) = (model, kind, info, port);
        try
        {
            link.Place(link.Start());
            return link;
        }
        catch { port.Dispose(); throw; }
    }

    /// <summary>Works out which light is under which key.</summary>
    void Place(bool? tall)
    {
        var sets = tall == true ? Model.Iso : Model.Ansi;
        var lights = UsbModel.Lights(sets[Math.Min(Variant, sets.Length - 1)]);
        Numbers = lights.Select(l => l.Number).ToArray();
        bool keys = lights.Any(l => l.Key != null), pad = !keys && lights.Any(l => l.Row != null);
        var leds = lights.Select(l => new LinkLed(tall != true && l.Tall ? null : l.Key, l.Column, l.Row, l.Key != null || pad)).ToArray();
        (Layout, leds) = LinkLayout.Make(Model.Name, leds, exact: false, LinkLayout.ShapeOf(Model.Name));
        for (int i = 0; i < leds.Length; i++)
        {
            if (leds[i].Id != null || leds[i].X != null) continue;
            if (lights[i].Key is { } key) leds[i] = leds[i] with { Id = key }; // for when the user says that the Enter is tall
            else if (keys && lights[i] is { Column: { } c, Row: { } r }) // a glow around the board goes with the key next to it
                leds[i] = leds[i] with { Id = lights.Where(l => l is { Key: not null, Tall: false, Column: not null }).MinBy(l => Math.Pow(l.Column!.Value - c, 2) + 4 * Math.Pow(l.Row!.Value - r, 2)).Key };
        }
        Leds = leds;
    }

    // ---- what the makers have in common

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        if (sent != null && leds.SequenceEqual(sent) && Environment.TickCount64 - sentAt < 1000) return; // nothing new; now and then it is said again, since some fall asleep
        if (Environment.TickCount64 - checkedAt > 5000)
        {
            StopIfBusy(kind.Maker, kind.Programs);
            checkedAt = Environment.TickCount64;
        }
        Show(leds);
        sent = leds.ToArray();
        sentAt = Environment.TickCount64;
    }

    /// <summary>An output report without a number, with these bytes after it.</summary>
    protected byte[] Report(params byte[] start)
    {
        var report = new byte[Info.OutputLength];
        start.CopyTo(report, 1);
        return report;
    }

    protected void Write(params byte[] start) => Port.Write(Report(start));

    protected byte[] FeatureReport(params byte[] start)
    {
        var report = new byte[Info.FeatureLength];
        start.CopyTo(report, 1);
        return report;
    }

    /// <summary>Sends a report and waits for one back. Position 0 of the answer is the number of the report.</summary>
    protected byte[]? Ask(byte[] report, int milliseconds)
    {
        while (Port.Read(0) != null) { } // left over from before
        Port.Write(report);
        return Port.Read(milliseconds);
    }

    /// <summary>The time the makers' programs leave the keyboard between two reports.</summary>
    internal static Action<int> Pause = Thread.Sleep;

    /// <summary>The colours in order of the keyboard's own numbers, with black where there is no light.</summary>
    protected Rgb[] ByNumber(ReadOnlySpan<Rgb> leds, int count)
    {
        var all = new Rgb[count];
        for (int i = 0; i < leds.Length; i++) if (Numbers[i] < count) all[Numbers[i]] = leds[i];
        return all;
    }

    protected static byte[] Bytes(ReadOnlySpan<Rgb> colors)
    {
        var bytes = new byte[colors.Length * 3];
        for (int i = 0; i < colors.Length; i++) (bytes[i * 3], bytes[i * 3 + 1], bytes[i * 3 + 2]) = (colors[i].R, colors[i].G, colors[i].B);
        return bytes;
    }

    protected static ushort Crc(ReadOnlySpan<byte> bytes, ushort crc)
    {
        foreach (byte b in bytes)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++) crc = (ushort)((crc & 0x8000) != 0 ? crc << 1 ^ 0x1021 : crc << 1);
        }
        return crc;
    }

    public void Dispose()
    {
        try { End(); }
        catch (Exception e) when (KeyboardSearch.IsLost(e)) { }
        Port.Dispose();
    }
}

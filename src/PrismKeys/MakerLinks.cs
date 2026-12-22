using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace PrismKeys;

/// <summary>A keyboard its maker's program shows as 22 columns by 6 rows, without telling which of them it really has.</summary>
static class LightGrid
{
    public const int Columns = 22, Rows = 6;

    /// <summary>Gives every place in the grid a key: its own, else the nearest one in the row, because a long key can have more lights than one.</summary>
    public static LinkLed[] Fill(IReadOnlyDictionary<int, string> keys) => Enumerable.Range(0, Columns * Rows).Select(cell =>
    {
        int row = cell / Columns;
        int near = keys.Keys.Where(k => k / Columns == row).OrderBy(k => Math.Abs(k - cell)).ThenBy(k => k).First();
        return new LinkLed(keys[near]);
    }).ToArray();
}

/// <summary>Talks to a program on this computer, never through a proxy.</summary>
static class Local
{
    static readonly HttpClient http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(2), ConnectCallback = Connect }) { Timeout = TimeSpan.FromSeconds(3) };

    /// <summary>"localhost" can mean two addresses, and Windows takes two seconds to give up on the wrong one.</summary>
    static ValueTask<Stream> Connect(SocketsHttpConnectionContext to, CancellationToken cancel)
    {
        int port = to.DnsEndPoint.Port;
        var address = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port && e.AddressFamily == AddressFamily.InterNetwork) ? IPAddress.Loopback : IPAddress.IPv6Loopback;
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try { socket.Connect(address, port); return new(new NetworkStream(socket, true)); }
        catch { socket.Dispose(); throw; }
    }

    public static JsonElement Call(HttpMethod method, string url, string? json)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsLoopback) throw new InvalidDataException("Not on this computer");
        using var request = new HttpRequestMessage(method, uri);
        if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = http.Send(request);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(response.Content.ReadAsStream());
        var text = reader.ReadToEnd();
        return text.TrimStart().StartsWith('{') ? JsonDocument.Parse(text).RootElement : default;
    }
}

/// <summary>Razer keyboards, through Razer Synapse with Chroma Connect.</summary>
public sealed class ChromaLink : IKeyboardLink
{
    internal static int Port = 54235;
    static readonly string[] Models = { "BlackWidow", "Huntsman", "Ornata", "DeathStalker", "Cynosa", "Keyboard" };

    /// <summary>Key by place: row times 256 plus column, as Razer numbers them.</summary>
    const string Places = "Esc:001 F1:003 F2:004 F3:005 F4:006 F5:007 F6:008 F7:009 F8:00A F9:00B F10:00C F11:00D F12:00E PrtSc:00F ScrLk:010 Pause:011 "
        + "`:101 1:102 2:103 3:104 4:105 5:106 6:107 7:108 8:109 9:10A 0:10B -:10C =:10D Backspace:10E Insert:10F Home:110 PgUp:111 NumLock:112 Num/:113 Num*:114 Num-:115 "
        + "Tab:201 Q:202 W:203 E:204 R:205 T:206 Y:207 U:208 I:209 O:20A P:20B [:20C ]:20D \\:20E Delete:20F End:210 PgDn:211 Num7:212 Num8:213 Num9:214 Num+:215 "
        + "CapsLock:301 A:302 S:303 D:304 F:305 G:306 H:307 J:308 K:309 L:30A ;:30B ':30C Enter:30E Num4:312 Num5:313 Num6:314 "
        + "LShift:401 IsoKey:402 Z:403 X:404 C:405 V:406 B:407 N:408 M:409 ,:40A .:40B /:40C RShift:40E Up:410 Num1:412 Num2:413 Num3:414 NumEnter:415 "
        + "LCtrl:501 LWin:502 LAlt:503 Space:507 RAlt:50B Fn:50C Menu:50D RCtrl:50E Left:50F Down:510 Right:511 Num0:513 Num.:514";

    static readonly LinkLed[] Grid = LightGrid.Fill(Places.Split(' ').Select(w => (Id: w[..^4], At: int.Parse(w[^3..], NumberStyles.HexNumber)))
        .ToDictionary(p => (p.At >> 8) * LightGrid.Columns + (p.At & 0xFF), p => p.Id));

    readonly string session;
    DateTime beat;

    public LinkLed[] Leds => Grid;
    public KeyLayout Layout { get; }

    public static IEnumerable<FoundKeyboard> Find()
    {
        var info = Hid.List().FirstOrDefault(d => d.Vendor == 0x1532 && Models.Any(m => d.Name.Contains(m, StringComparison.OrdinalIgnoreCase)));
        if (info == null || !OpenRgbLink.Listens(Port)) yield break;
        yield return new($"razer:{info.Product:X4}", info.Name, "Razer Synapse", () => new ChromaLink(info.Name));
    }

    ChromaLink(string name)
    {
        var about = JsonSerializer.Serialize(new { title = "PrismKeys", description = "RGB animations for keyboards", author = new { name = "PrismKeys", contact = "PrismKeys" }, device_supported = new[] { "keyboard" }, category = "application" });
        var answer = Local.Call(HttpMethod.Post, $"http://localhost:{Port}/razer/chromasdk", about);
        session = answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("uri", out var uri) ? uri.GetString()! : throw new InvalidDataException("Synapse refused");
        Layout = KeyShapes.Build(KeyShapes.Find(LinkLayout.ShapeOf(name))!, has: Grid.Select(l => l.Id!).ToHashSet(StringComparer.OrdinalIgnoreCase), name: name);
    }

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        var text = new StringBuilder("{\"effect\":\"CHROMA_CUSTOM\",\"param\":[");
        for (int row = 0; row < LightGrid.Rows; row++)
        {
            text.Append(row == 0 ? "[" : ",[");
            for (int c = 0; c < LightGrid.Columns; c++)
            {
                var color = leds[row * LightGrid.Columns + c];
                text.Append(c == 0 ? "" : ",").Append(color.R | color.G << 8 | color.B << 16);
            }
            text.Append(']');
        }
        Local.Call(HttpMethod.Put, session + "/keyboard", text.Append("]}").ToString());
        if ((DateTime.UtcNow - beat).TotalSeconds < 5) return;
        Local.Call(HttpMethod.Put, session + "/heartbeat", null);
        beat = DateTime.UtcNow;
    }

    public void Dispose() => Local.Call(HttpMethod.Delete, session, null);
}

/// <summary>SteelSeries keyboards with a light under every key, through SteelSeries GG.</summary>
public sealed class SteelSeriesLink : IKeyboardLink
{
    internal static string Address = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SteelSeries", "SteelSeries Engine 3", "coreProps.json");
    const string Game = "PRISMKEYS", Event = "LIGHTS";

    /// <summary>Their grid is laid over a full-size keyboard; every place takes the key it falls on.</summary>
    static readonly LinkLed[] Grid = MakeGrid();

    readonly string server;

    public LinkLed[] Leds => Grid;
    public KeyLayout Layout { get; }

    static LinkLed[] MakeGrid()
    {
        var full = KeyShapes.Build(KeyShapes.Find("full")!);
        return Enumerable.Range(0, LightGrid.Columns * LightGrid.Rows).Select(cell =>
        {
            double x = (cell % LightGrid.Columns + .5) * full.Width / LightGrid.Columns, y = full.All[full.Rows[cell / LightGrid.Columns][0]].CenterY;
            return new LinkLed(full.All.Where(k => k.Y < y && k.Y + k.H > y).MinBy(k => Math.Max(0, Math.Abs(k.CenterX - x) - k.W / 2))!.Id);
        }).ToArray();
    }

    public static IEnumerable<FoundKeyboard> Find()
    {
        var info = Hid.List().FirstOrDefault(d => d.Vendor == 0x1038 && d.Name.Contains("Apex", StringComparison.OrdinalIgnoreCase));
        if (info == null || !File.Exists(Address)) yield break;
        yield return new($"steelseries:{info.Product:X4}", info.Name, "SteelSeries GG", () => new SteelSeriesLink(info.Name));
    }

    SteelSeriesLink(string name)
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Address));
        server = "http://" + (file.RootElement.TryGetProperty("address", out var a) ? a.GetString() : throw new InvalidDataException("No address"));
        Post("game_metadata", new { game = Game, game_display_name = "PrismKeys", developer = "PrismKeys" });
        Post("bind_game_event", new Dictionary<string, object> { ["game"] = Game, ["event"] = Event, ["value_optional"] = true,
            ["handlers"] = new[] { new Dictionary<string, object> { ["device-type"] = "rgb-per-key-zones", ["mode"] = "bitmap" } } });
        Layout = KeyShapes.Build(KeyShapes.Find(LinkLayout.ShapeOf(name))!, name: name);
    }

    void Post(string what, object data) => Local.Call(HttpMethod.Post, $"{server}/{what}", JsonSerializer.Serialize(data));

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        var bitmap = new int[leds.Length][];
        for (int i = 0; i < leds.Length; i++) bitmap[i] = new int[] { leds[i].R, leds[i].G, leds[i].B };
        Post("game_event", new Dictionary<string, object> { ["game"] = Game, ["event"] = Event, ["data"] = new { frame = new { bitmap } } });
    }

    public void Dispose() => Post("stop_game", new { game = Game });
}

/// <summary>Logitech keyboards with a light under every key, through the library that G HUB installs for games.</summary>
public sealed class LogitechLink : IKeyboardLink
{
    /// <summary>What the library can do. The checks put their own in its place.</summary>
    internal interface ILibrary : IDisposable
    {
        bool Start();
        void SetKey(int scan, int red, int green, int blue); // percent
    }

    internal static Func<ILibrary?> Load = Library.TryLoad;

    static readonly Dictionary<int, string> Models = new()
    {
        [0xC32B] = "G910", [0xC335] = "G910", [0xC330] = "G410", [0xC331] = "G810", [0xC337] = "G810", [0xC339] = "G PRO", [0xC33C] = "G513", [0xC342] = "G512", [0xC33F] = "G815",
        [0xC33E] = "G915", [0xC541] = "G915", [0xC343] = "G915 TKL", [0xC359] = "G915 X", [0xC547] = "G915 X TKL", [0xC358] = "G515", [0xC363] = "G515 Rapid TKL",
    };

    readonly ILibrary library;
    readonly int[] scans;
    readonly Rgb[] sent;
    bool first = true;

    public LinkLed[] Leds { get; }
    public KeyLayout Layout { get; }

    public static IEnumerable<FoundKeyboard> Find()
    {
        foreach (int product in Hid.List().Where(d => d.Vendor == 0x046D && Models.ContainsKey(d.Product)).Select(d => d.Product).Distinct())
            yield return new($"logitech:{product:X4}", "Logitech " + Models[product], "Logitech G HUB", () => Open(Models[product]));
    }

    static LogitechLink? Open(string model)
    {
        if (Load() is not { } library) return null;
        if (library.Start()) return new(library, model);
        library.Dispose();
        return null;
    }

    LogitechLink(ILibrary library, string model)
    {
        this.library = library;
        var keys = KeyInfo.All.Where(k => k.Scan != 0).ToArray();
        (scans, Leds, sent) = (keys.Select(k => k.Scan).ToArray(), keys.Select(k => new LinkLed(k.Id)).ToArray(), new Rgb[keys.Length]);
        Layout = KeyShapes.Build(KeyShapes.Find(LinkLayout.ShapeOf(model))!, name: "Logitech " + model);
    }

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        for (int i = 0; i < leds.Length; i++)
        {
            if (!first && leds[i] == sent[i]) continue;
            library.SetKey(scans[i], Percent(leds[i].R), Percent(leds[i].G), Percent(leds[i].B));
            sent[i] = leds[i];
        }
        first = false;
        static int Percent(byte level) => (level * 100 + 127) / 255;
    }

    public void Dispose() => library.Dispose();

    sealed unsafe class Library : ILibrary
    {
        const string Registered = @"SOFTWARE\Classes\CLSID\{a6519e67-7632-4375-afdf-caa889744403}\ServerBinary"; // where Logitech's program says its library is

        readonly nint handle;
        readonly delegate* unmanaged[Cdecl]<byte> init;
        readonly delegate* unmanaged[Cdecl]<int, byte> target;
        readonly delegate* unmanaged[Cdecl]<int, int, int, int, byte> set;
        readonly delegate* unmanaged[Cdecl]<void> shutdown;

        Library(nint handle)
        {
            this.handle = handle;
            init = (delegate* unmanaged[Cdecl]<byte>)NativeLibrary.GetExport(handle, "LogiLedInit");
            target = (delegate* unmanaged[Cdecl]<int, byte>)NativeLibrary.GetExport(handle, "LogiLedSetTargetDevice");
            set = (delegate* unmanaged[Cdecl]<int, int, int, int, byte>)NativeLibrary.GetExport(handle, "LogiLedSetLightingForKeyWithKeyName");
            shutdown = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(handle, "LogiLedShutdown");
        }

        public static Library? TryLoad()
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Registered);
            if (key?.GetValue(null) is not string path || !File.Exists(path) || !NativeLibrary.TryLoad(path, out nint handle)) return null;
            try { return new(handle); }
            catch (EntryPointNotFoundException) { NativeLibrary.Free(handle); return null; }
        }

        public bool Start() => init() != 0 && target(4) != 0; // 4: keyboards with a light under every key
        public void SetKey(int scan, int red, int green, int blue) => set(scan, red, green, blue);
        public void Dispose() => shutdown(); // the library stays loaded: it has threads of its own
    }
}

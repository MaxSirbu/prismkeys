using System.Buffers.Binary;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace PrismKeys;

/// <summary>Any keyboard OpenRGB knows, through the server built into it (Settings, SDK Server). It listens only on this computer.</summary>
public sealed class OpenRgbLink : IKeyboardLink
{
    const int Version = 4, KeyboardType = 5, LongestAnswer = 16 << 20;
    internal static int Port = 6742;
    internal const string Name = "OpenRGB";

    internal static string Warning => Lang.T("Through OpenRGB, PrismKeys cannot tell for certain that this keyboard does not save every color to its own memory, which wears out with use. Models known to do so are left out. If in doubt, do not leave animations on it.",
        "Prin OpenRGB, PrismKeys nu poate ști sigur că tastatura nu salvează fiecare culoare în memoria ei, care se uzează. Modelele despre care se știe că fac asta sunt excluse. Dacă ai dubii, nu lăsa animații pe ea.");

    /// <summary>OpenRGB's mark for modes the keyboard writes to its own memory. That memory lasts for some tens of thousands of
    /// writes: an animation would use it up within the hour, so such keyboards are left out.</summary>
    const int SavesByItself = 1 << 9;

    /// <summary>The ones that do it without being marked, and two (GK104 Pro, Valkyrie) of which nobody says clearly that they do not.</summary>
    static readonly string[] WritesToMemory = { "Epomaker", "Akko", "Attack Shark", "Royuan", "Keychron Gaming Keyboard", "GK68HE", "GK104", "Valkyrie" };

    readonly TcpClient client;
    readonly NetworkStream stream;
    int device;

    public LinkLed[] Leds { get; private set; } = Array.Empty<LinkLed>();
    public KeyLayout Layout { get; private set; } = null!;

    internal sealed record Controller(int Index, int Type, string Name, string Serial, string[] Lights, (int Column, int Row)?[] Places, bool Wears = false)
    {
        public string Key => $"openrgb:{Name}:{Serial}";
        public bool IsKeyboard => Type == KeyboardType || Lights.Count(l => KeyOf(l) != null) >= 8;
    }

    /// <summary>Whether a program on this computer waits for connections there. Trying to connect would take two seconds when there is none.</summary>
    internal static bool Listens(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

    public static IEnumerable<FoundKeyboard> Find()
    {
        if (!Listens(Port)) yield break;
        List<Controller> all;
        using (var link = new OpenRgbLink()) all = link.Controllers();
        var seen = new Dictionary<string, int>();
        foreach (var c in all.Where(c => c is { IsKeyboard: true, Wears: false } && c.Lights.Length > 0))
        {
            int n = seen[c.Key] = seen.GetValueOrDefault(c.Key) + 1;
            yield return new(n > 1 ? c.Key + "#" + n : c.Key, c.Name, Name, () => Open(c.Key, n));
        }
    }

    static OpenRgbLink? Open(string key, int which)
    {
        var link = new OpenRgbLink();
        try
        {
            if (link.Controllers().Where(c => c is { IsKeyboard: true, Wears: false } && c.Key == key).Skip(which - 1).FirstOrDefault() is not { } c) { link.Dispose(); return null; }
            link.Take(c);
            return link;
        }
        catch { link.Dispose(); throw; }
    }

    OpenRgbLink()
    {
        client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true, SendTimeout = 3000, ReceiveTimeout = 3000 };
        try
        {
            client.Connect("127.0.0.1", Port);
            stream = client.GetStream();
            Write(0, 40, BitConverter.GetBytes(Version));
            server = Math.Min(Version, BitConverter.ToInt32(Answer(40)));
            Write(0, 50, Encoding.ASCII.GetBytes("PrismKeys\0"));
        }
        catch { client.Dispose(); throw; }
    }

    readonly int server;

    void Write(int id, int packet, ReadOnlySpan<byte> data)
    {
        var bytes = new byte[16 + data.Length];
        "ORGB"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), id);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), packet);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), data.Length);
        data.CopyTo(bytes.AsSpan(16));
        stream.Write(bytes);
    }

    byte[] Answer(int packet)
    {
        var header = new byte[16];
        while (true)
        {
            stream.ReadExactly(header);
            int kind = BitConverter.ToInt32(header, 8), size = BitConverter.ToInt32(header, 12);
            if (!header.AsSpan(0, 4).SequenceEqual("ORGB"u8) || size is < 0 or > LongestAnswer) throw new InvalidDataException("Not OpenRGB");
            var data = new byte[size];
            stream.ReadExactly(data);
            if (kind == packet) return data;
            if (kind == 100 && Layout != null) throw new IOException("OpenRGB's list of devices changed"); // numbers may have moved: look again
        }
    }

    List<Controller> Controllers()
    {
        Write(0, 0, default);
        int count = BitConverter.ToInt32(Answer(0));
        var all = new List<Controller>();
        for (int i = 0; i < Math.Clamp(count, 0, 256); i++)
        {
            Write(i, 1, server >= 1 ? BitConverter.GetBytes(server) : default);
            all.Add(Read(i, Answer(1), server));
        }
        return all;
    }

    internal static Controller Read(int index, byte[] data, int version)
    {
        int at = 0;
        int Int() { at += 4; return BitConverter.ToInt32(data, at - 4); }
        int Short() { at += 2; return BitConverter.ToUInt16(data, at - 2); }
        string Text() { int n = Short(); at += n; return Encoding.UTF8.GetString(data, at - n, n).TrimEnd('\0'); }
        try
        {
            Int(); // the size
            int type = Int();
            var name = Text();
            if (version >= 1) Text(); // maker
            Text(); Text(); // description, version
            var serial = Text();
            Text(); // where it is plugged in
            int modes = Short();
            Int();
            var saves = new Dictionary<string, bool>();
            for (int m = 0; m < modes; m++)
            {
                var mode = Text();
                Int();
                saves[mode] = (Int() & SavesByItself) != 0;
                at += 4 * (version >= 3 ? 10 : 7);
                int colors = Short();
                at += colors * 4;
            }
            var maps = new List<(int First, int Height, int Width, int[] Cells)>();
            int zones = Short(), first = 0;
            for (int z = 0; z < zones; z++)
            {
                Text();
                Int(); Int(); Int(); // kind, least and most lights
                int lights = Int();
                if (Short() > 0)
                {
                    int height = Int(), width = Int();
                    if (height is < 0 or > 256 || width is < 0 or > 256) throw new InvalidDataException("Bad map");
                    maps.Add((first, height, width, Enumerable.Range(0, height * width).Select(_ => Int()).ToArray()));
                }
                if (version >= 4)
                {
                    int segments = Short();
                    for (int s = 0; s < segments; s++) { Text(); Int(); Int(); Int(); }
                }
                first += lights;
            }
            var names = new string[Short()];
            for (int i = 0; i < names.Length; i++) { names[i] = Text(); Int(); }
            var places = new (int, int)?[names.Length];
            foreach (var (from, _, width, cells) in maps)
                for (int c = 0; c < cells.Length; c++)
                    if (cells[c] >= 0 && from + cells[c] < places.Length) places[from + cells[c]] ??= (c % width, c / width); // -1: no light there
            var used = new[] { "Direct", "Custom", "Static" }.FirstOrDefault(saves.ContainsKey); // the one OpenRGB picks for programs
            return new(index, type, name, serial, names, places, used != null && saves[used] || Array.Exists(WritesToMemory, w => name.Contains(w, StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) { throw new InvalidDataException("OpenRGB sent something unexpected", e); }
    }

    void Take(Controller c)
    {
        device = c.Index;
        bool ansi = c.Lights.Any(l => l is "Key: \\" or "Key: \\ (ANSI)");
        var leds = c.Lights.Select((l, i) => new LinkLed(KeyOf(l) is { } id && !(id == "IsoKey" && ansi) ? id : null, // many list the keys of both kinds of board
            c.Places[i]?.Column, c.Places[i]?.Row, IsKey: c.Places[i] != null || KeyOf(l) != null)).ToArray();
        (var layout, Leds) = LinkLayout.Make(c.Name, leds, exact: false, LinkLayout.ShapeOf(c.Name));
        Write(device, 1100, default); // the mode in which programs choose the colours
        Layout = layout;
    }

    /// <summary>The key an LED's name stands for, or null.</summary>
    internal static string? KeyOf(string light)
    {
        if (!light.StartsWith("Key: ")) return null;
        var name = light[5..];
        if (Names.TryGetValue(name, out var id)) return id;
        if (name.StartsWith("Number Pad ")) id = name[11..] == "Enter" ? "NumEnter" : "Num" + name[11..];
        else id = name;
        return KeyInfo.Known(id) ? KeyInfo.Of(id).Id : null;
    }

    static readonly Dictionary<string, string> Names = new()
    {
        ["Escape"] = "Esc", ["Print Screen"] = "PrtSc", ["Scroll Lock"] = "ScrLk", ["Pause/Break"] = "Pause", ["Page Up"] = "PgUp", ["Page Down"] = "PgDn", ["Caps Lock"] = "CapsLock",
        ["\\ (ANSI)"] = "\\", ["#"] = "\\", ["\\ (ISO)"] = "IsoKey", ["Enter (ISO)"] = "Enter", ["+"] = "=", ["Num Lock"] = "NumLock",
        ["Left Shift"] = "LShift", ["Right Shift"] = "RShift", ["Left Control"] = "LCtrl", ["Right Control"] = "RCtrl", ["Left Windows"] = "LWin", ["Right Windows"] = "RWin",
        ["Left Alt"] = "LAlt", ["Right Alt"] = "RAlt", ["Left Fn"] = "Fn", ["Right Fn"] = "Fn",
        ["Up Arrow"] = "Up", ["Down Arrow"] = "Down", ["Left Arrow"] = "Left", ["Right Arrow"] = "Right",
    };

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        var data = new byte[6 + leds.Length * 4];
        BinaryPrimitives.WriteInt32LittleEndian(data, data.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)leds.Length);
        for (int i = 0; i < leds.Length; i++) (data[6 + i * 4], data[7 + i * 4], data[8 + i * 4]) = (leds[i].R, leds[i].G, leds[i].B);
        Write(device, 1050, data);
        Write(0, 0, default); // it answers in order, so the next colours wait until these are taken
        Answer(0);
    }

    public void Dispose() => client.Dispose();
}

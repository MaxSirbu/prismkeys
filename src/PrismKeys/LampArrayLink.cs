using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;

namespace PrismKeys;

/// <summary>
/// Keyboards made for Windows' Dynamic Lighting. They follow the lighting page of the USB standard, so one description fits
/// every maker's: the keyboard says how many lamps it has, where each one is and which key it lights.
/// </summary>
public sealed class LampArrayLink : IKeyboardLink
{
    const int Page = 0x59, Keyboard = 1, MostLamps = 1024;

    readonly IHidPort port;
    readonly Reports reports;
    readonly int length;
    readonly bool[] programmable;
    readonly double interval;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Rgb[] sent;
    double sentAt = double.NegativeInfinity, wholeAt = double.NegativeInfinity;

    public LinkLed[] Leds { get; }
    public KeyLayout Layout { get; }

    /// <summary>The numbers of the six standard reports, and how many lamps one update can hold.</summary>
    sealed record Reports(byte Attributes, byte Request, byte Response, byte Update, byte Control, int PerUpdate);

    public static IEnumerable<FoundKeyboard> Find()
    {
        var seen = new Dictionary<string, int>();
        foreach (var info in Hid.List().Where(d => d.UsagePage == Page && d.Usage == 1))
        {
            var key = $"lamps:{info.Vendor:X4}:{info.Product:X4}";
            int n = seen[key] = seen.GetValueOrDefault(key) + 1;
            if (n > 1) key += "#" + n;
            if (KeyboardSearch.InUse(key) || !IsKeyboard(info)) continue; // it can also be a mouse or a lamp
            yield return new(key, info.Name.Length > 0 ? info.Name : "Dynamic Lighting", "Dynamic Lighting", () => Open(info));
        }
    }

    static Reports? ReportsOf(HidInfo info)
    {
        var fields = Hid.Fields(info, Page);
        byte Of(int group) => (byte)(fields.FirstOrDefault(f => f.Group == group)?.Report ?? 0);
        int per = fields.FirstOrDefault(f => f is { Group: 0x50, Usage: 0x21 })?.Count ?? 0;
        var r = new Reports(Of(0x02), Of(0x20), Of(0x22), Of(0x50), Of(0x70), per);
        bool whole = r.Attributes != 0 && r.Request != 0 && r.Response != 0 && r.Update != 0 && r.Control != 0 && per is > 0 and <= 64;
        return whole && info.FeatureLength >= Math.Max(3 + per * 6, 29) ? r : null; // anything else does not follow the standard
    }

    static byte[] Attributes(IHidPort port, Reports reports, int length)
    {
        var reply = new byte[length];
        reply[0] = reports.Attributes;
        port.GetFeature(reply);
        return reply;
    }

    static int Kind(byte[] attributes) => BinaryPrimitives.ReadInt32LittleEndian(attributes.AsSpan(15));

    static bool IsKeyboard(HidInfo info)
    {
        if (ReportsOf(info) is not { } reports) return false;
        using var port = Hid.Open(info, false);
        try { return port != null && Kind(Attributes(port, reports, info.FeatureLength)) == Keyboard; }
        catch (Exception e) when (KeyboardSearch.IsLost(e)) { return false; }
    }

    static LampArrayLink? Open(HidInfo info)
    {
        if (ReportsOf(info) is not { } reports || Hid.Open(info, false) is not { } port) return null;
        try { return new(info, port, reports); }
        catch { port.Dispose(); throw; }
    }

    LampArrayLink(HidInfo info, IHidPort port, Reports reports)
    {
        (this.port, this.reports, length) = (port, reports, info.FeatureLength);
        var about = Attributes(port, reports, length);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(about.AsSpan(1));
        if (count is 0 or > MostLamps) throw new InvalidDataException("No lamps");
        interval = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(about.AsSpan(19)) / 1e6, 0, .5);
        var leds = new LinkLed[count];
        programmable = new bool[count];
        var ask = new byte[length];
        ask[0] = reports.Request;
        port.SetFeature(ask); // lamp 0; after every answer the keyboard moves on to the next one
        for (int n = 0; n < count; n++)
        {
            var lamp = new byte[length];
            lamp[0] = reports.Response;
            port.GetFeature(lamp);
            int id = BinaryPrimitives.ReadUInt16LittleEndian(lamp.AsSpan(1));
            if (id != n) // one that does not move on by itself
            {
                BinaryPrimitives.WriteUInt16LittleEndian(ask.AsSpan(1), (ushort)n);
                port.SetFeature(ask);
                port.GetFeature(lamp);
                if (BinaryPrimitives.ReadUInt16LittleEndian(lamp.AsSpan(1)) != n) throw new InvalidDataException("Lamps out of order");
            }
            double Units(int at) => BinaryPrimitives.ReadInt32LittleEndian(lamp.AsSpan(at)) / 19050.0; // from micrometres
            int purposes = BinaryPrimitives.ReadInt32LittleEndian(lamp.AsSpan(19));
            programmable[n] = lamp[27] != 0;
            leds[n] = new(KeyInfo.FromUsb(lamp[28]), Units(3), Units(7), IsKey: lamp[28] != 0 || (purposes & 1) != 0); // 1: lights a control
        }
        bool placed = leds.Select(l => (l.X, l.Y)).Distinct().Count() > count / 2;
        if (!placed) leds = leds.Select(l => l with { X = null, Y = null }).ToArray(); // some say every lamp is at 0, 0
        (Layout, Leds) = LinkLayout.Make(info.Name.Length > 0 ? info.Name : "Dynamic Lighting", leds, exact: placed);
        sent = new Rgb[count];
        Control(false);
    }

    /// <summary>Whether the keyboard shows its own effect.</summary>
    void Control(bool own)
    {
        var report = new byte[length];
        (report[0], report[1]) = (reports.Control, (byte)(own ? 1 : 0));
        port.SetFeature(report);
    }

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        double now = clock.Elapsed.TotalSeconds;
        if (now - sentAt < interval) { Thread.Sleep((int)Math.Ceiling((interval - (now - sentAt)) * 1000)); now = clock.Elapsed.TotalSeconds; }
        bool whole = now - wholeAt > 2; // everything again now and then, in case Windows drew over it
        if (whole) wholeAt = now;
        var changed = new List<int>();
        for (int i = 0; i < leds.Length; i++) if (programmable[i] && (whole || leds[i] != sent[i])) changed.Add(i);
        if (changed.Count == 0) return;
        for (int from = 0; from < changed.Count; from += reports.PerUpdate)
        {
            int n = Math.Min(reports.PerUpdate, changed.Count - from);
            var report = new byte[length];
            (report[0], report[1], report[2]) = (reports.Update, (byte)n, (byte)(from + n == changed.Count ? 1 : 0)); // 1: show it all now
            for (int i = 0; i < n; i++)
            {
                int lamp = changed[from + i], at = 3 + reports.PerUpdate * 2 + i * 4;
                BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(3 + i * 2), (ushort)lamp);
                (report[at], report[at + 1], report[at + 2], report[at + 3]) = (leds[lamp].R, leds[lamp].G, leds[lamp].B, 255);
            }
            port.SetFeature(report);
        }
        leds.CopyTo(sent);
        sentAt = now;
    }

    public void Dispose()
    {
        try { Control(true); }
        catch (Exception e) when (KeyboardSearch.IsLost(e)) { }
        port.Dispose();
    }
}

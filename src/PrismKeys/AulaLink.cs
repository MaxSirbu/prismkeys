using System.ComponentModel;

namespace PrismKeys;

/// <summary>
/// The lighting channel of the Aula F75 and its relatives, over the cable (258A:010C, 520-byte feature report 06).
/// Only two commands are ever sent: the model query, and live colour frames, which the keyboard does not store.
/// When frames stop, the keyboard returns to its own effect. A model that is not in AulaModel is left alone.
/// </summary>
public sealed class AulaLink : IKeyboardLink
{
    const int ReportLength = 520;
    public const string KeyPrefix = "aula:";

    readonly IHidPort port;
    readonly AulaModel model;
    readonly byte[] packet = new byte[ReportLength];

    public LinkLed[] Leds { get; }
    public KeyLayout Layout => model.Layout;

    AulaLink(IHidPort port, AulaModel model)
    {
        (this.port, this.model) = (port, model);
        Leds = model.Leds.Select(l => new LinkLed(l.Id)).ToArray();
        new byte[] { 0x06, 0x08, 0x00, 0x00, 0x01, 0x00, 0x7A, 0x01 }.CopyTo(packet, 0);
    }

    static IEnumerable<HidInfo> Channels() => Hid.List().Where(d => (d.Vendor, d.Product, d.UsagePage, d.FeatureLength) == (0x258A, 0x010C, 0xFF00, ReportLength)
        && d.Path.Contains("mi_01", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether such a keyboard is on the cable, without asking it anything.</summary>
    internal static Func<bool> Present = () => Channels().Any();

    /// <summary>Aula's own program, which drives the same channel. Two at once would confuse the keyboard.</summary>
    internal static Func<bool> VendorRunning = () =>
    {
        var found = System.Diagnostics.Process.GetProcessesByName("OemDrv");
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    };

    public static IEnumerable<FoundKeyboard> Find()
    {
        if (VendorRunning()) yield break;
        foreach (var info in Channels())
        {
            string busy = busyPath; // the one that is playing is not asked again
            if (busy == info.Path) continue;
            AulaModel? model;
            using (var port = Hid.Open(info, false)) model = port == null ? null : Ask(port);
            if (model != null) yield return new($"{KeyPrefix}{model.Codes[0]:X4}", model.Name, "USB", () => Open(info, model));
        }
    }

    static volatile string busyPath = "";

    static AulaLink? Open(HidInfo info, AulaModel model)
    {
        if (Hid.Open(info, false) is not { } port) return null;
        busyPath = info.Path;
        return new(port, model);
    }

    static AulaModel? Ask(IHidPort port)
    {
        var ask = new byte[ReportLength];
        new byte[] { 0x06, 0x82, 0x01, 0x00, 0x01, 0x00, 0x06, 0x00 }.CopyTo(ask, 0);
        var reply = new byte[ReportLength];
        reply[0] = 0x06;
        try
        {
            SetFeature(port, ask);
            Thread.Sleep(20);
            port.GetFeature(reply);
        }
        catch (Win32Exception) { return null; }
        return reply.AsSpan(8, 4).SequenceEqual(new byte[] { 3, 0, 0, 0 }) ? AulaModel.Of(reply[12] << 8 | reply[13]) : null;
    }

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        for (int i = 0; i < leds.Length; i++)
        {
            int at = 8 + model.Leds[i].Led * 3;
            (packet[at], packet[at + 1], packet[at + 2]) = (leds[i].R, leds[i].G, leds[i].B);
        }
        SetFeature(port, packet);
    }

    /// <summary>A busy keyboard can refuse a packet; the vendor software also tries 3 times, 200 ms apart.</summary>
    static void SetFeature(IHidPort port, byte[] data)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { port.SetFeature(data); return; }
            catch (Win32Exception) when (attempt < 3) { Thread.Sleep(200); }
        }
    }

    public void Dispose()
    {
        busyPath = "";
        port.Dispose();
    }
}

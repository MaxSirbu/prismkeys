using System.IO;

namespace PrismKeys;

/// <summary>
/// Keyboards with Vial firmware and per-key lights (many custom and Chinese ones). The colours go to its "direct" mode and are
/// never saved; at the end the keyboard goes back to the effect it had. Nothing is sent to a keyboard that does not say it has Vial.
/// </summary>
public sealed class VialLink : IKeyboardLink
{
    const int ReportLength = 33, Direct = 1, PerPacket = 9; // with the report number in front
    const string Magic = "vial:f64c2b3c";

    readonly IHidPort port;
    readonly byte[] before;
    readonly int most;
    readonly Rgb[] sent;
    bool first = true;

    public LinkLed[] Leds { get; }
    public KeyLayout Layout { get; }

    public static IEnumerable<FoundKeyboard> Find()
    {
        var seen = new Dictionary<string, int>();
        foreach (var info in Hid.List().Where(d => (d.UsagePage, d.Usage) == (0xFF60, 0x61) && d is { InputLength: ReportLength, OutputLength: ReportLength }
            && d.Serial.Contains(Magic, StringComparison.OrdinalIgnoreCase)))
        {
            var key = $"vial:{info.Vendor:X4}:{info.Product:X4}";
            int n = seen[key] = seen.GetValueOrDefault(key) + 1;
            if (n > 1) key += "#" + n;
            if (KeyboardSearch.InUse(key)) continue;
            bool lights = false;
            using (var port = Hid.Open(info, true))
                if (port != null)
                    try { lights = Count(port) > 0; }
                    catch (Exception e) when (KeyboardSearch.IsLost(e)) { }
            if (lights) yield return new(key, info.Name.Length > 0 ? info.Name : "Vial", "Vial", () => Open(info));
        }
    }

    static VialLink? Open(HidInfo info)
    {
        if (Hid.Open(info, true) is not { } port) return null;
        try { return new(info, port); }
        catch { port.Dispose(); throw; }
    }

    /// <summary>One question and its answer; the keyboard repeats the start of the question. The number of the report is left out.</summary>
    static byte[] Ask(IHidPort port, params byte[] question)
    {
        var report = new byte[ReportLength];
        question.CopyTo(report, 1);
        port.Write(report);
        for (int tries = 0; tries < 8; tries++)
        {
            var reply = port.Read(500) ?? throw new TimeoutException("The keyboard does not answer");
            if (question[0] == 0xFE || reply.AsSpan(1, Math.Min(2, question.Length)).SequenceEqual(question.AsSpan(0, Math.Min(2, question.Length)))) return reply[1..];
            if (reply[1] == 0xFF) throw new InvalidDataException("The keyboard does not know the question");
        }
        throw new InvalidDataException("The keyboard answers something else");
    }

    /// <summary>How many lights can be set one by one; 0 when the firmware has no such mode.</summary>
    static int Count(IHidPort port)
    {
        if ((Ask(port, 0xFE, 0x00)[12] & 1) == 0) return 0; // no lights for programs to control
        var modes = Ask(port, 0x08, 0x42, 0, 0);
        bool direct = false;
        for (int i = 2; i + 1 < 32; i += 2) direct |= (modes[i] | modes[i + 1] << 8) == Direct;
        if (!direct) return 0;
        var count = Ask(port, 0x08, 0x43);
        return Math.Min(count[2] | count[3] << 8, 256); // lights past that cannot be asked about
    }

    VialLink(HidInfo info, IHidPort port)
    {
        this.port = port;
        int count = Count(port);
        if (count == 0) throw new InvalidDataException("No lights");
        most = Math.Clamp((int)Ask(port, 0x08, 0x40)[4], 1, 255);
        before = Ask(port, 0x08, 0x41)[2..8];

        var leds = new LinkLed[count];
        for (int i = 0; i < count; i++)
        {
            var about = Ask(port, 0x08, 0x44, (byte)i, 0);
            int row = about[5], column = about[6];
            bool key = row != 0xFF && (about[4] & 2) == 0; // 2: shines under the keyboard
            leds[i] = new(key ? KeyAt(row, column) : null, about[2], about[3], key);
        }
        var name = info.Name.Length > 0 ? info.Name : "Vial";
        (Layout, Leds) = LinkLayout.Make(name, InKeyUnits(leds), exact: true);
        sent = new Rgb[count];
        // the same speed and colour as before, so that nothing else changes
        Ask(port, new byte[] { 0x07, 0x41, Direct, 0 }.Concat(before[2..]).ToArray());
    }

    /// <summary>What the key does on the main layer.</summary>
    string? KeyAt(int row, int column)
    {
        var answer = Ask(port, 0x04, 0, (byte)row, (byte)column);
        int code = answer[4] << 8 | answer[5];
        if (code is >= 0x2000 and < 0x5000) code &= 0xFF; // one thing when held, a normal key when tapped
        return code is > 0 and < 0x100 ? KeyInfo.FromUsb(code) : code is >= 0x5200 and < 0x5300 ? "Fn" : null; // 0x52..: changes the layer
    }

    /// <summary>The firmware spreads every keyboard over 224 by 64 steps; the usual distance between neighbours tells how many are one key.</summary>
    internal static LinkLed[] InKeyUnits(LinkLed[] leds)
    {
        var keys = leds.Where(l => l.IsKey).ToArray();
        if (keys.Length < 2) return leds;
        double Usual(IEnumerable<double> gaps, double otherwise) { var all = gaps.Where(g => g > 3).OrderBy(g => g).ToArray(); return all.Length == 0 ? otherwise : all[all.Length / 2]; }
        double Gap(LinkLed l) => keys.Where(k => k != l && Math.Abs(k.Y!.Value - l.Y!.Value) < 5 && k.X > l.X).Select(k => k.X!.Value - l.X!.Value).DefaultIfEmpty(0).Min();
        double Below(LinkLed l) => keys.Where(k => Math.Abs(k.X!.Value - l.X!.Value) < 9 && k.Y > l.Y + 3).Select(k => k.Y!.Value - l.Y!.Value).DefaultIfEmpty(0).Min();
        double x = Usual(keys.Select(Gap), 15), y = Usual(keys.Select(Below), 13);
        return leds.Select(l => l with { X = l.X / x, Y = l.Y / y }).ToArray();
    }

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        for (int from = 0; from < leds.Length; from += PerPacket)
        {
            int n = Math.Min(PerPacket, leds.Length - from);
            if (!first && leds.Slice(from, n).SequenceEqual(sent.AsSpan(from, n))) continue;
            var packet = new byte[5 + n * 3];
            (packet[0], packet[1], packet[2], packet[3], packet[4]) = (0x07, 0x42, (byte)from, (byte)(from >> 8), (byte)n);
            for (int i = 0; i < n; i++)
            {
                var (h, s, v) = Hsv(leds[from + i]);
                (packet[5 + i * 3], packet[6 + i * 3], packet[7 + i * 3]) = (h, s, (byte)(v * most / 255));
            }
            Ask(port, packet);
        }
        leds.CopyTo(sent);
        first = false;
    }

    /// <summary>Hue, saturation and value from 0 to 255, as the firmware wants them.</summary>
    internal static (byte H, byte S, byte V) Hsv(Rgb c)
    {
        int max = Math.Max(c.R, Math.Max(c.G, c.B)), range = max - Math.Min(c.R, Math.Min(c.G, c.B));
        if (range == 0) return (0, 0, (byte)max);
        double h = max == c.R ? (c.G - c.B) / (double)range : max == c.G ? 2 + (c.B - c.R) / (double)range : 4 + (c.R - c.G) / (double)range;
        return ((byte)((int)Math.Round((h + 6) % 6 * 256 / 6) & 255), (byte)Math.Round(255.0 * range / max), (byte)max);
    }

    public void Dispose()
    {
        try { Ask(port, new byte[] { 0x07, 0x41 }.Concat(before).ToArray()); }
        catch (Exception e) when (KeyboardSearch.IsLost(e)) { }
        port.Dispose();
    }
}

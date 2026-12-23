using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PrismKeys;

// One small class for each way of talking to a keyboard. Position 0 of every report is its number, 0 for most.
// Whatever a keyboard would keep after it is unplugged is left alone: profiles, effects, brightness, firmware.

/// <summary>Razer: rows of colours in feature reports, checked by a sum.</summary>
sealed class RazerUsb : UsbLink
{
    string kind = "";
    byte transaction, led;
    int rows, columns;

    protected override bool? Start()
    {
        kind = Model.Settings[0];
        (transaction, led) = (Convert.ToByte(Model.Settings[1], 16), Convert.ToByte(Model.Settings[2], 16));
        (rows, columns) = (int.Parse(Model.Settings[3]), int.Parse(Model.Settings[4]));
        if (Model.Ansi == Model.Iso) return null;
        for (int tries = 0; tries < 3; tries++)
        {
            Tell(0x00, 0x86, 0);
            Pause(5);
            var answer = FeatureReport();
            Port.GetFeature(answer);
            if (answer[1] != 2 || (answer[7], answer[8]) != (0x00, 0x86)) continue; // 2: done
            return answer[9] is not (0 or 1 or 5 or 8 or 10 or 11 or 12 or 20); // the countries whose boards have a long Enter
        }
        return null;
    }

    void Tell(byte group, byte command, int size, params byte[] data)
    {
        var report = FeatureReport(0, transaction, 0, 0, 0, (byte)size, group, command);
        data.CopyTo(report, 9);
        for (int i = 3; i < 89; i++) report[89] ^= report[i];
        Port.SetFeature(report);
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        var all = Bytes(ByNumber(leds, rows * columns));
        using var turn = Turn.Take();
        for (int row = 0; row < rows; row++)
        {
            var colors = all.AsSpan(row * columns * 3, columns * 3);
            byte last = (byte)(columns - 1);
            if (kind == "extended") Tell(0x0F, 0x03, columns * 3 + 5, new byte[] { 0, 0, (byte)row, 0, last }.Concat(colors.ToArray()).ToArray());
            else if (kind == "standard") Tell(0x03, 0x0B, columns * 3 + 4, new byte[] { 0xFF, (byte)row, 0, last }.Concat(colors.ToArray()).ToArray());
            else Tell(0x03, 0x0C, 0x32, new byte[] { 0, last }.Concat(colors.ToArray()).ToArray());
            Pause(1);
        }
        if (kind == "extended") Tell(0x0F, 0x02, 0x0C, 0, 0, 8);
        else Tell(0x03, 0x0A, 2, 5, 0);
        Pause(1);
    }

    protected override void End()
    {
        using var turn = Turn.Take();
        if (kind == "extended") Tell(0x0F, 0x02, 6, 0, led, 3); // the 0 in front: not to be saved
        else Tell(0x03, 0x0A, 1, 4);
    }

    /// <summary>The lock by which programs that talk to Razer devices take turns.</summary>
    sealed class Turn : IDisposable
    {
        static readonly Lazy<Mutex?> shared = new(() =>
        {
            try { return new Mutex(false, @"Global\RazerLinkReadWriteGuardMutex"); }
            catch (UnauthorizedAccessException) { return null; }
        });

        bool mine;

        public static Turn Take()
        {
            var turn = new Turn();
            try { turn.mine = shared.Value?.WaitOne(500) == true; }
            catch (AbandonedMutexException) { turn.mine = true; }
            return turn;
        }

        public void Dispose() { if (mine) shared.Value!.ReleaseMutex(); }
    }
}

/// <summary>Corsair keyboards from before 2020: one plane of colours after another.</summary>
sealed class CorsairUsb : UsbLink
{
    int channel;

    protected override bool? Start()
    {
        var kind = Model.Settings[0];
        var about = Ask(Report(0x0E, 0x01), 200);
        bool? tall = about != null && about.Length > 0x18 && about[1] == 0x0E ? about[0x18] == 1 : null;
        bool special = kind is "plat" or "mk2" or "k68";
        channel = kind is "plat" or "k95" ? 168 : 144;
        if (special) Write(0x07, 0x04, 0x02);
        Write(0x07, 0x05, 0x02, 0x00, 0x03); // lights by program
        if (!special) return tall;
        Write(0x07, 0x05, 0x08, 0x00, 0x01);
        byte[] skip = tall != true ? new byte[] { 0x31, 0x3F, 0x41, 0x42, 0x51, 0x53, 0x55, 0x6F, 0x7E, 0x7F, 0x80, 0x81 }
            : kind == "mk2" ? new byte[] { 0x3F, 0x41, 0x42, 0x50, 0x53, 0x55, 0x6F, 0x78, 0x79, 0x7A, 0x7B, 0x7C, 0x7D, 0x7E, 0x7F, 0x80, 0x81 }
            : new byte[] { 0x3F, 0x41, 0x42, 0x50, 0x53, 0x55, 0x6F, 0x78, 0x7E, 0x7F, 0x80, 0x81 };
        byte id = 0;
        for (int packet = 0; packet < 4; packet++)
        {
            var report = Report(0x07, 0x40, 0x1E);
            for (int i = 0; i < 30; i++)
            {
                while (skip.Contains(id)) id++;
                (report[5 + i * 2], report[6 + i * 2]) = (id++, 0xC0);
            }
            Port.Write(report);
        }
        return tall;
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        for (int color = 0; color < 3; color++)
        {
            var plane = new byte[channel];
            for (int i = 0; i < leds.Length; i++) if (Numbers[i] < channel) plane[Numbers[i]] = color == 0 ? leds[i].R : color == 1 ? leds[i].G : leds[i].B;
            for (int part = 0; part < 3; part++)
            {
                int size = Math.Min(60, channel - part * 60);
                var report = Report(0x7F, (byte)(part + 1), (byte)size);
                plane.AsSpan(part * 60, size).CopyTo(report.AsSpan(5));
                Port.Write(report);
            }
            Write(0x07, 0x28, (byte)(color + 1), 0x03, (byte)(color == 2 ? 2 : 1));
        }
    }

    protected override void End()
    {
        Write(0x07, 0x04, 0x01);
        Write(0x07, 0x05, 0x01);
    }
}

/// <summary>Newer Corsair keyboards: the colours are sent like a file.</summary>
sealed class CorsairNewUsb : UsbLink
{
    byte start = 0x08, target = 0x22;
    bool silent, planes;

    protected override bool? Start()
    {
        if (Model.Product == 0x1B6E) (start, target, silent) = (0x80, 1, true); // the K57 does not answer over the cable
        Tell(50, 0x01, 0x03, 0x00, 0x02); // lights by program
        Tell(50, 0x02, Convert.ToByte(Model.Settings[1], 16));
        if (!silent && Model.Settings[0] != "pinned")
        {
            if (Tell(50, 0x0D, 0, target) is { } opened && opened[3] > 0) // it knows only the older way
            {
                target = 1;
                Tell(50, 0x0D, 0, target);
            }
            Tell(50, 0x05, 1, 0);
        }
        planes = Model.Settings[0] == "planes" || target == 1;
        return !silent && Tell(50, 0x02, 0x41) is { } layout && layout[3] == 0 && layout[4] is 1 or 2 ? layout[4] == 2 : null;
    }

    byte[]? Tell(int wait, params byte[] data)
    {
        var report = Report(data.Prepend(start).ToArray());
        if (!silent) return Ask(report, wait);
        Port.Write(report);
        return null;
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        int count = Numbers.Max() + 1;
        var colors = ByNumber(leds, count);
        byte[] data;
        if (planes)
        {
            data = new byte[count * 3];
            for (int i = 0; i < count; i++) (data[i], data[count + i], data[count * 2 + i]) = (colors[i].R, colors[i].G, colors[i].B);
        }
        else data = new byte[] { 0x12, 0x00 }.Concat(Bytes(colors)).ToArray();

        Tell(50, 0x0D, 1, target);
        for (int sent = 0, space; sent < data.Length; sent += space)
        {
            var report = sent == 0 ? Report(start, 0x06, 1, (byte)data.Length, (byte)(data.Length >> 8)) : Report(start, 0x07, 1);
            int from = sent == 0 ? 8 : 4;
            space = Math.Min(report.Length - from, data.Length - sent);
            data.AsSpan(sent, space).CopyTo(report.AsSpan(from));
            Port.Write(report);
            if (silent || Port.Read(3) == null) Pause(2);
        }
        Tell(50, 0x05, 1, 0);
    }

    protected override void End() => Tell(50, 0x01, 0x03, 0x00, 0x01);
}

/// <summary>SteelSeries Apex with a light under every key.</summary>
sealed class ApexUsb : UsbLink
{
    int generation;

    protected override bool? Start()
    {
        generation = int.Parse(Model.Settings[0]);
        if (Model.Product is 0x1614 or 0x1634 or 0x1620 && Ask(Report(0x90), 200) is { } about && about[1] == 0x90) // these learned the newer commands with an update
        {
            var version = Regex.Match(Encoding.ASCII.GetString(about, 2, about.Length - 2), @"(\d+)\.(\d+)\.(\d+)");
            if (version.Success && new Version(version.Value) >= new Version(1, 19, 7)) generation = 3;
        }
        if (generation == 3) Port.SetFeature(FeatureReport(0x4B));
        return null;
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        var report = FeatureReport((byte)(generation == 1 ? 0x3A : 0x40), (byte)leds.Length);
        for (int i = 0; i < leds.Length; i++) (report[3 + i * 4], report[4 + i * 4], report[5 + i * 4], report[6 + i * 4]) = ((byte)Numbers[i], leds[i].R, leds[i].G, leds[i].B);
        Port.SetFeature(report);
    }

    protected override void End() => Write((byte)(generation == 3 ? 0x41 : 0x3B));
}

/// <summary>SteelSeries Apex M750.</summary>
sealed class ApexM750Usb : UsbLink
{
    protected override bool? Start()
    {
        Port.SetFeature(FeatureReport(0, 0, 0, 1, 0, 0x85));
        Port.SetFeature(FeatureReport(0, 0, 0, 3, 1, 0, 0xFF));
        Port.SetFeature(FeatureReport(0, 0, 0, 1, 0, 0x85));
        return null;
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        var report = FeatureReport(0, 0, 1, 0x8E, 1, 3, 6, 0x16);
        for (int i = 0; i < 132; i++) (report[9 + i * 3], report[10 + i * 3]) = (0xFF, 0x32); // what its own program puts where there is no key
        for (int i = 0; i < leds.Length; i++) (report[9 + Numbers[i] * 3], report[10 + Numbers[i] * 3], report[11 + Numbers[i] * 3]) = (leds[i].R, leds[i].G, leds[i].B);
        Port.SetFeature(report);
    }
}

/// <summary>SteelSeries Apex 3: a few zones from left to right.</summary>
sealed class ApexZonesUsb : UsbLink
{
    bool Ten => Model.Settings[0] == "ten";

    protected override bool? Start()
    {
        if (Info.OutputLength < (Ten ? 33 : 65)) throw new InvalidDataException("Another channel");
        return null;
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        var report = Ten ? Report(0x0B) : Report(0x21, 0xFF);
        Bytes(leds).CopyTo(report, 3);
        Port.Write(report);
    }
}

/// <summary>HyperX Alloy Origins, Origins 60 and 65, Elite 2.</summary>
sealed class HyperXUsb : UsbLink
{
    int packets;

    protected override bool? Start()
    {
        packets = int.Parse(Model.Settings[0]);
        return null;
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        Port.SetFeature(FeatureReport(0x04, 0xF2, 0, 0, 0, 0, 0, 0, byte.Parse(Model.Settings[1])));
        int count = Numbers.Max() + 1;
        var colors = ByNumber(leds, count);
        for (int packet = 0; packet < packets; packet++)
        {
            var report = FeatureReport();
            for (int i = 0; i < 16 && packet * 16 + i < count; i++)
            {
                var c = colors[packet * 16 + i];
                (report[1 + i * 4], report[2 + i * 4], report[3 + i * 4], report[4 + i * 4]) = (0x81, c.R, c.G, c.B);
            }
            Port.SetFeature(report);
        }
    }
}

/// <summary>HyperX Alloy Origins Core.</summary>
sealed class HyperXCoreUsb : UsbLink
{
    protected override bool? Start() => null;

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        var data = new byte[380];
        for (int i = 0; i < leds.Length; i++)
        {
            int n = Numbers[i], at = n / 12 * 48 + (n / 6 & 1) * 8 + n % 6;
            (data[at], data[at + 16], data[at + 32]) = (leds[i].G, leds[i].R, leds[i].B);
        }
        for (int sent = 0, packet = 0; sent < data.Length; sent += 60, packet++)
        {
            int size = Math.Min(60, data.Length - sent);
            var report = Report(0xA2, (byte)packet, 0, (byte)size);
            data.AsSpan(sent, size).CopyTo(report.AsSpan(5));
            Port.Write(report);
        }
    }
}

/// <summary>HyperX Origins 2.</summary>
sealed class HyperXOrigins2Usb : UsbLink
{
    protected override bool? Start() => null;

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        var data = Bytes(ByNumber(leds, 80));
        byte[] Numbered(params byte[] start) { var report = new byte[Info.OutputLength]; start.CopyTo(report, 0); return report; }
        Port.Write(Numbered(0x44, 0x01, 0x04, 0x00));
        for (int packet = 0; packet < 4; packet++)
        {
            var report = Numbered(0x44, 0x02, (byte)packet, 0x00);
            data.AsSpan(packet * 60, 60).CopyTo(report.AsSpan(4));
            Port.Write(report);
        }
    }
}

/// <summary>HyperX Alloy FPS RGB and Alloy Elite RGB: a plane for each colour; the Elite has one more, for its strip and media keys.</summary>
sealed class HyperXPlanesUsb : UsbLink
{
    static readonly byte[] Red = { 0x08, 0x48, 0x88, 0x09, 0x89, 0x0A, 0x8A, 0x0B, 0x8B, 0x0C, 0x8C, 0x0D, 0x8D, 0x0E, 0x8F, 0x8E, 0x0F, 0x4F, 0x92, 0x13, 0x93, 0x12 },
        Green = { 0x29, 0x28, 0x78, 0x19, 0x79, 0x1A, 0x7A, 0x1B, 0x7B, 0x1C, 0x7C, 0x1D, 0x7D, 0x1E, 0x6E, 0x7E, 0x1F, 0x6F, 0x82, 0x23, 0x83, 0x22 },
        Blue = { 0x39, 0x38, 0x68, 0x3A, 0x69, 0x2A, 0x6A, 0x2B, 0x6B, 0x2C, 0x6C, 0x2D, 0x6D, 0x2E, 0x5E, 0x5D, 0x2F, 0x5F, 0x72, 0x33, 0x73, 0x32 };

    protected override bool? Start() => null;

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        bool elite = Model.Driver == "hyperxelite";
        byte[] Plane(byte channel) { var report = new byte[Info.FeatureLength]; new byte[] { 0x07, 0x16, channel, 0xA0 }.CopyTo(report, 0); return report; }
        byte[] red = Plane(1), green = Plane(2), blue = Plane(3), more = Plane(4);
        for (int i = 0; i < leds.Length; i++)
        {
            int n = Numbers[i];
            if (n < 1000) (red[n], green[n], blue[n]) = (leds[i].R, leds[i].G, leds[i].B);
            else (more[Red[n - 1000]], more[Green[n - 1000]], more[Blue[n - 1000]]) = (leds[i].R, leds[i].G, leds[i].B);
        }
        foreach (var plane in elite ? new[] { red, green, blue, more } : new[] { red, green, blue })
        {
            Port.SetFeature(plane);
            Pause(elite ? 5 : 10);
        }
    }
}

/// <summary>Asus ROG and TUF.</summary>
sealed class AsusUsb : UsbLink
{
    protected override bool? Start()
    {
        if (Model.Settings[0] == "claymore")
        {
            Write(0x41, 0x03);
            Variant = Ask(Report(0x40, 0x60), 200) is { } pad ? (pad[6] * 2 + pad[5]) switch { 2 => 1, 3 => 2, _ => 0 } : 1;
            return null;
        }
        if (Model.Ansi == Model.Iso) return null;
        return Ask(Report(0x12, 0x12), 200) is { } layout ? layout[5] == 2 : null;
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        bool zones = Model.Settings[0] == "zones";
        for (int from = 0; from < leds.Length; from += 15)
        {
            int count = Math.Min(15, leds.Length - from);
            var report = Report(0xC0, 0x81, (byte)count, 0);
            for (int i = 0; i < count; i++)
            {
                var c = leds[from + i];
                (report[5 + i * 4], report[6 + i * 4], report[7 + i * 4], report[8 + i * 4]) = ((byte)(zones ? 0 : Numbers[from + i]), c.R, c.G, c.B);
            }
            Port.Write(report);
            Port.Read(20);
        }
    }

    protected override void End()
    {
        if (Model.Settings[0] == "claymore") Write(0x41, 0x00);
    }
}

/// <summary>Wooting: a grid of 21 by 6 places on every model.</summary>
sealed class WootingUsb : UsbLink
{
    const byte Init = 33, ResetAll = 32, Colors = 11;

    /// <summary>The lights of the first Wooting One and Two, by place in the grid; 255 for none.</summary>
    static readonly byte[] Old =
    {
        0, 255, 11, 12, 23, 24, 36, 47, 85, 84, 49, 48, 59, 61, 73, 81, 80, 113, 114, 115, 116,
        2, 1, 14, 13, 26, 25, 35, 38, 37, 87, 86, 95, 51, 63, 75, 72, 74, 96, 97, 98, 99,
        3, 4, 15, 16, 27, 28, 39, 42, 40, 88, 89, 52, 53, 71, 76, 83, 77, 102, 103, 104, 100,
        5, 6, 17, 18, 29, 30, 41, 46, 44, 90, 93, 54, 57, 65, 255, 255, 255, 105, 106, 107, 255,
        9, 8, 19, 20, 31, 34, 32, 45, 43, 91, 92, 55, 255, 66, 255, 78, 255, 108, 109, 110, 101,
        10, 22, 21, 255, 255, 255, 33, 255, 255, 255, 94, 58, 67, 68, 70, 79, 82, 255, 111, 112, 255,
    };

    static readonly byte[] Registers = { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x30, 0x31, 0x32, 0x33, 0x34, 0x35, 0x38, 0x39, 0x3A, 0x3B, 0x3C, 0x3D };

    bool IsOld => Model.Settings[0] == "old";
    bool IsNew => Info.UsagePage == 0xFF55;

    protected override bool? Start()
    {
        if (Info.OutputLength < (IsOld ? 129 : 257)) throw new InvalidDataException("Another channel");
        Command(Init);
        Pause(50);
        return null;
    }

    void Command(byte command)
    {
        if (Info.FeatureLength < 8) return;
        try { Port.SetFeature(FeatureReport(0xD0, 0xDA, command)); }
        catch (System.ComponentModel.Win32Exception) when (IsNew) { } // the newest firmware lights up without it
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        if (IsOld) { ShowOld(leds); return; }
        var report = new byte[Info.OutputLength];
        (IsNew ? new byte[] { 4, 0xD1, 0xDA, Colors } : new byte[] { 0, 0xD0, 0xDA, Colors }).CopyTo(report, 0);
        for (int i = 0; i < leds.Length; i++)
        {
            int color = (leds[i].R & 0xF8) << 8 | (leds[i].G & 0xFC) << 3 | leds[i].B >> 3;
            (report[4 + Numbers[i] * 2], report[5 + Numbers[i] * 2]) = ((byte)color, (byte)(color >> 8));
        }
        Port.Write(report);
    }

    void ShowOld(ReadOnlySpan<Rgb> leds)
    {
        var parts = new byte[5][];
        for (int p = 0; p < 5; p++) parts[p] = Report(0xD0, 0xDA, Colors, (byte)(p / 2), (byte)(p % 2 * 96));
        for (int i = 0; i < leds.Length; i++)
        {
            int light = Old[Numbers[i]];
            if (light == 255) continue;
            var part = parts[light / 24];
            int at = 6 + Registers[light % 24];
            (part[at], part[at + 0x10], part[at + 0x20]) = (leds[i].R, leds[i].G, leds[i].B);
        }
        foreach (var part in Model.Product == 0xFF01 ? parts[..4] : parts) // the One has no number pad
        {
            ushort crc = Crc(part.AsSpan(0, 127), 0);
            (part[127], part[128]) = ((byte)crc, (byte)(crc >> 8));
            Port.Write(part);
        }
    }

    protected override void End() => Command(ResetAll);
}

/// <summary>Ducky One 2 and Shine 7.</summary>
sealed class DuckyUsb : UsbLink
{
    protected override bool? Start()
    {
        Tell(Report(0x41, 0x01));
        return null;
    }

    void Tell(byte[] report)
    {
        Port.Write(report);
        Pause(2);
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        var data = new byte[40 + 7 * 60];
        Bytes(ByNumber(leds, data.Length / 3)).CopyTo(data, 0);
        Tell(Report(0x56, 0x81, 0, 0, 1, 0, 0, 0, 8, 0, 0, 0, 0xAA, 0xAA, 0xAA, 0xAA));
        for (int packet = 0, sent = 0; packet < 8; packet++)
        {
            var report = packet == 0 ? Report(0x56, 0x83, 0, 0, 1, 0, 0, 0, 0x80, 1, 0, 0xC1, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF) : Report(0x56, 0x83, (byte)packet);
            int size = packet == 0 ? 40 : 60;
            data.AsSpan(sent, size).CopyTo(report.AsSpan(65 - size));
            sent += size;
            Tell(report);
        }
        Tell(Report(0x51, 0x28, 0, 0, 0xFF));
    }

    protected override void End() => Tell(Report(0x41, 0x00));
}

/// <summary>Ducky One: only the lights that changed are sent.</summary>
sealed class DuckyOneUsb : UsbLink
{
    Rgb[]? shown;

    protected override bool? Start()
    {
        Tell(20, 0x41, 0x01);
        Tell(10, 0x51, 0x28, 0, 0, 0xFE); // stops its own animation
        Tell(20, 0x41, 0x02);
        Tell(10, 0xC0, 0xF0, 0, 0, 1);
        return null;
    }

    void Tell(int pause, params byte[] data)
    {
        Ask(Report(data), 100);
        Pause(pause);
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        if (shown == null) Tell(5, 0xC0, 0, 0, 0, 0, 0, 0);
        shown ??= new Rgb[leds.Length];
        var changed = new List<int>();
        for (int i = 0; i < leds.Length; i++) if (leds[i] != shown[i]) changed.Add(i);
        foreach (var few in changed.Chunk(15))
        {
            var data = new List<byte> { 0xC0, 0x01, (byte)few.Length, 0 };
            foreach (int i in few) data.AddRange(new[] { (byte)Numbers[i], leds[i].R, leds[i].G, leds[i].B });
            Tell(5, data.ToArray());
        }
        shown = leds.ToArray();
    }

    protected override void End() => Tell(5, 0x41, 0x00);
}

/// <summary>Skyloong GK104 Pro.</summary>
sealed class SkyloongUsb : UsbLink
{
    protected override bool? Start()
    {
        Tell(Report(0x0B, 0x05)); // lights by program
        Tell(Report(0x0C, 0x00));
        return null;
    }

    void Tell(byte[] report)
    {
        ushort crc = Crc(report.AsSpan(0, 65), 0xFFFF);
        (report[7], report[8]) = ((byte)crc, (byte)(crc >> 8));
        Port.Write(report);
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        var data = new byte[528];
        for (int i = 0; i < leds.Length; i++) (data[Numbers[i] * 4], data[Numbers[i] * 4 + 1], data[Numbers[i] * 4 + 2], data[Numbers[i] * 4 + 3]) = (leds[i].R, leds[i].G, leds[i].B, 0xFF);
        for (int sent = 0; sent < data.Length; sent += 56)
        {
            int size = Math.Min(56, data.Length - sent);
            var report = Report(0x1A, 0x01, (byte)sent, (byte)(sent >> 8), 0, (byte)size);
            data.AsSpan(sent, size).CopyTo(report.AsSpan(9));
            Tell(report);
        }
        Tell(Report(0x1A, 0x02)); // shows them
    }

    protected override void End() => Tell(Report(0x0B, 0x04));
}

/// <summary>Valkyrie VK99.</summary>
sealed class ValkyrieUsb : UsbLink
{
    protected override bool? Start() => null;

    void Tell(byte[] report, bool answers = false)
    {
        Port.SetFeature(report);
        Pause(1);
        if (!answers) return;
        Port.GetFeature(FeatureReport());
        Pause(1);
    }

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        Tell(FeatureReport(0x04, 0x20, 0, 0, 0, 0, 0, 0, 0x08), answers: true);
        for (int packet = 0; packet < 7; packet++)
        {
            var report = FeatureReport();
            for (int i = 0; i < 16 && packet * 16 + i < leds.Length; i++)
            {
                int n = packet * 16 + i;
                (report[1 + i * 4], report[2 + i * 4], report[3 + i * 4], report[4 + i * 4]) = ((byte)Numbers[n], leds[n].R, leds[n].G, leds[n].B);
            }
            Tell(report);
        }
        Tell(FeatureReport());
        Tell(FeatureReport(0x04, 0x02), answers: true);
        Pause(33);
    }
}

/// <summary>Anne Pro 2. It needs a rest after every packet, so it shows about five pictures a second.</summary>
sealed class AnneProUsb : UsbLink
{
    const int Slots = 70, PerPacket = 51;

    protected override bool? Start() => null;

    protected override void Show(ReadOnlySpan<Rgb> leds)
    {
        var data = Bytes(ByNumber(leds, Slots));
        int packets = data.Length / PerPacket + 1;
        for (int packet = 0; packet < packets; packet++)
        {
            int size = Math.Min(PerPacket, data.Length - packet * PerPacket);
            var report = new byte[Info.OutputLength];
            new byte[] { 0, 123, 16, 65, (byte)(packets << 4 | packet), (byte)(size + 4), 0, 0, 125, 32, 3, 255, 2 }.CopyTo(report, 0);
            data.AsSpan(packet * PerPacket, size).CopyTo(report.AsSpan(13));
            Port.Write(report);
            Pause(50);
        }
    }
}

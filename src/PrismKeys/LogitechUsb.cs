using System.IO;

namespace PrismKeys;

/// <summary>
/// Logitech G keyboards over the cable, without G HUB. The keyboard lists its own abilities and lights when asked, so only the
/// numbers of the models are kept here. Colours are not saved: when PrismKeys stops, the keyboard shows its own lights again.
/// </summary>
sealed class LogitechUsb : IKeyboardLink
{
    const byte Me = 0x07; // comes back in every answer, to tell them from those meant for others
    const int Long = 20, VeryLong = 64;

    /// <summary>Only the numbers they have on the cable.</summary>
    static readonly Dictionary<int, string> Models = new()
    {
        [0xC32B] = "G910", [0xC335] = "G910", [0xC330] = "G410", [0xC331] = "G810", [0xC337] = "G810", [0xC339] = "G PRO", [0xC33C] = "G513", [0xC342] = "G512", [0xC232] = "G813", [0xC33F] = "G815",
        [0xC33E] = "G915", [0xC343] = "G915 TKL", [0xC359] = "G915 X", [0xC355] = "G515 TKL", [0xC358] = "G515 TKL", [0xC363] = "G515 Rapid TKL", [0xC35B] = "PRO X Rapid", [0xC336] = "G213",
    };

    static readonly string[] Programs = { "lghub_agent", "lghub", "LCore" };

    enum Way { Zones, Typed, Numbered }

    readonly IHidPort port;
    readonly IHidPort? wide; // for the older models, whose colours go in longer reports
    readonly Way way;
    readonly byte lights, effects, mode;
    readonly byte modeSet; // the function that gives the lights to programs, 0 when it was not needed
    readonly (int Type, byte Number)[] numbers;
    readonly Rgb[] sent;
    long sentAt;
    int waiting, missed;

    public LinkLed[] Leds { get; }
    public KeyLayout Layout { get; }

    public static IEnumerable<FoundKeyboard> Find()
    {
        var seen = new Dictionary<string, int>();
        foreach (var info in Hid.List().Where(d => d.Vendor == 0x046D && Models.ContainsKey(d.Product) && d is { OutputLength: Long, InputLength: Long } && (d.UsagePage, d.Usage) is (0xFF43, 0x0602) or (0xFF00, 2)))
        {
            var key = $"usb:{info.Vendor:X4}:{info.Product:X4}";
            int n = seen[key] = seen.GetValueOrDefault(key) + 1;
            if (n > 1) key += "#" + n;
            if (KeyboardSearch.InUse(key)) continue;
            var name = "Logitech " + Models[info.Product];
            if (UsbLink.IsBusy(key, "Logitech G HUB", Programs)) continue;
            yield return new(key, name, "USB", () => Open(info, name));
        }
    }

    static LogitechUsb? Open(HidInfo info, string name)
    {
        if (Hid.Open(info, true) is not { } port) return null;
        var other = Hid.List().FirstOrDefault(d => d.OutputLength == VeryLong && (d.Vendor, d.Product, d.UsagePage) == (info.Vendor, info.Product, info.UsagePage) && UsbLink.Device(d.Path) == UsbLink.Device(info.Path));
        var wide = other == null ? null : Hid.Open(other, true);
        try { return new(info, name, port, wide); }
        catch { port.Dispose(); wide?.Dispose(); throw; }
    }

    LogitechUsb(HidInfo info, string name, IHidPort port, IHidPort? wide)
    {
        (this.port, this.wide) = (port, wide);
        var keys = new List<(int Type, byte Number, string? Key)>();
        if (info.Product == 0xC336)
        {
            (way, lights) = (Way.Zones, Feature(0x8070));
            for (byte zone = 1; zone <= 5; zone++) keys.Add((0, zone, null));
        }
        else if ((lights = Feature(0x8081)) != 0)
        {
            way = Way.Numbered;
            for (byte page = 0; page < 3; page++)
            {
                if (Call(lights, 0x00, 0, page, 0) is not { } about) continue;
                for (int bit = page == 0 ? 1 : 0; bit < 112; bit++)
                {
                    int number = page * 112 + bit;
                    if ((about[4 + 2 + bit / 8] & 1 << bit % 8) != 0 && number < 255) keys.Add((0, (byte)number, KeyInfo.FromUsb(number is >= 104 and <= 111 ? number + 0x78 : number is < 100 ? number + 3 : 0)));
                }
            }
            effects = Feature(0x8071);
        }
        else if ((lights = Feature(0x8080)) != 0 && wide != null)
        {
            way = Way.Typed;
            var types = Call(lights, 0x00) ?? throw new InvalidDataException("No answer about the lights");
            int flags = types[4] << 8 | types[5];
            if (info.Product == 0xC32B) flags &= ~2; // it says it has media lights, and does not
            foreach (int type in new[] { 1, 2, 4, 0x10, 0x40 }.Where(t => (flags & t) != 0))
                foreach (byte number in Listed(type))
                    if (type != 0x40 || info.Product != 0xC330 || number is 1 or 2) keys.Add((type, number, type == 1 ? KeyInfo.FromUsb(number) : null));
        }
        if (keys.Count == 0) throw new InvalidDataException("No lights that can be set one by one");

        numbers = keys.Select(k => (k.Type, k.Number)).ToArray();
        sent = new Rgb[keys.Count];
        (Layout, Leds) = LinkLayout.Make(name, keys.Select(k => new LinkLed(k.Key, IsKey: k.Key != null)).ToArray(), exact: false, LinkLayout.ShapeOf(name));

        if (way != Way.Numbered || effects == 0) return;
        byte still = Feature(0x4522); // G HUB asks this first too; it is about which keys are off in games
        if (still != 0) { Call(still, 0x30); Call(still, 0x10); }
        if (Call(effects, 0x50, 1, 3, 5) == null)
        {
            if ((mode = Feature(0x8101)) != 0) modeSet = 0x60; else if ((mode = Feature(0x8100)) != 0) modeSet = 0x10;
            if (modeSet != 0) Call(mode, modeSet, (byte)(modeSet == 0x60 ? 5 : 2));
            Call(effects, 0x50, 1, 3, 5);
        }
        int clusters = Call(effects, 0x00, 0xFF, 0xFF, 0)?[4 + 2] ?? 0;
        for (byte c = 0; c < Math.Min(clusters, 8); c++) Call(effects, 0x10, c, 0); // its own animation off, until it is unplugged or given back
    }

    // ---- questions and answers

    static byte[] Report(int length, byte feature, byte function, ReadOnlySpan<byte> data)
    {
        var report = new byte[length];
        (report[0], report[1], report[2], report[3]) = ((byte)(length == Long ? 0x11 : 0x12), 0xFF, feature, (byte)(function | Me));
        data.CopyTo(report.AsSpan(4));
        return report;
    }

    /// <summary>The answer, with its data from position 4, or null when the keyboard refuses or says nothing.</summary>
    byte[]? Call(byte feature, byte function, params byte[] data)
    {
        for (int tries = 0; tries < 4; tries++)
        {
            port.Write(Report(Long, feature, function, data));
            var end = Environment.TickCount64 + 400;
            bool busy = false;
            while (!busy && Environment.TickCount64 < end && Next(400) is { } answer)
            {
                if (answer[2] == feature && answer[3] == (function | Me)) return answer;
                if (answer[2] != 0xFF || answer[3] != feature || answer[4] != (function | Me)) continue; // about something else, such as a key
                if (answer[5] != 8) return null;
                busy = true;
            }
            if (busy) UsbLink.Pause(10);
        }
        return null;
    }

    byte Feature(int id) => Call(0, 0, (byte)(id >> 8), (byte)id)?[4] ?? 0;

    /// <summary>The next answer. The older models answer in reports of either length, which Windows keeps on separate channels.</summary>
    byte[]? Next(int milliseconds)
    {
        if (way != Way.Typed) return port.Read(milliseconds);
        for (var end = Environment.TickCount64 + milliseconds; Environment.TickCount64 <= end;)
            if ((port.Read(0) ?? wide!.Read(1)) is { } answer) return answer;
        return null;
    }

    List<byte> Listed(int type)
    {
        var all = new List<byte>();
        for (int start = 0; start < 256;)
        {
            port.Write(Report(Long, lights, 0x20, new byte[] { (byte)(type >> 8), (byte)type, (byte)(start >> 8), (byte)start, 0 }));
            byte[]? answer;
            do answer = Next(400); while (answer != null && (answer[2], answer[3]) != (lights, (byte)(0x20 | Me)));
            if (answer == null) break;
            int room = Math.Min(14, (answer.Length - 8) / 4);
            var found = Enumerable.Range(0, room).Select(i => answer[8 + i * 4]).Where(n => n != 0 && !all.Contains(n)).ToArray();
            all.AddRange(found);
            if (found.Length == 0) break;
            start += room;
        }
        return all;
    }

    // ---- colours

    public void Send(ReadOnlySpan<Rgb> leds)
    {
        bool all = Environment.TickCount64 - sentAt > 5000; // now and then everything, in case something got lost
        var changed = new List<int>();
        for (int i = 0; i < leds.Length; i++) if (all || leds[i] != sent[i]) changed.Add(i);
        if (changed.Count == 0) return;
        if (all) UsbLink.StopIfBusy("Logitech G HUB", Programs);
        var colors = leds.ToArray();
        if (way == Way.Zones)
            foreach (int i in changed) Call(lights, 0x30, numbers[i].Number, 1, colors[i].R, colors[i].G, colors[i].B, 2);
        else if (way == Way.Typed) ShowTyped(changed, colors);
        else ShowNumbered(changed, colors);
        colors.CopyTo(sent, 0);
        sentAt = all ? Environment.TickCount64 : sentAt;
    }

    void ShowTyped(List<int> changed, Rgb[] colors)
    {
        foreach (var type in changed.GroupBy(i => numbers[i].Type))
            foreach (var few in type.Chunk(14))
            {
                var data = new List<byte> { (byte)(type.Key >> 8), (byte)type.Key, 0, (byte)few.Length };
                foreach (int i in few) data.AddRange(new[] { numbers[i].Number, colors[i].R, colors[i].G, colors[i].B });
                wide!.Write(Report(VeryLong, lights, 0x30, data.ToArray()));
                waiting++;
                while (waiting >= 2) Settle(0x30);
            }
        Finish(0x50);
    }

    void ShowNumbered(List<int> changed, Rgb[] colors)
    {
        var rest = new List<int>();
        foreach (var same in changed.GroupBy(i => colors[i]))
        {
            var group = same.ToArray();
            if (group.Length < 5) { rest.AddRange(group); continue; }
            foreach (var few in group.Chunk(13)) // one colour for many
            {
                var data = new byte[16];
                Array.Fill(data, (byte)0xFF);
                (data[0], data[1], data[2]) = (same.Key.R, same.Key.G, same.Key.B);
                for (int i = 0; i < few.Length; i++) data[3 + i] = numbers[few[i]].Number;
                Put(0x60, data);
            }
        }
        foreach (var few in rest.Chunk(4)) Put(0x10, few.SelectMany(i => new[] { numbers[i].Number, colors[i].R, colors[i].G, colors[i].B }).ToArray());
        Finish(0x70);

        void Put(byte function, byte[] data)
        {
            port.Write(Report(Long, lights, function, data));
            waiting++;
            while (waiting >= 8) Settle(0x10, 0x60);
        }
    }

    /// <summary>Waits for the keyboard to take one of the reports on their way to it.</summary>
    void Settle(params byte[] functions)
    {
        while (Next(60) is { } answer)
        {
            bool refused = answer[2] == 0xFF && answer[3] == lights;
            byte function = answer[refused ? 4 : 3];
            if (!refused && answer[2] != lights || (function & 0x0F) != Me || !functions.Contains((byte)(function & 0xF0))) continue;
            waiting--;
            missed = 0;
            return;
        }
        waiting = 0;
        if (++missed > 20) throw new IOException("The keyboard does not answer");
    }

    void Finish(byte function)
    {
        while (waiting > 0) Settle(0x10, 0x30, 0x60);
        if (Call(lights, function) != null) missed = 0;
        else if (++missed > 20) throw new IOException("The keyboard does not answer");
    }

    public void Dispose()
    {
        try
        {
            if (way == Way.Numbered && effects != 0)
            {
                Call(effects, 0x50, 1, 0, 0);
                if (modeSet != 0) Call(mode, modeSet, (byte)(modeSet == 0x60 ? 3 : 1));
            }
        }
        catch (Exception e) when (KeyboardSearch.IsLost(e)) { }
        port.Dispose();
        wide?.Dispose();
    }
}

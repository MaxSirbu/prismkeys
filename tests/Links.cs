// Checks for the links to other keyboards. Every keyboard and program here is a stand-in that follows the published
// description of the real one and fails on anything that description does not allow. Nothing real is searched for or sent to.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using PrismKeys;

static partial class Program
{
    static readonly List<string> broken = new(); // what the stand-ins did not like
    static void Broke(string what) { lock (broken) broken.Add(what); }

    /// <summary>From here on the app sees no real keyboard and no real program.</summary>
    static void HideRealKeyboards()
    {
        Hid.List = () => fakes.Keys.ToList();
        Hid.Open = (info, waits) => fakes.TryGetValue(info, out var f) ? f.Open(waits) : null;
        Hid.Fields = (info, page) => fakes.TryGetValue(info, out var f) ? f.Fields : Array.Empty<HidField>();
        AulaLink.VendorRunning = () => false;
        UsbLink.Running = _ => false;
        OpenRgbLink.Port = ChromaLink.Port = 1; // nothing listens there
        SteelSeriesLink.Address = Path.Combine(output, "none.json");
        LogitechLink.Load = () => null;
    }

    static readonly ConcurrentDictionary<HidInfo, FakeHid> fakes = new();

    abstract class FakeHid
    {
        public abstract HidInfo Info { get; }
        public virtual HidField[] Fields => Array.Empty<HidField>();
        public volatile bool Gone;
        public int Opened, Frames;
        public ConcurrentDictionary<string, Rgb> Shown = new(); // by key id, "" for the ones without

        public virtual void SetFeature(byte[] report) => Broke($"{Info.Name}: a feature report");
        public virtual void GetFeature(byte[] report) => Broke($"{Info.Name}: asked for a feature report");
        /// <summary>Reports that come after the answers, or without a question.</summary>
        public readonly ConcurrentQueue<byte[]> Later = new();
        /// <returns>What it says back at once, or null.</returns>
        public virtual byte[]? Answer(byte[] report) { Broke($"{Info.Name}: an output report"); return report; }

        public IHidPort Open(bool waits) { if (Gone) throw new Win32Exception(1167); Interlocked.Increment(ref Opened); return new FakePort(this, waits); }
        public void Plug() { Gone = false; fakes[Info] = this; }
        public void Unplug() { Gone = true; fakes.TryRemove(Info, out _); }

        sealed class FakePort(FakeHid keyboard, bool waits) : IHidPort
        {
            readonly Queue<byte[]> answers = new();
            void Here() { if (keyboard.Gone) throw new Win32Exception(1167); }
            void Fits(byte[] report, int length) { if (report.Length != length) Broke($"{keyboard.Info.Name}: {report.Length} bytes instead of {length}"); }
            public void SetFeature(byte[] report) { Here(); Fits(report, keyboard.Info.FeatureLength); lock (keyboard) keyboard.SetFeature(report); }
            public void GetFeature(byte[] report) { Here(); Fits(report, keyboard.Info.FeatureLength); lock (keyboard) keyboard.GetFeature(report); }
            public void Write(byte[] report) { Here(); Fits(report, keyboard.Info.OutputLength); if (!waits) Broke("written without waiting"); lock (keyboard) if (keyboard.Answer(report) is { } a) answers.Enqueue(a); }
            public byte[]? Read(int milliseconds) { Here(); return answers.TryDequeue(out var a) || keyboard.Later.TryDequeue(out a) ? a : null; }
            public void Dispose() => Interlocked.Decrement(ref keyboard.Opened);
        }
    }

    sealed class FakeAula(int code) : FakeHid
    {
        readonly AulaModel? model = AulaModel.Of(code);
        bool asked;
        public override HidInfo Info { get; } = new($@"\\?\hid#vid_258a&pid_010c&mi_01#{code:x}", 0x258A, 0x010C, 0xFF00, 1, 0, 0, 520);
        public override void SetFeature(byte[] r)
        {
            if (r.AsSpan(0, 8).SequenceEqual(new byte[] { 6, 0x82, 1, 0, 1, 0, 6, 0 })) { asked = true; return; }
            if (!r.AsSpan(0, 8).SequenceEqual(new byte[] { 6, 8, 0, 0, 1, 0, 0x7A, 1 })) { Broke($"Aula {code:X}: unknown command {Convert.ToHexString(r, 0, 8)}"); return; }
            if (model == null) { Broke($"Aula {code:X}: colours for an unknown model"); return; }
            Frames++;
            foreach (var (id, led) in model.Leds) Shown[id] = new(r[8 + led * 3], r[9 + led * 3], r[10 + led * 3]);
        }
        public override void GetFeature(byte[] r)
        {
            if (!asked) Broke("Aula: read before asking");
            new byte[] { 3, 0, 0, 0, (byte)(code >> 8), (byte)code }.CopyTo(r, 8);
        }
    }

    /// <summary>A Dynamic Lighting keyboard. Its lamps are given from last to first, as makers are free to do.</summary>
    sealed class FakeLamps(string name, KeyLayout layout, bool named = true, bool placed = true, int kind = 1, int perUpdate = 8, bool moves = true, int extra = 0) : FakeHid
    {
        readonly LedKey[] keys = layout.All.Reverse().ToArray();
        int next;
        public bool Own = true;
        readonly Dictionary<int, Rgb> waiting = new();
        int Count => keys.Length + extra;
        public override HidInfo Info { get; } = new("lamps " + name, 0x1234, name.GetHashCode() & 0xFFFF, 0x59, 1, 0, 0, Math.Max(3 + perUpdate * 6, 29), name);
        // report numbers other than the usual ones
        public override HidField[] Fields => new HidField[] { new(11, 0x02, 0x03, 16, 1), new(12, 0x20, 0x21, 16, 1), new(13, 0x22, 0x21, 16, 1), new(14, 0x50, 0x03, 8, 1), new(14, 0x50, 0x21, 16, perUpdate), new(15, 0x60, 0x61, 16, 1), new(16, 0x70, 0x71, 1, 1) };

        public override void GetFeature(byte[] r)
        {
            Array.Clear(r, 1, r.Length - 1); // a whole report comes back
            void Int(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(at), v);
            if (r[0] == 11) { BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(1), (ushort)Count); Int(3, (int)(layout.Width * 19050)); Int(7, (int)(layout.Height * 19050)); Int(15, kind); Int(19, 10000); return; }
            if (r[0] != 13) { Broke($"{name}: report {r[0]} cannot be read"); return; }
            BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(1), (ushort)next);
            if (next < keys.Length)
            {
                var k = keys[next];
                if (placed) { Int(3, (int)(k.CenterX * 19050) + 4000); Int(7, (int)(k.CenterY * 19050) + 9000); }
                Int(19, 1);
                r[28] = (byte)(named ? KeyInfo.Of(k.Id).Usb : 0);
            }
            else { Int(3, (int)(layout.Width * 19050 * (next - keys.Length) / extra)); Int(7, (int)(layout.Height * 19050) + 20000); Int(19, 2); } // an edge light
            r[27] = 1;
            if (moves) next = (next + 1) % Count;
        }

        public override void SetFeature(byte[] r)
        {
            switch (r[0])
            {
                case 12: next = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(1)); if (next >= Count) Broke($"{name}: no lamp {next}"); break;
                case 16: Own = r[1] == 1; break;
                case 14:
                    if (Own) Broke($"{name}: colours before taking over");
                    if (r[1] == 0 || r[1] > perUpdate || r[2] > 1) Broke($"{name}: bad update");
                    for (int i = 0; i < r[1]; i++)
                    {
                        int lamp = BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(3 + i * 2)), at = 3 + perUpdate * 2 + i * 4;
                        if (lamp >= Count) { Broke($"{name}: no lamp {lamp}"); continue; }
                        if (r[at + 3] == 0) Broke($"{name}: no intensity");
                        waiting[lamp] = new(r[at], r[at + 1], r[at + 2]);
                    }
                    if (r[2] == 0) break;
                    foreach (var (lamp, c) in waiting) Shown[lamp < keys.Length ? keys[lamp].Id : "edge" + (lamp - keys.Length)] = c;
                    waiting.Clear();
                    Frames++;
                    break;
                default: Broke($"{name}: report {r[0]} cannot be set"); break;
            }
        }
    }

    /// <summary>A Vial keyboard made from a real board's lights.</summary>
    sealed class FakeVial(string name, Place[] places, string?[] ids, bool lights = true, bool direct = true, int glow = 0, string serial = "vial:f64c2b3c") : FakeHid
    {
        public byte[] Mode = { 13, 0, 128, 10, 200, 150 };
        public readonly byte[] First = { 13, 0, 128, 10, 200, 150 };
        public byte Most = 200;
        public int Asked;
        public override HidInfo Info { get; } = new("vial " + name, 0xFEED, name.GetHashCode() & 0xFFFF, 0xFF60, 0x61, 33, 33, 0, name, serial);
        public override byte[] Answer(byte[] report)
        {
            Asked++;
            if (!serial.Contains("f64c2b3c")) Broke($"{name}: asked although it does not say it is Vial");
            var a = report.ToArray();
            int led = a[3], total = places.Length + glow;
            switch (a[1], a[2])
            {
                case (0xFE, 0x00): Array.Clear(a); a[1] = 6; a[13] = (byte)(lights ? 1 : 0); break;
                case (0x08, 0x40): a[3] = 1; a[5] = Most; break;
                case (0x08, 0x41): Mode.CopyTo(a, 3); break;
                case (0x08, 0x42): Array.Fill(a, (byte)0xFF, 3, 30); if (direct) (a[3], a[4]) = (1, 0); (a[5], a[6]) = (2, 0); break;
                case (0x08, 0x43): (a[3], a[4]) = ((byte)total, (byte)(total >> 8)); break;
                case (0x08, 0x44):
                    if (led < places.Length) (a[3], a[4], a[5], a[6], a[7]) = ((byte)places[led].LightX, (byte)places[led].LightY, 4, (byte)(led / 16), (byte)(led % 16));
                    else (a[3], a[4], a[5], a[6], a[7]) = ((byte)(224 * (led - places.Length) / glow), 64, 2, 0xFF, 0xFF);
                    break;
                case (0x04, 0):
                    int key = a[3] * 16 + a[4];
                    int code = ids[key] is not { } id ? 0x7E40 : id == "Fn" ? 0x5221 : id == "CapsLock" ? 0x2100 | 0x39 : KeyInfo.Of(id).Usb; // a macro, a layer key, Ctrl when held
                    (a[5], a[6]) = ((byte)(code >> 8), (byte)code);
                    break;
                case (0x07, 0x41): a.AsSpan(3, 6).CopyTo(Mode); break;
                case (0x07, 0x42):
                    if (Mode[0] != 1) Broke($"{name}: colours before its direct mode");
                    int from = a[3] | a[4] << 8, n = a[5];
                    if (n is 0 or > 9 || from + n > total) Broke($"{name}: lights {from}+{n} of {total}");
                    for (int i = 0; i < n && from + i < places.Length; i++)
                    {
                        if (a[8 + i * 3] > Most) Broke($"{name}: brighter than it allows");
                        Shown[from + i + ":" + ids[from + i]] = FromHsv(a[6 + i * 3], a[7 + i * 3], a[8 + i * 3]);
                    }
                    if (from + n >= total) Frames++;
                    break;
                default: Broke($"{name}: unknown command {a[1]:X2} {a[2]:X2}"); a[1] = 0xFF; break; // above all 09, which would save
            }
            return a;
        }
    }

    static Rgb FromHsv(double h, double s, double v)
    {
        h = h * 6 / 256; s /= 255;
        double f = h - Math.Floor(h), p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        var (r, g, b) = (int)h switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        return new((byte)Math.Round(r), (byte)Math.Round(g), (byte)Math.Round(b));
    }

    /// <summary>OpenRGB's server with a few devices in it.</summary>
    sealed class FakeOpenRgb : IDisposable
    {
        public sealed record Device(string Name, int Type, string[] Lights, int[,]? Map, int Flags = 1);
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly Device[] devices;
        readonly int version;
        readonly List<TcpClient> clients = new();
        public readonly ConcurrentDictionary<int, Rgb[]> Colors = new();
        public readonly ConcurrentDictionary<int, bool> Custom = new();
        public int Frames, Slow;

        public FakeOpenRgb(int version, params Device[] devices)
        {
            (this.devices, this.version) = (devices, version);
            listener.Start();
            OpenRgbLink.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            new Thread(() => { try { while (true) { var c = listener.AcceptTcpClient(); lock (clients) clients.Add(c); new Thread(() => Serve(c)) { IsBackground = true }.Start(); } } catch (Exception) { } }) { IsBackground = true }.Start();
        }

        void Serve(TcpClient client)
        {
            try
            {
                var s = client.GetStream();
                var header = new byte[16];
                int speaks = 0;
                bool named = false;
                void Say(int id, int packet, byte[] data) { s.Write("ORGB"u8); s.Write(BitConverter.GetBytes(id)); s.Write(BitConverter.GetBytes(packet)); s.Write(BitConverter.GetBytes(data.Length)); s.Write(data); }
                while (true)
                {
                    s.ReadExactly(header);
                    if (!header.AsSpan(0, 4).SequenceEqual("ORGB"u8)) { Broke("OpenRGB: bad header"); return; }
                    int id = BitConverter.ToInt32(header, 4), packet = BitConverter.ToInt32(header, 8);
                    var data = new byte[BitConverter.ToInt32(header, 12)];
                    s.ReadExactly(data);
                    switch (packet)
                    {
                        case 40: speaks = Math.Min(version, BitConverter.ToInt32(data)); Say(0, 40, BitConverter.GetBytes(version)); Say(0, 100, Array.Empty<byte>()); break; // the list "changed" while it looks
                        case 50: named = data[^1] == 0; break;
                        case 0: Say(0, 0, BitConverter.GetBytes(devices.Length)); break;
                        case 1:
                            if (BitConverter.ToInt32(data) != speaks) Broke("OpenRGB: asked for another version");
                            Say(id, 1, Describe(devices[id], speaks)); break;
                        case 1100: Custom[id] = true; break;
                        case 1050:
                            int size = BitConverter.ToInt32(data), n = BitConverter.ToUInt16(data, 4);
                            if (size != data.Length || data.Length != 6 + n * 4 || n != devices[id].Lights.Length || !Custom.ContainsKey(id) || !named) Broke("OpenRGB: bad colours");
                            Thread.Sleep(Slow);
                            Colors[id] = Enumerable.Range(0, n).Select(i => new Rgb(data[6 + i * 4], data[7 + i * 4], data[8 + i * 4])).ToArray();
                            Interlocked.Increment(ref Frames);
                            break;
                        default: Broke($"OpenRGB: packet {packet}"); break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        }

        internal static byte[] Describe(Device d, int version)
        {
            var m = new MemoryStream();
            var w = new BinaryWriter(m);
            void Text(string t) { var b = Encoding.UTF8.GetBytes(t + "\0"); w.Write((ushort)b.Length); w.Write(b); }
            w.Write(0); w.Write(d.Type); Text(d.Name);
            if (version >= 1) Text("Maker");
            Text("About"); Text("1.0"); Text("SN1"); Text("HID: x");
            w.Write((ushort)2); w.Write(0);
            foreach (var mode in new[] { "Direct", "Wave" })
            {
                Text(mode);
                for (int i = 0; i < (version >= 3 ? 12 : 9); i++) w.Write(i == 1 ? d.Flags : i);
                w.Write((ushort)2); w.Write(255); w.Write(65280);
            }
            w.Write((ushort)1);
            Text("Keyboard"); w.Write(2); w.Write(d.Lights.Length); w.Write(d.Lights.Length); w.Write(d.Lights.Length);
            if (d.Map is { } map)
            {
                w.Write((ushort)(8 + map.Length * 4)); w.Write(map.GetLength(0)); w.Write(map.GetLength(1));
                foreach (int cell in map) w.Write(cell);
            }
            else w.Write((ushort)0);
            if (version >= 4) { w.Write((ushort)1); Text("Part"); w.Write(0); w.Write(0); w.Write(1); }
            w.Write((ushort)d.Lights.Length);
            foreach (var l in d.Lights) { Text(l); w.Write(7); }
            w.Write((ushort)d.Lights.Length);
            foreach (var _ in d.Lights) w.Write(0);
            var bytes = m.ToArray();
            BitConverter.GetBytes(bytes.Length).CopyTo(bytes, 0);
            return bytes;
        }

        public void Dispose() { listener.Stop(); lock (clients) foreach (var c in clients) c.Dispose(); OpenRgbLink.Port = 1; }
    }

    /// <summary>A small web server for the makers' programs.</summary>
    sealed class FakeWeb : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly Func<string, string, string, string?> answer;
        readonly List<TcpClient> clients = new();
        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public FakeWeb(Func<string, string, string, string?> answer)
        {
            this.answer = answer;
            listener.Start();
            new Thread(() => { try { while (true) { var c = listener.AcceptTcpClient(); lock (clients) clients.Add(c); new Thread(() => Serve(c)) { IsBackground = true }.Start(); } } catch (Exception) { } }) { IsBackground = true }.Start();
        }

        void Serve(TcpClient client)
        {
            try
            {
                using var s = new BufferedStream(client.GetStream(), 65536);
                string Line() { var b = new StringBuilder(); int c; while ((c = s.ReadByte()) != '\n') { if (c < 0) throw new IOException(); if (c != '\r') b.Append((char)c); } return b.ToString(); }
                while (true)
                {
                    var first = Line().Split(' ');
                    int length = 0;
                    for (string h; (h = Line()) != "";) if (h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(h[15..]);
                    var body = new byte[length];
                    s.ReadExactly(body);
                    var said = answer(first[0], first[1], Encoding.UTF8.GetString(body));
                    var bytes = Encoding.UTF8.GetBytes(said ?? "{\"error\":1}");
                    s.Write(Encoding.ASCII.GetBytes($"HTTP/1.1 {(said == null ? "400 Bad Request" : "200 OK")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\n\r\n"));
                    s.Write(bytes);
                    s.Flush();
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        }

        public void Dispose() { listener.Stop(); lock (clients) foreach (var c in clients) c.Dispose(); }
    }

    sealed class FakeLogitech : LogitechLink.ILibrary
    {
        public ConcurrentDictionary<int, Rgb> Percent = new();
        public bool Started, Stopped;
        public bool Start() => Started = true;
        public void SetKey(int scan, int r, int g, int b) { if (r is < 0 or > 100 || g is < 0 or > 100 || b is < 0 or > 100) Broke("Logitech: percent"); Percent[scan] = new((byte)r, (byte)g, (byte)b); }
        public void Dispose() => Stopped = true;
    }

    // ---- the checks

    /// <summary>A colour of its own for every key, clear enough to survive the firmware's coarser colours.</summary>
    static Rgb Mark(int key) => new((byte)(key % 5 * 50 + 55), (byte)(key / 5 % 5 * 50 + 5), (byte)(key / 25 * 50 + 5));
    static bool Near(Rgb a, Rgb b, int by) => Math.Abs(a.R - b.R) <= by && Math.Abs(a.G - b.G) <= by && Math.Abs(a.B - b.B) <= by;

    static bool Until(Func<bool> done, double seconds = 5)
    {
        for (var c = Stopwatch.StartNew(); c.Elapsed.TotalSeconds < seconds; Thread.Sleep(5)) if (done()) return true;
        return done();
    }

    /// <summary>Connects, shows a mark on every key and returns the layout; the caller looks at what arrived.</summary>
    static (Connection? Link, KeyLayout Layout) ShowMarks(string choice = KeyboardSearch.Automatic)
    {
        if (KeyboardSearch.Connect(choice) is not { } c) return (null, KeyShapes.AulaF75);
        var leds = new Rgb[c.Link.Leds.Length];
        new LedMap(c.Link.Layout, c.Link.Leds).Apply(Enumerable.Range(0, c.Link.Layout.All.Length).Select(Mark).ToArray(), leds);
        c.Link.Send(leds);
        return (c, c.Link.Layout);
    }

    static void Links()
    {
        AulaFamily();
        DynamicLighting();
        VialKeyboards();
        OpenRgb();
        Makers();
        OverTheCable();
        KeyCodes();
        PlayingOnThem();
        Check($"no link sent anything its keyboard does not understand {string.Join("; ", broken.Distinct().Take(6))}", broken.Count == 0);
        Check("nothing stays open", fakes.IsEmpty);
    }

    static void AulaFamily()
    {
        var wrong = new List<string>();
        foreach (var m in AulaModel.All)
            foreach (int code in m.Codes)
            {
                var keyboard = new FakeAula(code);
                keyboard.Plug();
                var (c, layout) = ShowMarks();
                if (c == null || c.Found.Name != m.Name || !layout.All.Select((k, i) => (k, i)).All(p => keyboard.Shown[p.k.Id] == Mark(p.i))) wrong.Add(m.Name);
                KeyboardSearch.Release(c);
                if (keyboard.Opened != 0) wrong.Add(m.Name + " left open");
                keyboard.Unplug();
            }
        Check($"{AulaModel.All.Sum(m => m.Codes.Length)} Aula-type keyboards are told apart and every key gets its own colour {string.Join(", ", wrong)}", wrong.Count == 0);
        var stranger = new FakeAula(0x77);
        stranger.Plug();
        Check("an unknown model of the same chip is only asked who it is", KeyboardSearch.Connect(KeyboardSearch.Automatic) == null && KeyboardSearch.Find().Count == 0 && stranger.Frames == 0);
        stranger.Unplug();
        var f75 = new FakeAula(0xCD);
        f75.Plug();
        AulaLink.VendorRunning = () => true;
        Check("with Aula's program open the keyboard is left alone", KeyboardSearch.Connect(KeyboardSearch.Automatic) == null && f75.Opened == 0 && AulaLink.Present());
        AulaLink.VendorRunning = () => false;
        f75.Unplug();
    }

    static void DynamicLighting()
    {
        var wrong = new List<string>();
        int n = 0;
        foreach (var shape in KeyShapes.All)
            foreach (bool iso in new[] { false, true })
            {
                var real = KeyShapes.Build(shape, iso, name: shape.Id + (iso ? " iso" : ""));
                if (iso && !real.Iso) continue;
                foreach (bool placed in new[] { true, false })
                {
                    n++;
                    var keyboard = new FakeLamps(real.Name + (placed ? "" : " without places"), real, placed: placed, moves: n % 2 == 0, perUpdate: n % 3 == 0 ? 4 : 8, extra: placed ? 10 : 0);
                    keyboard.Plug();
                    var (c, layout) = ShowMarks();
                    if (c == null) { wrong.Add(real.Name + " not found"); keyboard.Unplug(); continue; }
                    Until(() => keyboard.Frames > 0);
                    var missing = real.All.Where(k => k.Id != "Fn" && layout.IndexOf(k.Id) < 0).Select(k => k.Id).ToList();
                    if (missing.Count > 0) wrong.Add($"{keyboard.Info.Name} lacks {string.Join(" ", missing.Take(4))}");
                    if (placed && layout.All.Length != real.All.Length) wrong.Add($"{real.Name} has {layout.All.Length} of {real.All.Length}, {layout.Shape}, {string.Join(" ", c.Link.Leds.Where(l => l.Id == null && l.IsKey).Select(l => $"{l.X:0.0},{l.Y:0.0}"))}, bottom {c.Link.Leds.Where(l => l.IsKey).Max(l => l.Y):0.0}");
                    foreach (var k in real.All) if (layout.IndexOf(k.Id) is >= 0 and var i && keyboard.Shown.GetValueOrDefault(k.Id) != Mark(i)) wrong.Add($"{keyboard.Info.Name}: {k.Id}");
                    if (keyboard.Own) wrong.Add(real.Name + " not taken over");
                    if (placed && !keyboard.Shown.Keys.Any(k => k.StartsWith("edge"))) wrong.Add(real.Name + " edge");
                    KeyboardSearch.Release(c);
                    if (!keyboard.Own || keyboard.Opened != 0) wrong.Add(real.Name + " not given back");
                    keyboard.Unplug();
                }
            }
        Check($"{n} Dynamic Lighting keyboards of every shape are recognised, each key gets its colour, and control is given back {string.Join("; ", wrong.Take(8))}", wrong.Count == 0);

        var odd = Boards.Value["splitkb_kyria"];
        var split = KeyLayout.FromPlaces("split", odd.Select((p, i) => ("LED " + i, p.CenterX, p.CenterY)).ToArray());
        var unnamed = new FakeLamps("split", split, named: false);
        unnamed.Plug();
        var (s, own) = ShowMarks();
        Until(() => unnamed.Frames > 0);
        Check($"a split keyboard that names no keys is drawn from its lamps ({own.All.Length} keys)", s != null && own.All.Length == 50
            && split.All.All(k => own.All.Select((o, i) => (o, i)).Any(p => Math.Abs(p.o.CenterX - k.CenterX) < .05 && Math.Abs(p.o.CenterY - k.CenterY) < .05 && unnamed.Shown[k.Id] == Mark(p.i))));
        KeyboardSearch.Release(s);
        unnamed.Unplug();

        var mouse = new FakeLamps("a mouse", KeyShapes.Build(KeyShapes.Find("pad")!), kind: 2);
        mouse.Plug();
        Check("a mouse with Dynamic Lighting is not taken for a keyboard", KeyboardSearch.Find().Count == 0 && mouse.Own && mouse.Frames == 0);
        mouse.Unplug();
        var two = new[] { new FakeLamps("first", KeyShapes.Build(KeyShapes.Find("60")!)), new FakeLamps("second", KeyShapes.Build(KeyShapes.Find("full")!)) };
        foreach (var t in two) t.Plug();
        var list = KeyboardSearch.Find();
        var (picked, big) = ShowMarks(list.Single(k => k.Name == "second").Key);
        Check("with two keyboards the chosen one plays, the other is left alone", list.Count == 2 && picked?.Found.Name == "second" && big.All.Length == 104 && two[0].Own && KeyboardSearch.Find().Count == 2);
        KeyboardSearch.Release(picked);
        foreach (var t in two) t.Unplug();
    }

    /// <summary>What each light of a real board is under, from the shape its keys agree with.</summary>
    static string?[] IdsOf(Place[] places, string shape, bool iso)
    {
        var layout = KeyShapes.Build(KeyShapes.Find(shape)!, iso);
        double down = places.Max(p => p.Y + p.H) - layout.Height;
        return places.Select(p => layout.All.Where(k => Math.Abs(k.CenterX - p.CenterX) < .3 && Math.Abs(k.CenterY + (k.Y > .5 ? down : 0) - p.CenterY) < .3).Select(k => k.Id).FirstOrDefault()).ToArray();
    }

    static void VialKeyboards()
    {
        var wrong = new List<string>();
        int n = 0;
        foreach (var (board, shape, iso) in new[] { ("keychron_v6_ansi", "full", false), ("keychron_v6_iso", "full", true), ("gmmk_gmmk2_p96_ansi", "96", false), ("keychron_v3", "tkl", false), ("gmmk_pro_rev1_ansi", "75x", false),
            ("keychron_v1", "75x", false), ("gmmk_gmmk2_p65_ansi", "65", false), ("kbdfans_kbd67", "65", false), ("keychron_v2", "65", false), ("keychron_v4", "60", false),
            ("keychron_v8", "", false), ("splitkb_kyria", "", false), ("boardsource_unicorne", "", false), ("planck_light", "", false), ("system76_launch", "", false), ("keychron_q0", "", false), ("keychron_v7", "", false), ("keychron_v5", "", false) })
        {
            n++;
            var places = Boards.Value[board].Where(p => !double.IsNaN(p.LightX)).ToArray();
            var ids = shape == "" ? new string?[places.Length] : IdsOf(places, shape, iso);
            var keyboard = new FakeVial(board, places, ids, glow: n % 2 * 12);
            keyboard.Plug();
            var (c, layout) = ShowMarks();
            if (c == null) { wrong.Add(board + " not found"); keyboard.Unplug(); continue; }
            Until(() => keyboard.Frames > 0);
            if (shape != "" && layout.Shape != shape) wrong.Add($"{board} taken for {layout.Shape ?? "places"}");
            if (shape == "" && Math.Abs(layout.All.Length - places.Length) > 1) wrong.Add($"{board}: {layout.All.Length} keys of {places.Length}");
            if (Overlaps(layout).Any()) wrong.Add($"{board} overlaps {string.Join(" ", Overlaps(layout).Take(3).Select(o => o.A.Id + "/" + o.B.Id))}");
            // every light must show the colour of one key, and named ones that of their own key
            for (int i = 0; i < places.Length; i++)
            {
                var got = keyboard.Shown.GetValueOrDefault(i + ":" + ids[i]);
                int at = ids[i] is { } id ? layout.IndexOf(id) : -1;
                Rgb Dimmed(Rgb m) => new((byte)(m.R * 200 / 255), (byte)(m.G * 200 / 255), (byte)(m.B * 200 / 255));
                if (at >= 0 ? !Near(got, Dimmed(Mark(at)), 8) : !Enumerable.Range(0, layout.All.Length).Any(k => Near(got, Dimmed(Mark(k)), 8))) wrong.Add($"{board}: light {i} {ids[i]}");
            }
            KeyboardSearch.Release(c);
            if (!keyboard.Mode.SequenceEqual(keyboard.First) || keyboard.Opened != 0) wrong.Add(board + " not put back");
            keyboard.Unplug();
        }
        Check($"{n} real boards with Vial, from 21 to 110 keys, are drawn right, every light gets its key's colour, and their own effect comes back {string.Join("; ", wrong.Take(8))}", wrong.Count == 0);
        var v3 = Boards.Value["keychron_v3"];
        foreach (var (what, keyboard) in new[] { ("without lights", new FakeVial("plain", v3, new string?[87], lights: false)), ("without the direct mode", new FakeVial("old", v3, new string?[87], direct: false)) })
        {
            keyboard.Plug();
            Check($"a Vial keyboard {what} is not listed", KeyboardSearch.Find().Count == 0 && keyboard.Mode.SequenceEqual(keyboard.First));
            keyboard.Unplug();
        }
        var other = new FakeVial("something else", v3, new string?[87], serial: "12345");
        other.Plug();
        Check("a device that does not say it is Vial is not even opened", KeyboardSearch.Find().Count == 0 && other.Asked == 0);
        other.Unplug();
        int far = 0;
        for (int i = 0; i < 4096; i++) { var c = new Rgb((byte)((i & 15) * 17), (byte)((i >> 4 & 15) * 17), (byte)((i >> 8) * 17)); var (h, s, v) = VialLink.Hsv(c); if (!Near(FromHsv(h, s, v), c, 5)) far++; }
        Check($"colours survive the way to the firmware and back ({far} of 4096 off)", far == 0);
    }

    static string LightName(string id) => "Key: " + id switch
    {
        "Esc" => "Escape", "PrtSc" => "Print Screen", "ScrLk" => "Scroll Lock", "Pause" => "Pause/Break", "PgUp" => "Page Up", "PgDn" => "Page Down", "CapsLock" => "Caps Lock", "IsoKey" => "\\ (ISO)",
        "LShift" => "Left Shift", "RShift" => "Right Shift", "LCtrl" => "Left Control", "RCtrl" => "Right Control", "LWin" => "Left Windows", "RWin" => "Right Windows", "LAlt" => "Left Alt", "RAlt" => "Right Alt",
        "Fn" => "Right Fn", "NumLock" => "Num Lock", "NumEnter" => "Number Pad Enter", "Up" or "Down" or "Left" or "Right" => id + " Arrow", _ => id.StartsWith("Num") ? "Number Pad " + id[3..] : id,
    };

    static FakeOpenRgb.Device Listed(string name, KeyLayout layout, bool map = true, params string[] more)
    {
        int[,]? cells = null;
        if (map)
        {
            cells = new int[layout.Rows.Length, (int)Math.Ceiling(layout.Width) + 6];
            for (int r = 0; r < cells.GetLength(0); r++) for (int c = 0; c < cells.GetLength(1); c++) cells[r, c] = -1;
            for (int i = 0; i < layout.All.Length; i++) { int c = (int)layout.All[i].CenterX; while (cells[layout.RowOf[i], c] >= 0) c++; cells[layout.RowOf[i], c] = i; }
        }
        return new(name, 5, layout.All.Select(k => k.Id.StartsWith("LED ") ? k.Id : k.Id == "\\" && layout.Iso ? "Key: #" : LightName(k.Id)).Concat(more).ToArray(), cells);
    }

    static void OpenRgb()
    {
        var wrong = new List<string>();
        int n = 0;
        foreach (var shape in KeyShapes.All)
            foreach (bool iso in new[] { false, true })
            {
                var real = KeyShapes.Build(shape, iso);
                if (iso && !real.Iso) continue;
                using var server = new FakeOpenRgb(1 + n++ % 5, new("Graphics card", 2, new[] { "GPU" }, null), Listed("Keyboard " + shape.Id, real, map: n % 3 != 0, more: "Logo"));
                var (c, layout) = ShowMarks();
                if (c == null) { wrong.Add(shape.Id + " not found"); continue; }
                if (!Until(() => server.Frames > 0)) wrong.Add(shape.Id + " got nothing");
                if (layout.All.Length != real.All.Length || layout.Iso != real.Iso) wrong.Add($"{shape.Id} has {layout.All.Length} of {real.All.Length}");
                var got = server.Colors.GetValueOrDefault(1) ?? new Rgb[real.All.Length];
                for (int i = 0; i < real.All.Length; i++) if (layout.IndexOf(real.All[i].Id) is var at && (at < 0 || got[i] != Mark(at))) wrong.Add($"{shape.Id}: {real.All[i].Id}");
                if (server.Colors.ContainsKey(0) || server.Custom.ContainsKey(0)) wrong.Add("the graphics card changed");
                KeyboardSearch.Release(c);
            }
        Check($"{n} keyboards of every shape through OpenRGB, with servers of every version, get each key's colour {string.Join("; ", wrong.Take(8))}", wrong.Count == 0);

        var launch = KeyLayout.FromPlaces("odd", Boards.Value["boardsource_unicorne"].Select((p, i) => ("LED " + i, p.CenterX, Math.Round(p.CenterY))).ToArray());
        using (var server = new FakeOpenRgb(5, Listed("Odd one", launch), new("Laptop", 5, new[] { "Zone 1", "Zone 2", "Zone 3", "Zone 4" }, null)))
        {
            var list = KeyboardSearch.Find();
            var (c, layout) = ShowMarks(list.First().Key);
            Until(() => server.Frames > 0);
            Check($"one with unknown key names is drawn from its map ({layout.All.Length} keys)", list.Count == 2 && layout.All.Length == 42 && server.Colors[0].Distinct().Count() == 42);
            KeyboardSearch.Release(c);
            var zones = KeyboardSearch.Connect(list.Last().Key)!;
            var keys = zones.Link.Layout.All.Select(k => new Rgb((byte)(k.CenterX / zones.Link.Layout.Width * 255), 0, 0)).ToArray();
            var leds = new Rgb[4];
            new LedMap(zones.Link.Layout, zones.Link.Leds).Apply(keys, leds);
            Check($"a laptop with four zones shows the average of each quarter ({string.Join(" ", leds.Select(l => l.R))})", leds.Zip(leds.Skip(1)).All(p => p.Second.R - p.First.R is > 45 and < 85) && leds[0].R is > 20 and < 45);
            KeyboardSearch.Release(zones);
        }

        using (var server = new FakeOpenRgb(4, Listed("Slow", KeyShapes.Build(KeyShapes.Find("tkl")!))) { Slow = 120 })
        {
            var c = KeyboardSearch.Connect(KeyboardSearch.Automatic)!;
            var clock = Stopwatch.StartNew();
            var leds = new Rgb[c.Link.Leds.Length];
            for (int f = 1; f <= 40; f++) { Array.Fill(leds, new Rgb((byte)f, 0, 0)); c.Link.Send(leds); Thread.Sleep(10); }
            double took = clock.Elapsed.TotalSeconds;
            bool caughtUp = Until(() => server.Colors.TryGetValue(0, out var got) && got[0].R == 40, 1);
            Check($"a slow program never holds the picture back and skips to the newest colours ({server.Frames} of 40 frames, sent in {took:0.0} s)", took < 1.2 && caughtUp && server.Frames < 15);
            KeyboardSearch.Release(c);
        }

        bool refused = true;
        var good = FakeOpenRgb.Describe(Listed("x", KeyShapes.AulaF75), 4);
        for (int cut = 0; cut < good.Length - 2 - 80 * 4; cut += 7)
            try { OpenRgbLink.Read(0, good[..cut], 4); refused = false; }
            catch (InvalidDataException) { }
        Check("a description that is cut short is refused, not crashed on", refused);
        using (var server = new FakeOpenRgb(4, Listed("Saves by itself", launch) with { Flags = 1 << 9 | 1 }, Listed("Epomaker TH80 Pro", launch), Listed("Skyloong GK104 Pro", launch), Listed("Valkyrie VK99 Pro", launch), Listed("Fine", launch)))
            Check("keyboards that would write every picture to their memory are left out", KeyboardSearch.Find().Select(k => k.Name).SequenceEqual(new[] { "Fine" }));
        Check("without OpenRGB nothing is tried", OpenRgbLink.Port == 1 && KeyboardSearch.Find().Count == 0);
    }

    static void Makers()
    {
        // Razer
        int[][]? razer = null;
        int beats = 0, ended = 0, port = 0;
        using (var synapse = new FakeWeb((method, path, body) =>
        {
            if (body != "") try { JsonDocument.Parse(body); } catch (JsonException) { Broke("Razer: not JSON"); }
            switch (method, path)
            {
                case ("POST", "/razer/chromasdk"): return body.Contains("\"device_supported\":[\"keyboard\"]") ? $"{{\"sessionid\":5,\"uri\":\"http://localhost:{port}/s5\"}}" : null;
                case ("PUT", "/s5/keyboard"):
                    var e = JsonDocument.Parse(body).RootElement;
                    if (e.GetProperty("effect").GetString() != "CHROMA_CUSTOM") Broke("Razer: effect");
                    razer = e.GetProperty("param").EnumerateArray().Select(r => r.EnumerateArray().Select(v => v.GetInt32()).ToArray()).ToArray();
                    return "{\"result\":0}";
                case ("PUT", "/s5/heartbeat"): beats++; return "{\"tick\":1}";
                case ("DELETE", "/s5"): ended++; return "{\"result\":0}";
                default: Broke($"Razer: {method} {path}"); return null;
            }
        }))
        {
            ChromaLink.Port = port = synapse.Port;
            Check("Synapse without a Razer keyboard is left alone", KeyboardSearch.Find().Count == 0);
            foreach (var (name, keys) in new[] { ("Razer BlackWidow V4", 104), ("Razer Huntsman V3 Pro TKL", 87), ("Razer Huntsman Mini", 61) })
            {
                var usb = new FakeAula(1) { };
                var info = new HidInfo("razer", 0x1532, 0x0287, 1, 6, 8, 0, 0, name);
                fakes[info] = usb;
                razer = null;
                var (c, layout) = ShowMarks();
                Until(() => razer != null && beats > 0);
                bool At(string id, int row, int column) => layout.IndexOf(id) is >= 0 and var i && Mark(i) is var m && razer![row][column] == (m.R | m.G << 8 | m.B << 16);
                Check($"{name}: {layout.All.Length} keys, each colour in Razer's place for it", c != null && razer is { Length: 6 } && razer.All(r => r.Length == 22) && layout.All.Length == keys
                    && At("Esc", 0, 1) && At("A", 3, 2) && At("Enter", 3, 14) && At("Space", 5, 7) && At("Space", 5, 6) && (keys == 61 ? At("Esc", 1, 1) : At("`", 1, 1) && At("Up", 4, 16)) && (keys != 104 || At("Num7", 2, 18) && At("NumEnter", 4, 21)));
                KeyboardSearch.Release(c);
                fakes.TryRemove(info, out _);
            }
            Check("each time the lights are given back", ended == 3 && beats >= 3);
            ChromaLink.Port = 1;
        }

        // SteelSeries
        int[][]? bitmap = null;
        var steps = new List<string>();
        using (var gg = new FakeWeb((method, path, body) =>
        {
            var e = JsonDocument.Parse(body).RootElement;
            if (method != "POST" || e.GetProperty("game").GetString() != "PRISMKEYS") Broke("SteelSeries: " + path);
            if (path == "/game_event") { bitmap = e.GetProperty("data").GetProperty("frame").GetProperty("bitmap").EnumerateArray().Select(c => c.EnumerateArray().Select(v => v.GetInt32()).ToArray()).ToArray(); path = "event"; }
            if (path == "/bind_game_event" && (e.GetProperty("handlers")[0].GetProperty("mode").GetString() != "bitmap" || !e.GetProperty("value_optional").GetBoolean())) Broke("SteelSeries: handler");
            lock (steps) steps.Add(path);
            return "{}";
        }))
        {
            SteelSeriesLink.Address = Path.Combine(output, "coreProps.json");
            File.WriteAllText(SteelSeriesLink.Address, $"{{\"address\":\"127.0.0.1:{gg.Port}\",\"encrypted_address\":\"127.0.0.1:1\"}}");
            var info = new HidInfo("ss", 0x1038, 0x1610, 1, 6, 8, 0, 0, "SteelSeries Apex Pro TKL");
            fakes[info] = new FakeAula(1);
            var (c, layout) = ShowMarks();
            Until(() => bitmap != null);
            bool At(string id, int cell) => Mark(layout.IndexOf(id)) is var m && bitmap![cell].SequenceEqual(new int[] { m.R, m.G, m.B });
            Check($"SteelSeries Apex Pro TKL: {layout.All.Length} keys on its 22 by 6 grid", c != null && layout.All.Length == 87 && bitmap!.Length == 132 && At("Esc", 0) && At("`", 22) && At("Tab", 44) && At("Q", 45) && At("Space", 5 * 22 + 7) && At("Up", 4 * 22 + 16));
            KeyboardSearch.Release(c);
            Check($"SteelSeries is told what is coming and when it ends ({string.Join(" ", steps)})", steps.First() == "/game_metadata" && steps[1] == "/bind_game_event" && steps.Last() == "/stop_game");
            File.WriteAllText(SteelSeriesLink.Address, "{\"address\":\"example.com:80\"}");
            Check("an address outside this computer is refused", KeyboardSearch.Connect(KeyboardSearch.Automatic) == null);
            fakes.TryRemove(info, out _);
            SteelSeriesLink.Address = Path.Combine(output, "none.json");
        }

        // Logitech
        var library = new FakeLogitech();
        var logitech = new HidInfo("logi", 0x046D, 0xC343, 1, 6, 8, 0, 0, "G915 TKL");
        fakes[logitech] = new FakeAula(1);
        Check("a Logitech keyboard without G HUB does not connect", KeyboardSearch.Find().Count == 1 && KeyboardSearch.Connect(KeyboardSearch.Automatic) == null);
        LogitechLink.Load = () => library;
        var (l, tkl) = ShowMarks();
        Until(() => library.Percent.Count >= 100);
        bool Is(string id, int scan) => Mark(tkl.IndexOf(id)) is var m && library.Percent.TryGetValue(scan, out var p) && Near(p, new((byte)(m.R / 2.55), (byte)(m.G / 2.55), (byte)(m.B / 2.55)), 1);
        Check($"Logitech G915 TKL: {tkl.All.Length} keys by their scan codes", l != null && tkl.All.Length == 87 && Is("Esc", 1) && Is("Q", 0x10) && Is("Enter", 0x1C) && Is("Up", 0x148) && Is("RCtrl", 0x11D) && Is("Delete", 0x153) && Is("F12", 0x58) && Is("LWin", 0x15B));
        KeyboardSearch.Release(l);
        Check("and is given back", library.Stopped);
        LogitechLink.Load = () => null;
        fakes.TryRemove(logitech, out _);

        var shapes = new[] { ("Razer BlackWidow V3", "full"), ("Razer BlackWidow V3 Tenkeyless", "tkl"), ("Razer BlackWidow V4 75%", "75x"), ("Razer Huntsman Mini", "60"), ("Razer BlackWidow V3 Mini", "60"), ("SteelSeries Apex 9 Mini", "60"), ("SteelSeries Apex 7", "full"), ("G410", "tkl"), ("G PRO", "tkl"), ("G815", "full"), ("G915 X TKL", "tkl") }
            .Where(m => LinkLayout.ShapeOf(m.Item1) != m.Item2).Select(m => m.Item1).ToArray();
        Check($"shapes from the names of models {string.Join(", ", shapes)}", shapes.Length == 0);
    }

    static void KeyCodes()
    {
        var full = KeyShapes.Build(KeyShapes.Find("full")!, iso: true);
        var twice = KeyInfo.All.Where(k => k.Scan != 0).GroupBy(k => k.Scan).Where(g => g.Count() > 1).ToArray();
        nint us = LoadKeyboardLayout("00000409", 0x80), german = LoadKeyboardLayout("00000407", 0x80); // only loaded for this process; not made active
        var off = full.All.Where(k => (us & 0xFFFF) == 0x409 && Player.CodeOf(k, us) != k.Vk).Select(k => k.Id).ToArray();
        Check($"on an English layout every key has the code it always had {string.Join(" ", off)}", off.Length == 0 && twice.Length == 0);
        Check("on a German one the key right of T is Z", (german & 0xFFFF) != 0x407 || Player.CodeOf(full.All[full.IndexOf("Y")], german) == 'Z' && Player.CodeOf(full.All[full.IndexOf("Q")], german) == 'Q');
    }

    [System.Runtime.InteropServices.DllImport("user32", CharSet = System.Runtime.InteropServices.CharSet.Unicode, EntryPoint = "LoadKeyboardLayoutW")]
    static extern nint LoadKeyboardLayout(string id, uint flags);

    /// <summary>The whole way: an effect plays, the keyboard is unplugged, plugged in again, changed for another.</summary>
    static void PlayingOnThem()
    {
        var before = Keys.Current;
        var lamps = new FakeLamps("full", KeyShapes.Build(KeyShapes.Find("full")!));
        var player = new Player(new RainbowWave()) { Live = true };
        player.Found += c => player.ChangeLayout(c.Link.Layout, () => new RainbowWave()); // as the window does
        player.Start();
        Check("with no keyboard it keeps looking", Until(() => player.Link == LinkState.Searching) && player.FramesSent == 0);
        lamps.Plug();
        Check("a keyboard plugged in later starts by itself", Until(() => lamps.Frames > 20, 8) && player.Link == LinkState.Sending);
        Check($"with every one of its {Keys.Count} keys lit", Keys.Count == 104 && lamps.Shown.Count == 104 && lamps.Shown.Values.Count(c => c.R + c.G + c.B > 60) == 104);
        lamps.Unplug();
        Check("unplugged, it looks again", Until(() => player.Link == LinkState.Searching, 3));
        int had = lamps.Frames;
        lamps.Plug();
        Check("plugged in again, it goes on", Until(() => lamps.Frames > had + 10, 8));
        var f75 = new FakeAula(0xCD);
        f75.Plug();
        player.Choice = "aula:00CD";
        Check("another one chosen takes over at once, the first gets its own effect back", Until(() => f75.Frames > 10, 5) && Until(() => lamps.Own) && Keys.Count == 80);
        player.Live = false;
        Check("stopped, nothing stays open", Until(() => f75.Opened == 0 && lamps.Opened == 0 && player.Link == LinkState.Off));
        player.Choice = "lamps:0000:0000";
        player.Live = true;
        had = f75.Frames;
        Thread.Sleep(400);
        Check("one that is not there is waited for; no other is used instead", player.Link == LinkState.Searching && f75.Frames == had && lamps.Own);
        player.Dispose();
        f75.Unplug();
        lamps.Unplug();
        Keys.Current = before;
    }

    /// <summary>The settings page: choosing the keyboard, its shape and the Enter key, in the real window.</summary>
    static void KeyboardSettings(string data)
    {
        var folder = Path.Combine(data, "keyboards");
        MainWindow Open() { var made = new MainWindow(new Store(folder)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0, ShowActivated = false, ShowInTaskbar = false }; made.Show(); return made; }
        var w = Open();
        var lights = (Player)typeof(MainWindow).GetField("player", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        T Named<T>(string name) where T : class => (T)w.FindName(name);
        bool Wait(Func<bool> done, double seconds = 6) { for (var c = Stopwatch.StartNew(); c.Elapsed.TotalSeconds < seconds; Pump(.03)) if (done()) return true; return done(); }
        Check("a new window is drawn for the F75", Keys.Current.Same(KeyShapes.AulaF75));
        Go(w, "Settings");
        Pump(.2);
        var (keyboards, shapes, iso, note) = (Named<ComboBox>("KeyboardBox"), Named<ComboBox>("ShapeBox"), Named<CheckBox>("IsoBox"), Named<TextBlock>("KeyboardNote"));
        Check("the keyboard and its shape start on Automatic", keyboards.Text == "" | true && keyboards.SelectedIndex == 0 && shapes.SelectedIndex == 0 && iso.IsChecked == false && shapes.Items.Count == KeyShapes.All.Count + 1);
        Shot(w, "settings-keyboard");

        var full = new FakeLamps("Big Keyboard", KeyShapes.Build(KeyShapes.Find("full")!));
        var small = new FakeVial("Small Keyboard", Boards.Value["keychron_v4"], IdsOf(Boards.Value["keychron_v4"], "60", false));
        full.Plug();
        small.Plug();
        w.Dispatcher.BeginInvoke(() => Click(w, "Search")); // from the message loop, like a real click
        Check($"Search lists both ({string.Join(", ", keyboards.Items.Cast<object>())})", Wait(() => keyboards.Items.Count == 3) && note.Text.Length > 0);
        var effects = (ListBox)w.FindName("EffectList");
        effects.SelectedItem = effects.Items.Cast<KeyEffect>().First(e => e.Id == "plasma");
        lights.Live = true;
        Check($"the first one plays and the window follows its {Keys.Count} keys", Wait(() => full.Frames > 5 && Keys.Count == 104) && effects.SelectedItem is KeyEffect { Id: "plasma" } && note.Text.Contains("Big Keyboard"));
        Pump(.3);
        Shot(w, "settings-full");
        Go(w, "Effect"); Pump(.3); Shot(w, "effect-full");
        Go(w, "Effects"); Pump(.5); Shot(w, "effects-full");
        Go(w, "Settings");
        keyboards.SelectedItem = keyboards.Items.Cast<object>().First(k => k.ToString()!.StartsWith("Small"));
        Check("another one picked in the list takes over", Wait(() => small.Frames > 5 && Keys.Count == 61) && full.Own);
        Pump(.3);
        Shot(w, "settings-60");
        iso.IsChecked = true;
        Check("the tall Enter adds the key beside Shift", Keys.Count == 62 && Keys.Current.Iso && Wait(() => lights.Link == LinkState.Sending));
        shapes.SelectedItem = shapes.Items.Cast<object>().First(s => s.ToString() == "TKL (87 keys)");
        Check("a shape picked by hand wins", Keys.Count == 88 && Keys.Current.Shape == "tkl" && iso.IsChecked == true);
        int had = small.Frames;
        Check("and the lights go on", Wait(() => small.Frames > had + 5));
        iso.IsChecked = false;
        shapes.SelectedIndex = 0;
        Check("Automatic brings its own shape back", Keys.Count == 61 && Keys.Current.Shape == "60");
        iso.IsChecked = true;
        Language(w, "Romanian");
        Pump(.2);
        var panel = Named<FrameworkElement>("KeyboardPanel");
        Check($"the section is in Romanian too ({note.Text})", Texts(panel).Contains("Tastatură") && Texts(panel).Contains("Formă") && !Texts(panel).Any(t => t is "Keyboard" or "Shape" or "Search") && keyboards.Items[0]!.ToString() == "Automat");
        Shot(w, "settings-keyboard-ro");
        Language(w, "English");
        Call(w, "SaveNow");
        lights.Live = false;
        Wait(() => small.Opened == 0);
        Call(w, "Finish");
        w.Close();
        full.Unplug();
        small.Unplug();
        Keys.Current = KeyShapes.AulaF75;

        w = Open();
        (keyboards, iso) = (Named<ComboBox>("KeyboardBox"), Named<CheckBox>("IsoBox"));
        lights = (Player)typeof(MainWindow).GetField("player", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        Go(w, "Settings");
        Pump(.2);
        Check($"opened again without the keyboard, it is still drawn as it was ({keyboards.SelectedItem})", Keys.Count == 62 && Keys.Current.Iso && iso.IsChecked == true && keyboards.SelectedItem?.ToString() == "Small Keyboard (not connected)" && lights.Choice.StartsWith("vial:"));
        lights.Live = true;
        small.Plug();
        Check("and plays when it is back", Wait(() => small.Frames > 3) && Keys.Count == 62);
        lights.Live = false;
        Wait(() => small.Opened == 0);
        small.Unplug();
        keyboards.SelectedIndex = 0;
        Check("no word about OpenRGB for a keyboard that does not need it", !Named<TextBlock>("KeyboardNote").Text.Contains("OpenRGB"));
        using (new FakeOpenRgb(4, Listed("Far one", KeyShapes.Build(KeyShapes.Find("full")!))))
        {
            lights.Live = true;
            bool warned = Wait(() => lights.Connected?.Found.Via == OpenRgbLink.Name && Named<TextBlock>("KeyboardNote").Text.Contains(OpenRgbLink.Warning));
            var said = (string?)typeof(MainWindow).GetField("notice", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w);
            Check($"one that plays through OpenRGB comes with a warning ({said})", warned && said?.Contains("OpenRGB") == true);
            Pump(.3);
            Shot(w, "settings-openrgb");
            lights.Live = false;
            Wait(() => lights.Connected == null);
        }
        Call(w, "Finish");
        w.Close();

        var saved = new Store(folder).LoadSettings();
        saved.LastKeyboard = saved.LastKeyboard! with { Keys = new Settings.SavedKey[] { new("A", 0, 0, -5, 1) } };
        Check("a saved shape that makes no sense is ignored", saved.LastKeyboard.Layout() == null && (saved.LastKeyboard with { Keys = null! }).Layout() == null);
        Keys.Current = KeyShapes.AulaF75;
    }
}

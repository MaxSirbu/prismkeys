// Checks for the keyboards of the big makers driven straight over the cable. Each stand-in takes only the commands that are
// published for it, and fails on everything else: a wrong byte, a wrong order, or anything the keyboard would save.
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using PrismKeys;

static partial class Program
{
    /// <summary>A USB keyboard whose lights are known by number only.</summary>
    abstract class FakeUsb : FakeHid
    {
        protected UsbModel Model = null!;
        protected bool Tall;
        HidInfo info = null!;
        public ConcurrentDictionary<int, Rgb> Lit = new();
        /// <summary>Whether a program has the lights.</summary>
        public bool Taken;
        public override HidInfo Info => info;
        protected virtual (int Input, int Output, int Feature) Lengths => (65, 65, 0);
        /// <summary>Whether it can be told to go back to its own lights.</summary>
        public virtual bool GivesBack => true;
        /// <summary>Whether it can say which kind of Enter it has.</summary>
        public virtual bool Tells => false;

        public static FakeUsb Of(UsbModel model, bool tall, int channel = 0)
        {
            FakeUsb k = model.Driver switch
            {
                "razer" => new FakeRazer(), "corsair" => new FakeCorsair(), "corsair2" => new FakeNewCorsair(), "steelseries" => new FakeApex(), "steelm" => new FakeM750(), "steelzones" => new FakeApex3(),
                "hyperx4" => new FakeHyperX(), "hyperxcore" => new FakeHyperXCore(), "hyperx44" => new FakeOrigins2(), "hyperxfps" or "hyperxelite" => new FakeHyperXPlanes(), "asus" => new FakeAsus(), "wooting" => new FakeWooting(),
                "ducky" => new FakeDucky(), "duckyone" => new FakeDuckyOne(), "skyloong" => new FakeSkyloong(), "valkyrie" => new FakeValkyrie(), "annepro" => new FakeAnnePro(), _ => throw new Exception(model.Driver),
            };
            (k.Model, k.Tall) = (model, tall);
            var (number, page, usage) = model.Channels[Math.Min(channel, model.Channels.Length - 1)];
            k.Place(number ?? 1, page ?? 0xFF00, usage ?? 1);
            return k;
        }

        protected void Place(int number, int page, int usage) => info = new($@"\\?\hid#vid_{Model.Vendor:x4}&pid_{Model.Product:x4}&mi_{number:x2}&col02#8&{Model.Name.GetHashCode():x}&0&0001#{{4d1e55b2}}", Model.Vendor, Model.Product, page, usage,
            Lengths.Input, Lengths.Output, Lengths.Feature, Model.Name);

        protected void Bad(string what, byte[] r) => Broke($"{Model.Name}: {what}: {Convert.ToHexString(r, 0, Math.Min(16, r.Length))}");
        protected static bool Is(byte[] r, int at, params byte[] bytes) => r.AsSpan(at, bytes.Length).SequenceEqual(bytes);
        protected static bool Empty(byte[] r, int from) => r.AsSpan(from).IndexOfAnyExcept((byte)0) < 0;
        /// <summary>A command of these bytes and nothing after them.</summary>
        protected static bool Only(byte[] r, params byte[] bytes) => r[0] == 0 && Is(r, 1, bytes) && Empty(r, 1 + bytes.Length);
        protected static byte[] Reply(int length, params byte[] bytes) { var r = new byte[length]; bytes.CopyTo(r, 1); return r; }
        protected void NeedsTaking(byte[] r) { if (!Taken) Bad("colours before taking over", r); }
    }

    sealed class FakeRazer : FakeUsb
    {
        readonly Dictionary<int, Rgb> waiting = new();
        bool asked;
        protected override (int, int, int) Lengths => (0, 0, 91);
        public override bool Tells => true;

        public override void SetFeature(byte[] r)
        {
            var s = Model.Settings;
            int rows = int.Parse(s[3]), columns = int.Parse(s[4]), size = r[6];
            byte sum = 0;
            for (int i = 3; i < 89; i++) sum ^= r[i];
            if (r[0] != 0 || r[1] != 0 || r[2] != Convert.ToByte(s[1], 16) || r[3] != 0 || r[4] != 0 || r[5] != 0 || r[89] != sum || r[90] != 0) Bad("a broken report", r);
            void Row(int at, int row, int first, int last)
            {
                if (row >= rows || last >= columns || first > last) { Bad("no such row", r); return; }
                for (int c = first; c <= last; c++) waiting[row * columns + c] = new(r[at + (c - first) * 3], r[at + 1 + (c - first) * 3], r[at + 2 + (c - first) * 3]);
            }
            void Apply() { if (waiting.Count != rows * columns) Bad("rows missing", r); foreach (var (n, c) in waiting) Lit[n] = c; waiting.Clear(); Taken = true; Frames++; }
            switch (s[0], r[7], r[8])
            {
                case (_, 0x00, 0x86) when Empty(r[..89], 9): asked = true; break;
                case ("extended", 0x0F, 0x03) when size == columns * 3 + 5 && Is(r, 9, 0, 0): Row(14, r[11], r[12], r[13]); break;
                case ("extended", 0x0F, 0x02) when size == 0x0C && Is(r, 9, 0, 0, 8) && Empty(r[..89], 12): Apply(); break;
                case ("extended", 0x0F, 0x02) when size == 6 && Is(r, 9, 0, Convert.ToByte(s[2], 16), 3) && Empty(r[..89], 12): Taken = false; break;
                case ("standard", 0x03, 0x0B) when size == columns * 3 + 4 && r[9] == 0xFF: Row(13, r[10], r[11], r[12]); break;
                case ("linear", 0x03, 0x0C) when size == 0x32: Row(11, 0, r[9], r[10]); break;
                case ("standard" or "linear", 0x03, 0x0A) when size == 2 && Is(r, 9, 5, 0) && Empty(r[..89], 11): Apply(); break;
                case ("standard" or "linear", 0x03, 0x0A) when size == 1 && r[9] == 4 && Empty(r[..89], 10): Taken = false; break;
                default: Bad("unknown command", r); break;
            }
        }

        public override void GetFeature(byte[] r)
        {
            if (!asked) Bad("read before asking", r);
            Array.Clear(r);
            (r[1], r[2], r[6], r[8], r[9]) = (2, Convert.ToByte(Model.Settings[1], 16), 2, 0x86, (byte)(Tall ? 2 : 1));
        }
    }

    sealed class FakeCorsair : FakeUsb
    {
        readonly byte[] waiting = new byte[256];
        readonly byte[][] planes = { new byte[256], new byte[256], new byte[256] };
        int parts, maps;
        bool special;
        public override bool Tells => true;

        public override byte[] Answer(byte[] r)
        {
            var kind = Model.Settings[0];
            bool needs = kind is "plat" or "mk2" or "k68";
            int size = kind is "plat" or "k95" ? 168 : 144;
            if (Only(r, 0x0E, 0x01)) { var about = Reply(65, 0x0E, 0x01); (about[0x15], about[0x18]) = (0xC0, (byte)(Tall ? 1 : 0)); return about; }
            if (Only(r, 0x07, 0x04, 0x02) && needs) special = true;
            else if (Only(r, 0x07, 0x04, 0x01)) special = false;
            else if (Only(r, 0x07, 0x05, 0x02, 0x00, 0x03)) Taken = true;
            else if (Only(r, 0x07, 0x05, 0x01)) Taken = false;
            else if (Only(r, 0x07, 0x05, 0x08, 0x00, 0x01) && needs && special) maps = 0;
            else if (Is(r, 0, 0, 0x07, 0x40, 0x1E, 0))
            {
                maps++;
                for (int i = 0; i < 30; i++) if (r[6 + i * 2] != 0xC0 || i > 0 && r[5 + i * 2] <= r[3 + i * 2] || r[5 + i * 2] is 0x3F or 0x41 or 0x42 or 0x53 or 0x55 or 0x6F) Bad("a bad key list", r);
            }
            else if (r[0] == 0 && r[1] == 0x7F && r[2] is >= 1 and <= 3 && r[4] == 0)
            {
                NeedsTaking(r);
                if (needs && maps != 4) Bad("keys not listed first", r);
                if (r[2] != ++parts || r[3] != Math.Min(60, size - (parts - 1) * 60) || !Empty(r, 5 + r[3])) Bad("a bad part", r);
                r.AsSpan(5, r[3]).CopyTo(waiting.AsSpan((r[2] - 1) * 60));
            }
            else if (Is(r, 0, 0, 0x07, 0x28) && r[3] is >= 1 and <= 3 && r[4] == 3 && r[5] == (r[3] == 3 ? 2 : 1) && parts == 3 && Empty(r, 6))
            {
                waiting.CopyTo(planes[r[3] - 1], 0);
                parts = 0;
                if (r[3] == 3) { for (int i = 0; i < size; i++) Lit[i] = new(planes[0][i], planes[1][i], planes[2][i]); Frames++; }
            }
            else Bad("unknown command", r);
            return Reply(65);
        }
    }

    sealed class FakeNewCorsair : FakeUsb
    {
        readonly List<byte> data = new();
        int expected = -1;
        byte open;
        bool Silent => Model.Product == 0x1B6E;
        /// <summary>Some of the newer ones know only the older way.</summary>
        byte Target => (byte)(Silent || Model.Settings[0] == "planes" ? 1 : 0x22);
        protected override (int, int, int) Lengths => (int.Parse(Model.Settings[2]), int.Parse(Model.Settings[2]), 0);
        public override bool Tells => !Silent;

        public override byte[] Answer(byte[] r)
        {
            var answer = Reply(r.Length, r[1], r[2]);
            if (r[0] != 0 || r[1] != (Silent ? 0x80 : 8)) Bad("a bad start", r);
            switch (r[2])
            {
                case 0x01 when Is(r, 3, 3, 0) && r[5] is 1 or 2 && Empty(r, 6): Taken = r[5] == 2; break;
                case 0x02 when r[3] == Convert.ToByte(Model.Settings[1], 16) && Empty(r, 4): break;
                case 0x02 when r[3] == 0x41 && Empty(r, 4): answer[4] = (byte)(Tall ? 2 : 1); break;
                case 0x0D when r[3] is 0 or 1 && Empty(r, 5):
                    if (r[4] != Target) { answer[3] = 1; if (r[3] == 1) Bad("opened something it does not have", r); break; }
                    if (open != 0) Bad("opened twice", r);
                    (open, expected) = ((byte)(r[3] + 1), -1);
                    data.Clear();
                    break;
                case 0x06 when open == 2 && r[3] == 1 && expected < 0 && Is(r, 6, 0, 0): NeedsTaking(r); expected = r[4] | r[5] << 8; data.AddRange(r[8..]); break;
                case 0x07 when open == 2 && r[3] == 1 && data.Count < expected: data.AddRange(r[4..]); break;
                case 0x05 when Is(r, 3, 1, 0) && Empty(r, 5): if (open == 2) Show(r); open = 0; break;
                default: Bad("unknown command", r); break;
            }
            return Silent ? new byte[r.Length] : answer;
        }

        void Show(byte[] r)
        {
            if (data.Count < expected || data.Skip(expected).Any(b => b != 0)) Bad("not all of the colours", r);
            bool triples = Target == 0x22;
            if (triples && (data[0], data[1]) != (0x12, 0)) Bad("a bad list of colours", r);
            int count = (triples ? expected - 2 : expected) / 3;
            for (int i = 0; i < count; i++) Lit[i] = triples ? new(data[2 + i * 3], data[3 + i * 3], data[4 + i * 3]) : new(data[i], data[count + i], data[count * 2 + i]);
            Frames++;
        }
    }

    sealed class FakeApex : FakeUsb
    {
        public string Firmware = "1.18.3";
        bool started;
        bool Newest => Model.Settings[0] == "3" || Model.Product is 0x1614 or 0x1634 or 0x1620 && Firmware == "1.19.7";
        protected override (int, int, int) Lengths => (65, 65, int.Parse(Model.Settings[1]));

        public override void SetFeature(byte[] r)
        {
            if (Only(r, 0x4B) && Newest) { started = true; return; }
            if (r[0] != 0 || r[1] != (Newest || Model.Settings[0] == "2" ? 0x40 : 0x3A) || Newest && !started || r[2] == 0 || 3 + r[2] * 4 > r.Length || !Empty(r, 3 + r[2] * 4)) { Bad("unknown command", r); return; }
            for (int i = 0; i < r[2]; i++) Lit[r[3 + i * 4]] = new(r[4 + i * 4], r[5 + i * 4], r[6 + i * 4]);
            Taken = true;
            Frames++;
        }

        public override byte[] Answer(byte[] r)
        {
            if (Only(r, 0x90) && Model.Product is 0x1614 or 0x1634 or 0x1620) return Reply(65, Encoding.ASCII.GetBytes("\u0010" + Firmware).Select((b, i) => i == 0 ? (byte)0x90 : b).ToArray());
            if (Only(r, (byte)(Newest ? 0x41 : 0x3B))) Taken = false;
            else Bad("unknown command", r);
            return Reply(65);
        }
    }

    sealed class FakeM750 : FakeUsb
    {
        int step;
        protected override (int, int, int) Lengths => (0, 0, 513);
        public override bool GivesBack => false;
        public override void SetFeature(byte[] r)
        {
            if (step is 0 or 2 && Only(r, 0, 0, 0, 1, 0, 0x85) || step == 1 && Only(r, 0, 0, 0, 3, 1, 0, 0xFF)) { step++; return; }
            if (step < 3 || !Is(r, 0, 0, 0, 0, 1, 0x8E, 1, 3, 6, 0x16) || !Empty(r, 9 + 132 * 3)) { Bad("unknown command", r); return; }
            for (int i = 0; i < 132; i++) Lit[i] = new(r[9 + i * 3], r[10 + i * 3], r[11 + i * 3]);
            Frames++;
        }
    }

    sealed class FakeApex3 : FakeUsb
    {
        bool Ten => Model.Settings[0] == "ten";
        protected override (int, int, int) Lengths => Ten ? (33, 33, 0) : (65, 65, 0);
        public override bool GivesBack => false;
        public override byte[] Answer(byte[] r)
        {
            int zones = Ten ? 10 : 8;
            if (!(Ten ? Is(r, 0, 0, 0x0B, 0) : Is(r, 0, 0, 0x21, 0xFF)) || !Empty(r, 3 + zones * 3)) Bad("unknown command", r);
            for (int i = 0; i < zones; i++) Lit[i] = new(r[3 + i * 3], r[4 + i * 3], r[5 + i * 3]);
            Frames++;
            return Reply(r.Length);
        }
    }

    sealed class FakeHyperX : FakeUsb
    {
        int next = -1;
        protected override (int, int, int) Lengths => (0, 0, 65);
        public override bool GivesBack => false;
        public override void SetFeature(byte[] r)
        {
            int packets = int.Parse(Model.Settings[0]);
            if (next < 0 || next == packets)
            {
                if (!Only(r, 0x04, 0xF2, 0, 0, 0, 0, 0, 0, byte.Parse(Model.Settings[1]))) Bad("colours without a start", r);
                next = 0;
                return;
            }
            for (int i = 0; i < 16; i++)
            {
                if (r[1 + i * 4] == 0x81) Lit[next * 16 + i] = new(r[2 + i * 4], r[3 + i * 4], r[4 + i * 4]);
                else if (!Empty(r, 1 + i * 4)) Bad("a bad colour", r);
            }
            if (++next == packets) Frames++;
        }
    }

    sealed class FakeHyperXCore : FakeUsb
    {
        readonly byte[] data = new byte[380];
        int got;
        public override bool GivesBack => false;
        public override byte[] Answer(byte[] r)
        {
            int size = Math.Min(60, 380 - got);
            if (!Is(r, 0, 0, 0xA2, (byte)(got / 60), 0, (byte)size) || !Empty(r, 5 + size)) Bad("unknown command", r);
            r.AsSpan(5, size).CopyTo(data.AsSpan(got));
            if ((got += size) < 380) return Reply(65);
            got = 0;
            for (int block = 0; block < 8; block++) // blocks of 16 greens, 16 reds, 16 blues, of which the first six of each eight are lights
                for (int i = 0; i < 12; i++)
                {
                    int at = block * 48 + i / 6 * 8 + i % 6;
                    if (at + 32 >= 380) break;
                    Lit[block * 12 + i] = new(data[at + 16], data[at], data[at + 32]);
                }
            Frames++;
            return Reply(65);
        }
    }

    sealed class FakeOrigins2 : FakeUsb
    {
        int next = -1;
        public override bool GivesBack => false;
        public override byte[] Answer(byte[] r)
        {
            if (Is(r, 0, 0x44, 1, 4, 0) && Empty(r, 4)) next = 0;
            else if (next >= 0 && Is(r, 0, 0x44, 2, (byte)next, 0))
            {
                for (int i = 0; i < 20; i++) Lit[next * 20 + i] = new(r[4 + i * 3], r[5 + i * 3], r[6 + i * 3]);
                if (++next == 4) { next = -1; Frames++; }
            }
            else Bad("unknown command", r);
            return Reply(65);
        }
    }

    sealed class FakeHyperXPlanes : FakeUsb
    {
        // the extra lights of the Elite, as red, green and blue places
        const string Extra = "08 29 39,48 28 38,88 78 68,09 19 3A,89 79 69,0A 1A 2A,8A 7A 6A,0B 1B 2B,8B 7B 6B,0C 1C 2C,8C 7C 6C,0D 1D 2D,8D 7D 6D,0E 1E 2E,8F 6E 5E,8E 7E 5D,0F 1F 2F,4F 6F 5F,92 82 72,13 23 33,93 83 73,12 22 32";
        readonly byte[][] planes = new byte[4][];
        int next;
        protected override (int, int, int) Lengths => (0, 0, 264);
        public override bool GivesBack => false;
        public override void SetFeature(byte[] r)
        {
            bool elite = Model.Driver == "hyperxelite";
            if (!Is(r, 0, 7, 0x16, (byte)(next + 1), 0xA0)) { Bad("unknown command", r); return; }
            planes[next++] = r;
            if (next < (elite ? 4 : 3)) return;
            next = 0;
            for (int i = 4; i < 264; i++) Lit[i] = new(planes[0][i], planes[1][i], planes[2][i]);
            if (elite)
                foreach (var (places, i) in Extra.Split(',').Select((p, i) => (p.Split(' ').Select(x => Convert.ToInt32(x, 16)).ToArray(), i)))
                    Lit[1000 + i] = new(planes[3][places[0]], planes[3][places[1]], planes[3][places[2]]);
            Frames++;
        }
    }

    sealed class FakeAsus : FakeUsb
    {
        public int Pad = 1; // on the right
        int zone;
        string Kind => Model.Settings[0];
        public override bool GivesBack => Kind == "claymore";
        public override bool Tells => Kind == "";
        public override byte[] Answer(byte[] r)
        {
            if (Only(r, 0x12, 0x12) && Kind == "") { var layout = Reply(65, 0x12, 0x12); (layout[5], layout[6]) = ((byte)(Tall ? 2 : 1), 1); return layout; }
            if (Kind == "claymore")
            {
                if (Only(r, 0x41, 0x03)) { Taken = true; return Reply(65); }
                if (Only(r, 0x41, 0x00)) { Taken = false; return Reply(65); }
                if (Only(r, 0x40, 0x60)) { var pad = Reply(65, 0x40, 0x60); (pad[5], pad[6]) = Pad switch { 1 => ((byte)0, (byte)1), 2 => ((byte)1, (byte)1), _ => ((byte)0, (byte)0) }; return pad; }
                NeedsTaking(r);
            }
            if (!Is(r, 0, 0, 0xC0, 0x81) || r[3] is 0 or > 15 || r[4] != 0 || !Empty(r, 5 + r[3] * 4)) { Bad("unknown command", r); return Reply(65); }
            zone = 0;
            for (int i = 0; i < r[3]; i++) Lit[Kind == "zones" ? zone++ : r[5 + i * 4]] = new(r[6 + i * 4], r[7 + i * 4], r[8 + i * 4]);
            Frames++;
            return Reply(65, 0xC0);
        }
    }

    sealed class FakeWooting : FakeUsb
    {
        bool ready;
        readonly byte[][] parts = new byte[5][];
        bool Old => Model.Settings[0] == "old";
        bool New => Info.UsagePage == 0xFF55;
        protected override (int, int, int) Lengths => Old ? (65, 129, 8) : (65, 2046, 8);
        public override void SetFeature(byte[] r)
        {
            if (Only(r, 0xD0, 0xDA, 33)) ready = Taken = true;
            else if (Only(r, 0xD0, 0xDA, 32)) Taken = false;
            else Bad("unknown command", r);
        }

        public override byte[] Answer(byte[] r)
        {
            if (!ready) Bad("colours without a start", r);
            if (!Old)
            {
                if (!(New ? Is(r, 0, 4, 0xD1, 0xDA, 11) : Is(r, 0, 0, 0xD0, 0xDA, 11)) || !Empty(r, 4 + 126 * 2)) Bad("unknown command", r);
                for (int i = 0; i < 126; i++) { int c = r[4 + i * 2] | r[5 + i * 2] << 8; Lit[i] = new((byte)(c >> 11 << 3), (byte)(c >> 5 << 2), (byte)(c << 3)); }
                Frames++;
                return Reply(65);
            }
            ushort crc = 0;
            for (int i = 0; i < 127; i++) { crc ^= (ushort)(r[i] << 8); for (int b = 0; b < 8; b++) crc = (ushort)(crc >= 0x8000 ? crc * 2 ^ 0x1021 : crc * 2); }
            int part = r[4] * 2 + r[5] / 96, last = Model.Product == 0xFF01 ? 3 : 4;
            if (!Is(r, 0, 0, 0xD0, 0xDA, 11) || r[5] % 96 != 0 || part > last || r[127] != (byte)crc || r[128] != crc >> 8) { Bad("a bad part", r); return Reply(65); }
            parts[part] = r;
            if (part < last) return Reply(65);
            for (int light = 0; light < (last + 1) * 24; light++)
            {
                int n = light % 24, at = 6 + n / 12 * 0x30 + n % 12 / 6 * 8 + n % 6;
                Lit[-1 - light] = new(parts[light / 24][at], parts[light / 24][at + 16], parts[light / 24][at + 32]); // by the number of the light, not of the place
            }
            Frames++;
            return Reply(65);
        }

        /// <summary>A few of the old ones' lights, to check the table of places: Esc, F1, 1, Q, Space, the arrows.</summary>
        public static readonly (string Key, int Light)[] Known = { ("Esc", 0), ("F1", 11), ("`", 2), ("1", 1), ("Q", 4), ("A", 6), ("LCtrl", 10), ("Space", 33), ("Up", 78), ("Left", 70), ("Down", 79) };
    }

    sealed class FakeDucky : FakeUsb
    {
        readonly byte[] data = new byte[460];
        int next = -1;
        public override byte[] Answer(byte[] r)
        {
            if (Only(r, 0x41, 1)) Taken = true;
            else if (Only(r, 0x41, 0)) Taken = false;
            else if (Only(r, 0x56, 0x81, 0, 0, 1, 0, 0, 0, 8, 0, 0, 0, 0xAA, 0xAA, 0xAA, 0xAA) && next == -1) { NeedsTaking(r); next = 0; }
            else if (next == 0 && Is(r, 0, 0, 0x56, 0x83, 0, 0, 1, 0, 0, 0, 0x80, 1, 0, 0xC1, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0)) { r.AsSpan(25).CopyTo(data); next++; }
            else if (next is > 0 and < 8 && Is(r, 0, 0, 0x56, 0x83, (byte)next, 0)) { r.AsSpan(5).CopyTo(data.AsSpan(40 + (next - 1) * 60)); next++; }
            else if (next == 8 && Only(r, 0x51, 0x28, 0, 0, 0xFF)) { for (int i = 0; i < 153; i++) Lit[i] = new(data[i * 3], data[i * 3 + 1], data[i * 3 + 2]); next = -1; Frames++; }
            else Bad("unknown command", r);
            return Reply(65);
        }
    }

    sealed class FakeDuckyOne : FakeUsb
    {
        int mode;
        bool painting;
        public override byte[] Answer(byte[] r)
        {
            if (Only(r, 0x41, 1)) mode = 1;
            else if (Only(r, 0x41, 2) && mode == 1) mode = 2;
            else if (Only(r, 0x41, 0)) { mode = 0; Taken = painting = false; }
            else if (Only(r, 0x51, 0x28, 0, 0, 0xFE) && mode == 1) { }
            else if (Only(r, 0xC0, 0xF0, 0, 0, 1) && mode == 2) Taken = painting = true;
            else if (painting && Is(r, 0, 0, 0xC0, 0, 0, 0) && Empty(r, 8)) for (int i = 0; i < 132; i++) Lit[i] = new(r[5], r[6], r[7]);
            else if (painting && Is(r, 0, 0, 0xC0, 1) && r[3] is >= 1 and <= 15 && r[4] == 0 && Empty(r, 5 + r[3] * 4)) { for (int i = 0; i < r[3]; i++) Lit[r[5 + i * 4]] = new(r[6 + i * 4], r[7 + i * 4], r[8 + i * 4]); Frames++; }
            else Bad("unknown command", r);
            return Reply(65, r[1], r[2]);
        }
    }

    sealed class FakeSkyloong : FakeUsb
    {
        readonly byte[] data = new byte[528];
        int got;
        public override byte[] Answer(byte[] r)
        {
            ushort sum = (ushort)(r[7] | r[8] << 8), crc = 0xFFFF;
            for (int i = 0; i < 65; i++) { crc ^= (ushort)((i is 7 or 8 ? 0 : r[i]) << 8); for (int b = 0; b < 8; b++) crc = (ushort)(crc >= 0x8000 ? crc * 2 ^ 0x1021 : crc * 2); }
            if (r[0] != 0 || sum != crc) Bad("a bad sum", r);
            (r[7], r[8]) = (0, 0);
            if (Only(r, 0x0B, 5)) Taken = true;
            else if (Only(r, 0x0B, 4)) Taken = false;
            else if (Only(r, 0x0C)) { }
            else if (Is(r, 1, 0x1A, 1) && (r[3] | r[4] << 8) == got && r[5] == 0 && r[6] == Math.Min(56, 528 - got)) { NeedsTaking(r); r.AsSpan(9, r[6]).CopyTo(data.AsSpan(got)); got += r[6]; }
            else if (Only(r, 0x1A, 2) && got == 528)
            {
                for (int i = 0; i < 132; i++) if (data[i * 4 + 3] == 0xFF) Lit[i] = new(data[i * 4], data[i * 4 + 1], data[i * 4 + 2]);
                got = 0;
                Frames++;
            }
            else Bad("unknown command", r);
            return Reply(65);
        }
    }

    sealed class FakeValkyrie : FakeUsb
    {
        int step;
        bool asked;
        protected override (int, int, int) Lengths => (0, 0, 65);
        public override bool GivesBack => false;
        public override void SetFeature(byte[] r)
        {
            if (step == 0 && Only(r, 4, 0x20, 0, 0, 0, 0, 0, 0, 8)) asked = true;
            else if (step is >= 1 and <= 7) { for (int i = 0; i < 16; i++) if (r[1 + i * 4] != 0) Lit[r[1 + i * 4]] = new(r[2 + i * 4], r[3 + i * 4], r[4 + i * 4]); }
            else if (step == 8 && Empty(r, 0)) { }
            else if (step == 9 && Only(r, 4, 2)) { asked = true; Frames++; }
            else Bad("unknown command", r);
            step = (step + 1) % 10;
        }
        public override void GetFeature(byte[] r) { if (!asked) Bad("read before asking", r); asked = false; }
    }

    sealed class FakeAnnePro : FakeUsb
    {
        readonly List<byte> data = new();
        protected override (int, int, int) Lengths => (64, 64, 0);
        public override bool GivesBack => false;
        public override byte[] Answer(byte[] r)
        {
            int part = r[4] & 15, parts = r[4] >> 4, size = r[5] - 4;
            if (part == 0) data.Clear();
            if (!Is(r, 0, 0, 123, 16, 65) || !Is(r, 6, 0, 0, 125, 32, 3, 255, 2) || parts != 5 || part * 51 != data.Count || size != (part == 4 ? 6 : 51)) { Bad("unknown command", r); return Reply(64); }
            data.AddRange(r[13..(13 + size)]);
            if (part < 4) return Reply(64);
            for (int i = 0; i < 70; i++) Lit[i] = new(data[i * 3], data[i * 3 + 1], data[i * 3 + 2]);
            Frames++;
            return Reply(64);
        }
    }

    // ---- Logitech

    enum G { Zones, Typed, Numbered }

    /// <summary>A Logitech G keyboard: its short channel, and the wide one of the older models.</summary>
    sealed class FakeG : FakeHid
    {
        readonly int product;
        readonly G way;
        readonly byte[] keys; // their codes on the USB keyboard page
        public readonly FakeWide Wide;
        public ConcurrentDictionary<(int Type, int Number), Rgb> Lit = new();
        readonly Dictionary<(int, int), Rgb> waiting = new();
        public bool Taken, HostMode, Stubborn, WideAnswers;
        int asks;
        public override HidInfo Info { get; }

        // the numbers its abilities have in this one
        static readonly Dictionary<int, byte> All = new() { [0x8070] = 9, [0x8071] = 10, [0x8080] = 11, [0x8081] = 12, [0x4522] = 13, [0x8101] = 14 };
        bool Has(int id) => id switch { 0x8070 => way != G.Numbered, 0x8080 => way == G.Typed, _ => way == G.Numbered };

        public FakeG(int product, G way, IEnumerable<string> keys)
        {
            (this.product, this.way) = (product, way);
            this.keys = keys.Select(k => (byte)KeyInfo.Of(k).Usb).Where(u => u != 0).ToArray();
            Info = new($@"\\?\hid#vid_046d&pid_{product:x4}&mi_01&col01#8&g&0&0000#{{4d1e55b2}}", 0x046D, product, 0xFF43, 0x0602, 20, 20, 0, "G");
            Wide = new(this);
        }

        public void PlugBoth() { Plug(); if (way == G.Typed) Wide.Plug(); }
        public void UnplugBoth() { Unplug(); Wide.Unplug(); }

        static int NumberOf(byte usb) => usb >= 0xE0 ? usb - 0x78 : usb - 3;

        public override byte[]? Answer(byte[] r)
        {
            if (r[0] != 0x11 || r[1] != 0xFF || (r[3] & 15) == 0) { Broke($"G: bad report {Convert.ToHexString(r)}"); return null; }
            byte f = r[2], function = (byte)(r[3] & 0xF0);
            byte[] Yes(params byte[] data) { var a = new byte[20]; r.AsSpan(0, 4).CopyTo(a); data.CopyTo(a, 4); return a; }
            byte[] No(byte why) => new byte[] { 0x11, 0xFF, 0xFF, f, r[3], why }.Concat(new byte[14]).ToArray();
            if (++asks % 5 == 0) Later.Enqueue(new byte[] { 0x11, 0xFF, 0x03, 0x00, 1, 2, 3 }.Concat(new byte[13]).ToArray()); // it also talks of other things
            if (f == 0 && function == 0) { int id = r[4] << 8 | r[5]; return Yes(Has(id) ? All.GetValueOrDefault(id) : (byte)0); }
            switch (All.FirstOrDefault(a => a.Value == f).Key, function)
            {
                case (0x8070, 0x30) when way == G.Zones && r[4] is >= 1 and <= 5 && r[5] == 1 && r[9] == 2 && r[16] == 0: Lit[(0, r[4])] = new(r[6], r[7], r[8]); Frames++; return Yes();
                case (0x8080, 0x00): return Yes(0, product == 0xC32B ? (byte)0x13 : (byte)0x11, 0, 0, 2, 0, 120);
                case (0x8080, 0x20):
                {
                    int type = r[4] << 8 | r[5], start = r[6] << 8 | r[7];
                    if (type is not (1 or 0x10)) Broke("G: asked about lights it does not have");
                    var list = type == 1 ? keys : new byte[] { 1 };
                    var a = new byte[WideAnswers ? 64 : 20];
                    (a[0], a[1], a[2], a[3]) = ((byte)(WideAnswers ? 0x12 : 0x11), 0xFF, f, r[3]);
                    for (int i = 0; 8 + i * 4 + 3 < a.Length && i < 14 && start + i < list.Length; i++) a[8 + i * 4] = list[start + i];
                    if (!WideAnswers) return a;
                    Wide.Later.Enqueue(a);
                    return null;
                }
                case (0x8080, 0x50): foreach (var (k, c) in waiting) Lit[k] = c; waiting.Clear(); Frames++; return Yes();
                case (0x8081, 0x00):
                {
                    var bits = new byte[16];
                    foreach (int n in keys.Select(NumberOf).Append(210)) if (n / 112 == r[5]) bits[2 + n % 112 / 8] |= (byte)(1 << n % 112 % 8);
                    return Yes(bits);
                }
                case (0x8081, 0x10): for (int i = 4; i < 20 && r[i] != 0; i += 4) Put(r[i], new(r[i + 1], r[i + 2], r[i + 3])); return Yes(r[4], r[8], r[12], r[16]);
                case (0x8081, 0x60): for (int i = 7; i < 20 && r[i] != 0xFF; i++) Put(r[i], new(r[4], r[5], r[6])); return Yes(r[4..8]);
                case (0x8081, 0x70): if (asks % 3 == 0) return No(8); foreach (var (k, c) in waiting) Lit[k] = c; waiting.Clear(); Frames++; return Yes(); // sometimes busy
                case (0x8071, 0x00) when r[4] == 0xFF && r[5] == 0xFF: return Yes(0xFF, 0xFF, 2);
                case (0x8071, 0x10) when r[4] < 2 && r[5] == 0 && r[16] == 0: return Yes();
                case (0x8071, 0x50):
                    if (r[4] != 1 || (r[5], r[6]) is not ((3, 5) or (0, 0))) { Broke("G: bad takeover"); return No(2); }
                    if (Stubborn && !HostMode) return No(5);
                    Taken = r[5] == 3;
                    return Yes();
                case (0x4522, 0x10 or 0x30) when r.AsSpan(4).IndexOfAnyExcept((byte)0) < 0: return Yes();
                case (0x8101, 0x60) when Stubborn && r[4] is 3 or 5: HostMode = r[4] == 5; return Yes(r[4]);
                default: Broke($"G: unknown command {Convert.ToHexString(r)}"); return No(7);
            }
            void Put(int n, Rgb c) { if (!Taken) Broke("G: colours before taking over"); if (n != 210 && !keys.Any(k => NumberOf(k) == n)) Broke($"G: no light {n}"); waiting[(0, n)] = c; }
        }

        /// <summary>The number the light under a key has.</summary>
        public Rgb? Of(string key) => KeyInfo.Of(key).Usb is not 0 and var usb && Lit.TryGetValue(way == G.Typed ? (1, usb) : (0, NumberOf((byte)usb)), out var c) ? c : null;

        public sealed class FakeWide(FakeG owner) : FakeHid
        {
            public override HidInfo Info { get; } = new(owner.Info.Path.Replace("col01", "col02").Replace("0000#", "0001#"), 0x046D, owner.product, 0xFF43, 0x0604, 64, 64, 0, "G");
            public override byte[]? Answer(byte[] r)
            {
                int type = r[4] << 8 | r[5], count = r[6] << 8 | r[7];
                if (r[0] != 0x12 || r[1] != 0xFF || r[2] != All[0x8080] || (r[3] & 0xF0) != 0x30 || (r[3] & 15) == 0 || type is not (1 or 0x10) || count is 0 or > 14) { Broke($"G: bad colours {Convert.ToHexString(r, 0, 12)}"); return null; }
                for (int i = 0; i < count; i++) owner.waiting[(type, r[8 + i * 4])] = new(r[9 + i * 4], r[10 + i * 4], r[11 + i * 4]);
                var a = new byte[owner.WideAnswers ? 64 : 20];
                (a[0], a[1], a[2], a[3]) = ((byte)(owner.WideAnswers ? 0x12 : 0x11), 0xFF, r[2], r[3]);
                if (owner.WideAnswers) return a;
                owner.Later.Enqueue(a);
                return null;
            }
        }
    }

    // ---- the checks

    static void OverTheCable()
    {
        UsbLink.Pause = _ => { };
        UsbLink.Running = _ => false;
        EveryModel();
        Generations();
        LogitechCable();
        ProgramsInTheWay();
        Uncertain();
    }

    static void EveryModel()
    {
        var wrong = new List<string>();
        var bare = new List<string>();
        var sheet = new List<KeyLayout>();
        var shapes = new SortedDictionary<string, int>();
        int n = 0;
        foreach (var model in UsbModel.All)
            for (int channel = 0; channel < model.Channels.Length; channel++)
                foreach (bool tall in new[] { false, true })
                {
                    var keyboard = FakeUsb.Of(model, tall, channel);
                    if (tall && !(keyboard.Tells && model.Ansi != model.Iso)) continue;
                    var name = model.Name + (tall ? " ISO" : "");
                    keyboard.Plug();
                    n++;
                    var list = KeyboardSearch.Find();
                    if (list.Count != 1 || list[0].Name != model.Name) wrong.Add($"{name}: found {list.Count}");
                    var (c, layout) = ShowMarks(list.Count > 0 ? list[0].Key : "");
                    if (c == null) { wrong.Add(name + " does not open"); keyboard.Unplug(); continue; }
                    if (!Until(() => keyboard.Frames > 0)) wrong.Add(name + " got nothing");
                    KeyboardSearch.Release(c); // all of the first picture has arrived by then
                    var lights = UsbModel.Lights((tall ? model.Iso : model.Ansi)[model.Driver == "asus" && model.Ansi.Length > 1 ? 1 : 0]).Where(l => tall || !l.Tall).ToArray();
                    int near = model.Driver == "wooting" && model.Settings[0] != "old" ? 8 : 0;
                    if (model.Driver == "wooting" && model.Settings[0] == "old")
                        wrong.AddRange(FakeWooting.Known.Where(k => !keyboard.Lit.TryGetValue(-1 - k.Light, out var got) || got != Mark(layout.IndexOf(k.Key))).Select(k => $"{name}: {k.Key}"));
                    else wrong.AddRange(lights.Where(l => l.Key != null && layout.IndexOf(l.Key) >= 0).Where(l => !keyboard.Lit.TryGetValue(l.Number, out var got) || !Near(got, Mark(layout.IndexOf(l.Key!)), near)).Select(l => $"{name}: {l.Key}"));
                    if (lights.Any(l => l.Key != null))
                    {
                        var dark = layout.All.Where(k => !lights.Any(l => l.Key == k.Id)).Select(k => k.Id).ToArray();
                        if (dark.Length > 0) bare.Add($"{name}: {string.Join(" ", dark)}");
                        if (model.Name != "Wooting UwU RGB" && new[] { "Esc", "Enter", "Space", "Backspace", "Tab", "LShift", "RShift", "LCtrl", "\\", "A", "M", "1", "0" }.FirstOrDefault(k => layout.IndexOf(k) < 0) is { } gap) wrong.Add($"{name} has no {gap}");
                        if (tall && !layout.Iso) wrong.Add(name + " drawn with a long Enter");
                        if (!tall && layout.Iso) wrong.Add(name + " drawn with a tall Enter");
                        var lost = lights.Where(l => l.Key != null && layout.IndexOf(l.Key) < 0).Select(l => l.Key).Distinct().ToArray();
                        if (lost.Length > 0) bare.Add($"{name} ({layout.Shape} {layout.All.Length}) not drawn: {string.Join(" ", lost)}");
                    }
                    if (keyboard.Lit.Count > 0 && keyboard.Lit.Values.Distinct().Count() < Math.Min(lights.Length, 5)) wrong.Add(name + " is all one colour");
                    if (keyboard.Taken && keyboard.GivesBack) wrong.Add(name + " did not get its lights back");
                    if (keyboard.Opened != 0) wrong.Add(name + " left open");
                    keyboard.Unplug();
                    shapes[$"{layout.Shape} {layout.All.Length}"] = shapes.GetValueOrDefault($"{layout.Shape} {layout.All.Length}") + 1;
                    if (!sheet.Exists(l => l.Name.Split(' ')[0] == layout.Name.Split(' ')[0] && l.All.Length == layout.All.Length)) sheet.Add(layout);
                }
        Console.WriteLine($"      shapes: {string.Join(", ", shapes.Select(s => $"{s.Key} ×{s.Value}"))}");
        foreach (var b in bare) Console.WriteLine("      " + b);
        Check($"{UsbModel.All.Length} models of other makers, {n} kinds in all, get each key's colour straight over the cable and their own lights back {string.Join("; ", wrong.Distinct().Take(12))}", wrong.Count == 0 && n > 250);
        Sheet(sheet, "usb-keyboards.png", () => { var keys = new Rgb[Keys.Count]; new RainbowWave().Render(1, keys); return keys; });
    }

    static void Generations()
    {
        var model = UsbModel.All.Single(m => (m.Vendor, m.Product) == (0x1038, 0x1614));
        var apex = (FakeApex)FakeUsb.Of(model, false);
        apex.Firmware = "1.19.7";
        apex.Plug();
        var (c, _) = ShowMarks();
        Check("an Apex Pro with newer firmware gets the newer commands", Until(() => apex.Frames > 0) && c != null);
        KeyboardSearch.Release(c);
        Check("and its own lights back", !apex.Taken);
        apex.Unplug();

        var keys = new List<string>();
        foreach (int pad in new[] { 0, 1, 2 })
        {
            var claymore = (FakeAsus)FakeUsb.Of(UsbModel.All.Single(m => m.Settings[0] == "claymore"), false);
            claymore.Pad = pad;
            claymore.Plug();
            var (k, layout) = ShowMarks();
            Until(() => claymore.Frames > 0);
            keys.Add($"{layout.All.Length}{(layout.IndexOf("Num5") >= 0 ? "+" : "")}");
            KeyboardSearch.Release(k);
            claymore.Unplug();
        }
        Check($"the Claymore is drawn with its number pad only when that is attached ({string.Join(", ", keys)})", !keys[0].EndsWith('+') && keys[1].EndsWith('+') && keys[2].EndsWith('+'));

        // the glow around a board goes with the keys next to it
        var glow = FakeUsb.Of(UsbModel.All.First(m => m.Name == "Razer Huntsman Elite"), false);
        glow.Plug();
        var link = KeyboardSearch.Connect(KeyboardSearch.Automatic)!;
        var map = new LedMap(link.Link.Layout, link.Link.Leds);
        var leds = new Rgb[link.Link.Leds.Length];
        map.Apply(link.Link.Layout.All.Select(k => new Rgb((byte)(k.CenterX / link.Link.Layout.Width * 255), 0, 0)).ToArray(), leds);
        link.Link.Send(leds);
        Until(() => glow.Frames > 0);
        var set = UsbModel.Lights(UsbModel.All.First(m => m.Name == "Razer Huntsman Elite").Ansi[0]).Where(l => l is { Key: null, Column: not null }).ToArray();
        int follow = set.Count(l => Math.Abs(glow.Lit[l.Number].R / 255.0 - l.Column!.Value / 21.0) < .2);
        Check($"the glow around a Huntsman Elite follows the picture ({follow} of {set.Length} lights)", set.Length > 30 && follow > set.Length * .9);
        KeyboardSearch.Release(link);
        glow.Unplug();
    }

    static void LogitechCable()
    {
        var wrong = new List<string>();
        var kinds = new (int Product, G Way, string Shape, bool Stubborn, bool Wide)[]
        {
            (0xC33F, G.Numbered, "full", false, false), (0xC33E, G.Numbered, "full", true, false), (0xC343, G.Numbered, "tkl", false, false), (0xC358, G.Numbered, "tkl", true, false),
            (0xC331, G.Typed, "full", false, true), (0xC32B, G.Typed, "full", false, false), (0xC339, G.Typed, "tkl", false, true), (0xC330, G.Typed, "tkl", false, false), (0xC336, G.Zones, "full", false, false),
        };
        foreach (var (product, way, shape, stubborn, wide) in kinds)
        {
            var real = KeyShapes.Build(KeyShapes.Find(shape)!);
            var g = new FakeG(product, way, real.All.Select(k => k.Id)) { Stubborn = stubborn, WideAnswers = wide };
            g.PlugBoth();
            var (c, layout) = ShowMarks();
            var name = c?.Found.Name ?? product.ToString("X4");
            if (c == null) wrong.Add(name + " not found");
            if (!Until(() => g.Frames >= (way == G.Zones ? 5 : 1))) wrong.Add(name + " got nothing");
            if (way == G.Zones) { if (g.Lit.Count != 5) wrong.Add(name + " zones"); }
            else
            {
                wrong.AddRange(real.All.Where(k => KeyInfo.Of(k.Id).Usb != 0 && g.Of(k.Id) != Mark(layout.IndexOf(k.Id))).Select(k => $"{name}: {k.Id}"));
                if (layout.All.Length != real.All.Length) wrong.Add($"{name}: {layout.All.Length} of {real.All.Length} keys");
                // a second picture: one key changes, and then all to one colour
                var leds = new Rgb[c!.Link.Leds.Length];
                Array.Fill(leds, new Rgb(9, 8, 7));
                int before = g.Frames;
                c.Link.Send(leds);
                if (!Until(() => g.Frames > before && g.Lit.Values.All(v => v == new Rgb(9, 8, 7)))) wrong.Add(name + " keeps old colours");
            }
            KeyboardSearch.Release(c);
            if (g.Taken || g.HostMode) wrong.Add(name + " did not get its lights back");
            if (g.Opened != 0 || g.Wide.Opened != 0) wrong.Add(name + " left open");
            g.UnplugBoth();
        }
        Check($"{kinds.Length} Logitech keyboards list their own lights and get each key's colour without G HUB {string.Join("; ", wrong.Distinct().Take(10))}", wrong.Count == 0);
    }

    static void ProgramsInTheWay()
    {
        var open = "";
        UsbLink.Running = names => names.Contains(open);
        foreach (var (vendor, program, maker) in new[] { (0x1B1C, "iCUE", "Corsair iCUE"), (0x0B05, "LightingService", "Armoury Crate") })
        {
            var keyboard = FakeUsb.Of(UsbModel.All.First(m => m.Vendor == vendor), false);
            keyboard.Plug();
            open = program;
            Check($"with {maker} open its keyboard is left alone and the user is told", KeyboardSearch.Connect(KeyboardSearch.Automatic) == null && keyboard.Opened == 0 && UsbLink.InTheWay(KeyboardSearch.Automatic) == maker);
            open = "";
            var c = KeyboardSearch.Connect(KeyboardSearch.Automatic);
            Check("after closing it, it plays", c != null && UsbLink.InTheWay(KeyboardSearch.Automatic) == null);
            KeyboardSearch.Release(c);
            keyboard.Unplug();
        }
        UsbLink.Running = _ => false;
        var clock = Stopwatch.StartNew();
        var real = UsbLinkRunning(new[] { "no such program" });
        Check($"looking for the programs takes {clock.Elapsed.TotalMilliseconds:0} ms", !real && clock.Elapsed.TotalMilliseconds < 400);
    }

    static readonly Func<string[], bool> UsbLinkRunning = UsbLink.Running;

    static void Uncertain()
    {
        var keyboard = FakeUsb.Of(UsbModel.All.First(m => m.Driver == "valkyrie"), false);
        keyboard.Plug();
        var list = KeyboardSearch.Find();
        Check("a keyboard whose number others use too is listed, but never used unasked", list.Count == 1 && KeyboardSearch.Connect(KeyboardSearch.Automatic) == null && keyboard.Opened == 0 && keyboard.Frames == 0);
        keyboard.Unplug();

        // two of the same model, and a mouse of the same maker
        var model = UsbModel.All.First(m => m.Driver == "razer");
        FakeUsb one = FakeUsb.Of(model, false), two = FakeUsb.Of(model with { Name = model.Name + " " }, false);
        one.Plug(); two.Plug();
        var mouse = new HidInfo(@"\\?\hid#vid_1532&pid_0084&mi_02#8&m&0&0000#{4d1e55b2}", 0x1532, 0x0084, 1, 2, 0, 0, 91, "Razer DeathAdder V2");
        fakes[mouse] = one;
        var both = KeyboardSearch.Find();
        Check($"two of the same model can be told apart, and a mouse is not a keyboard ({string.Join(", ", both.Select(b => b.Key))})", both.Count == 2 && both.Select(b => b.Key).Distinct().Count() == 2);
        fakes.TryRemove(mouse, out _);
        one.Unplug(); two.Unplug();

        // pulled out while it plays
        var gone = FakeUsb.Of(UsbModel.All.First(m => m.Driver == "corsair"), false);
        gone.Plug();
        var (c, _) = ShowMarks();
        Until(() => gone.Frames > 0);
        gone.Unplug();
        bool noticed = Until(() => { try { c!.Link.Send(Enumerable.Range(0, c.Link.Leds.Length).Select(_ => new Rgb((byte)Environment.TickCount, 1, 1)).ToArray()); return false; } catch (Exception e) when (KeyboardSearch.IsLost(e)) { return true; } });
        KeyboardSearch.Release(c);
        Check("pulling the cable is noticed", noticed && gone.Opened == 0);
    }
}

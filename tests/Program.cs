// Checks for PrismKeys. Usage: dotnet run -- <output folder> [--keyboard seconds]
// Opens the real window off screen with its own data folder; --keyboard also sends frames to the connected F75.
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PrismKeys;

static class Program
{
    static int failed;
    static string output = "";

    static void Check(string what, bool ok)
    {
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
        if (!ok) failed++;
    }

    [STAThread]
    static int Main(string[] args)
    {
        output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);
        var data = Path.Combine(output, "data");
        if (Directory.Exists(data)) Directory.Delete(data, true);

        WeatherSource.Get = FakeOpenMeteo; // the tests never go online
        // "--part effects", "--part inputs" and "--part window" can run side by side, each with its own output folder
        int partAt = Array.IndexOf(args, "--part");
        bool Part(string name) => partAt < 0 || args[partAt + 1] == name;
        if (Part("effects"))
        {
            Layout();
            Effects();
            WeatherTests();
        }
        if (Part("inputs"))
        {
            Screen();
            Media(data);
            Sound();
            Bar();
            Files(data);
        }
        // Not App itself: its startup would open a second window on the real Documents folder and claim the keyboard.
        new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/PrismKeys;component/Theme.xaml", UriKind.Relative) });
        if (Part("inputs")) Startup();
        if (Part("window")) Window(data);
        int at = Array.IndexOf(args, "--keyboard");
        if (at >= 0) RealKeyboard(double.Parse(args[at + 1]));
        Console.WriteLine(failed == 0 ? "ALL PASSED" : $"{failed} FAILED");
        return failed;
    }

    static void Layout()
    {
        Check("80 keys, each with its own LED", Keys.Count == 80 && Keys.All.Select(k => k.Led).Distinct().Count() == 80);
        Check("no two keys overlap", !Keys.All.Any(a => Keys.All.Any(b => a != b && a.Y == b.Y && a.X < b.X + b.W && b.X < a.X + a.W)));
        var ini = Environment.GetEnvironmentVariable("AULA_KB_INI");
        if (!File.Exists(ini)) { Console.WriteLine("skip KB.ini comparison (AULA_KB_INI is not set to the vendor's file)"); return; }
        var wrong = new List<string>();
        int n = 0;
        foreach (Match m in Regex.Matches(File.ReadAllText(ini), @"^;(.+?)\s*\r?\n\s*K\d+=\s*\d+,\d+,\d+,\d+,\s*0x02,0x([0-9A-Fa-f]+),0x00,(\d+)", RegexOptions.Multiline))
        {
            n++;
            int i = Keys.IndexOf(m.Groups[1].Value);
            int vk = Convert.ToInt32(m.Groups[2].Value, 16);
            if (i < 0 || Keys.All[i].Led != int.Parse(m.Groups[3].Value) || (Keys.All[i].Vk != vk && Keys.All[i].Id != "Fn")) wrong.Add(m.Groups[1].Value);
        }
        Check($"{n} keys match the vendor's KB.ini {string.Join(" ", wrong)}", n == 80 && wrong.Count == 0);
    }

    /// <summary>Screen colors gets a moving rainbow, so the checks neither depend on nor record what is really on the screen.</summary>
    static KeyEffect[] WithTestScreen(KeyEffect[] effects)
    {
        int asked = 0;
        foreach (var music in effects.OfType<MusicEffect>())
            music.Listen = to =>
            {
                asked++;
                for (int b = 0; b < to.Length; b++) to[b] = (float)Math.Clamp(.55 + .45 * Math.Sin(b * .45 - asked * .2) - b * .012, 0, 1);
            };
        effects.OfType<ScreenColors>().Single().Look = to =>
        {
            asked++;
            for (int i = 0; i < Keys.Count; i++)
            {
                var c = Rgb.FromHue(Keys.All[i].CenterX / 16 + asked * .01);
                (to[i * 3], to[i * 3 + 1], to[i * 3 + 2]) = (c.R / 255.0, c.G / 255.0, c.B / 255.0);
            }
        };
        return effects;
    }

    static void Bar()
    {
        var bar = new LevelBar();
        var keys = Enumerable.Repeat(new Rgb(0, 255, 0), Keys.Count).ToArray();
        Rgb Key(string id) => keys[Keys.IndexOf(id)];
        bar.Draw(keys, 0, 1);
        Check("nothing is shown before a level is", keys.All(k => k == new Rgb(0, 255, 0)));
        bar.Show(.45, LevelBar.Volume, 10);
        bar.Draw(keys, 11, 1);
        Check("45%: keys 1 to 4 full, 5 half, the rest of the row dark", Key("1") == LevelBar.Volume && Key("4") == LevelBar.Volume
            && Key("5") == LevelBar.Volume.Scale(.5) && Key("6") == Rgb.Black && Key("0") == Rgb.Black && Key("Backspace") == Rgb.Black && Key("Q") == new Rgb(0, 255, 0));
        keys = Enumerable.Repeat(new Rgb(0, 255, 0), Keys.Count).ToArray();
        bar.Draw(keys, 12.2, 1);
        Check("then it fades", Key("1").G > 0 && Key("1").G < 255);
        keys = Enumerable.Repeat(new Rgb(0, 255, 0), Keys.Count).ToArray();
        bar.Draw(keys, 12.5, 1);
        Check("and is gone after about two seconds", keys.All(k => k == new Rgb(0, 255, 0)));
        bar.Show(0, LevelBar.Muted, 20);
        bar.Draw(keys, 20.1, 1);
        Check("at 0 the first key glows faintly", Key("1") == LevelBar.Muted.Scale(.15) && Key("2") == Rgb.Black);

        using var watch = new VolumeWatch();
        bool first = watch.Changed(out float level, out _), second = watch.Changed(out float again, out _);
        Check($"the volume can be read ({level:P0}), and an unchanged volume is not shown", !first && !second && level is >= 0 and <= 1 && again == level);
    }

    static void Sound()
    {
        const int rate = 48000, size = 2048;
        var spectrum = new Spectrum(size);
        var bands = new float[SoundReader.Bands];
        int Loudest(double hz)
        {
            var tone = Enumerable.Range(0, size).Select(i => (float)(.3 * Math.Sin(2 * Math.PI * hz * i / rate))).ToArray();
            spectrum.Analyze(tone, size, rate, bands);
            return Array.IndexOf(bands, bands.Max());
        }
        int bass = Loudest(80), voice = Loudest(440), high = Loudest(6000);
        Check($"a tone lights its own band: 80 Hz -> {bass}, 440 Hz -> {voice}, 6000 Hz -> {high}", bass is >= 3 and <= 4 && voice is >= 12 and <= 13 && high is >= 26 and <= 27);
        Check("the band of a tone is full, far bands are empty", bands[high] > .95 && bands[2] == 0);
        var quiet = new Spectrum(size);
        for (int i = 0; i < 400; i++) quiet.Analyze(new float[size], size, rate, bands);
        Check("silence lights nothing", bands.All(b => b == 0));
        var softly = new Spectrum(size);
        var soft = Enumerable.Range(0, size).Select(i => (float)(.003 * Math.Sin(2 * Math.PI * 440 * i / rate))).ToArray();
        for (int i = 0; i < 400; i++) softly.Analyze(soft, size, rate, bands);
        Check("a quiet song still fills its band after a while", bands.Max() > .95);

        var reader = new SoundReader();
        var heard = new float[SoundReader.Bands];
        var clock = Stopwatch.StartNew();
        reader.CopyLatest(heard);
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        while (clock.ElapsedMilliseconds < 3000) { reader.CopyLatest(heard); Thread.Sleep(33); }
        double load = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds / 30;
        Check($"the sound going to the speakers can be listened to, {load:0.0}% of one core", reader.Heard && load < 15);
        Thread.Sleep(900);
        Check("listening stops when nobody asks", !reader.Listening);
    }

    static void Screen()
    {
        const int w = PlainScreen.Width, h = PlainScreen.Height;
        var pixels = new byte[w * h * 4];
        void Paint(Func<int, int, Rgb> color)
        {
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) { var c = color(x, y); int at = (y * w + x) * 4; (pixels[at], pixels[at + 1], pixels[at + 2]) = (c.B, c.G, c.R); }
        }
        var colors = new double[Keys.Count * 3];
        (double R, double G, double B) Key(string id) { int i = Keys.IndexOf(id) * 3; return (colors[i], colors[i + 1], colors[i + 2]); }

        Paint((x, y) => x < w / 2 ? new(255, 0, 0) : y < h / 2 ? new(0, 255, 0) : new(0, 0, 255));
        ScreenReader.Average(pixels, w, h, w * 4, colors);
        Check("screen: left red, top right green, bottom right blue", Key("A") == (1, 0, 0) && Key("Esc") == (1, 0, 0) && Key("Delete") == (0, 1, 0) && Key("Right") == (0, 0, 1));
        Paint((_, _) => new(128, 128, 128));
        ScreenReader.Average(pixels, w, h, w * 4, colors);
        Check("screen: gray stays gray", colors.Max() - colors.Min() < 1e-6 && colors[0] is > .2 and < .6);
        Paint((_, _) => new(0, 0, 0));
        ScreenReader.Average(pixels, w, h, w * 4, colors);
        Check("screen: black stays black", colors.All(c => c == 0));

        // a new scene must glide onto the keys, but quickly; small flicker is softened
        double level = 0;
        var follower = new ScreenColors { Look = to => Array.Fill(to, level) };
        var shown = new Rgb[Keys.Count];
        double at = 0;
        void Frames(int count) { for (int f = 0; f < count; f++) follower.Render(at += 1 / 30.0, shown); }
        Frames(3);
        level = .8;
        var steps = new List<int>();
        for (int f = 0; f < 5; f++) { Frames(1); steps.Add(shown[0].R); }
        Check($"a new scene glides in over a few frames ({string.Join(", ", steps)} of 204)", steps[0] < 130 && steps[4] > 185 && steps.Zip(steps.Skip(1)).All(s => s.First < s.Second));
        Frames(30);
        int low = 255, high = 0;
        for (int f = 0; f < 60; f++) { level = f % 2 == 0 ? .78 : .82; Frames(1); low = Math.Min(low, shown[0].R); high = Math.Max(high, shown[0].R); }
        Check($"small flicker is softened (10 becomes {high - low})", high - low <= 6);

        foreach (bool card in new[] { true, false })
        {
            var real = new ScreenReader { MayDuplicate = card };
            var clock = Stopwatch.StartNew();
            real.CopyLatest(colors);
            var cpu = Process.GetCurrentProcess().TotalProcessorTime;
            int news = 0, looks = 0;
            while (clock.ElapsedMilliseconds < 3000) { looks++; real.CopyLatest(colors); if (colors.Any(c => c > 0)) news++; Thread.Sleep(33); }
            double load = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds / 30;
            string way = real.Duplicating ? "the graphics card" : "the plain way";
            Check($"the real screen can be read with {way} ({news} of {looks} looks had light), {load:0.0}% of one core", news > looks * .8 && load < 30 && (card || !real.Duplicating));
            Thread.Sleep(900);
            Check("reading stops when nobody asks", !real.Reading);
        }
    }

    static void Effects()
    {
        var keys = new Rgb[Keys.Count];
        foreach (var e in WithTestScreen(KeyEffect.CreateAll()))
        {
            var seen = new HashSet<Rgb>();
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 900; i++)
            {
                if (i % 20 == 0) (e as IKeyReactive)?.KeyPressed(i % 80);
                e.Render(i / 30.0, keys);
                foreach (var c in keys) seen.Add(c);
            }
            e.Render(0, keys); // chosen again: time starts over
            e.Render(5000, keys); // long pause, for example after sleep
            Check($"{e.Name}: {seen.Count} colours, {clock.Elapsed.TotalMilliseconds / 900:0.000} ms per frame", seen.Count > 10);
        }
        Check("every effect has its own id and name", KeyEffect.CreateAll().DistinctBy(e => e.Id).DistinctBy(e => e.Name).Count() == KeyEffect.CreateAll().Length);
        foreach (var e in KeyEffect.CreateAll().Where(e => e is IKeyReactive)) // quick typing: nothing may get slow or stuck (the pool always sways a little)
        {
            var quiet = new Rgb[Keys.Count];
            e.Render(0, quiet);
            var slowest = TimeSpan.Zero;
            for (int f = 1; f < 600; f++)
            {
                for (int n = 0; n < 3; n++) ((IKeyReactive)e).KeyPressed((f * 7 + n * 31) % Keys.Count);
                var one = Stopwatch.StartNew();
                e.Render(f / 30.0, keys);
                if (f > 5 && one.Elapsed > slowest) slowest = one.Elapsed;
            }
            for (int f = 600; f < 600 + 30 * 60; f++) e.Render(f / 30.0, keys);
            int off = Enumerable.Range(0, Keys.Count).Max(i => Math.Max(Math.Abs(keys[i].R - quiet[i].R), Math.Max(Math.Abs(keys[i].G - quiet[i].G), Math.Abs(keys[i].B - quiet[i].B))));
            if (e.Id == "today") { off = 0; quiet = keys.ToArray(); e.Render(79.98, keys); if (!quiet.SequenceEqual(keys)) off = 255; } // it keeps the day's counts: calm means it stands still
            if (e.Id == "colorwaves") off = keys.Distinct().Count() == 1 ? 0 : 255; // calm means one color everywhere, whichever came last
            Check($"{e.Name}: slowest frame {slowest.TotalMilliseconds:0.0} ms; a minute after typing it is calm again (off by {off})", slowest.TotalMilliseconds < 15 && off < (e.Id == "water" ? 42 : 30));
            ((IKeyReactive)e).KeyPressed(Keys.IndexOf("G"));
            var before = keys.ToArray();
            for (int f = 0; f < 6; f++) e.Render(80 + f / 30.0, keys);
            Check($"{e.Name}: one key press is visible", !before.SequenceEqual(keys));
        }
        var storm = new DarkLightning();
        storm.Render(0, keys);
        for (int f = 1; f < 60; f++)
        {
            if (f % 4 == 0) storm.KeyPressed(Keys.IndexOf("G"));
            storm.Render(f / 30.0, keys);
        }
        Check("fast typing leaves the sky between lightning bolts dark", keys.Count(c => c == storm.Colors[1]) > 30 && keys[Keys.IndexOf("G")].R > 120);
        Check("a barely lit sky stays lit at low brightness, and goes out at 0%", new[] { .01, .1, .4 }.All(l => storm.Colors[1].Dim(l) is { R: > 0, G: > 0, B: > 0 })
            && storm.Colors[1].Dim(0).IsBlack && Rgb.Black.Dim(.4).IsBlack && new Rgb(200, 0, 100).Dim(.5) == new Rgb(200, 0, 100).Scale(.5));
        var pool = new Water();
        pool.Render(0, keys);
        pool.KeyPressed(Keys.IndexOf("G"));
        double early = 0, late = 0;
        for (int f = 1; f <= 90; f++)
        {
            pool.Render(f / 30.0, keys);
            double mean = keys.Average(k => k.G), spread = Math.Sqrt(keys.Average(k => (k.G - mean) * (k.G - mean)));
            if (f is > 15 and <= 30) early += spread / 15;
            if (f > 75) late += spread / 15;
        }
        Check($"waves can still be followed three seconds after a key press (contrast {early:0} -> {late:0})", late > early * .4);
        var love = new Love();
        love.Render(0, keys);
        int jump = 0;
        for (int f = 1; f < 900; f++)
        {
            var was = keys.ToArray();
            love.Render(f / 30.0, keys);
            for (int i = 0; i < keys.Length; i++) jump = Math.Max(jump, Math.Abs(keys[i].G - was[i].G));
        }
        Check($"hearts glide: no key changes by more than {jump} of 255 between frames", jump < 35);
        NewEffects();
        LightAndTyping();
        Sheet();
        // The order measured in the video, at a key on the axis: white, red, green, red, green, red
        var wave = new ChristmasWave();
        int down = Keys.IndexOf("Down");
        var order = "";
        for (double t = 0; t < ChristmasWave.Period; t += .01)
        {
            wave.Render(t, keys);
            var c = keys[down];
            char now = c is { R: > 230, G: > 230, B: > 230 } ? 'W' : c is { R: > 200, G: < 60, B: < 60 } ? 'R' : c is { G: > 200, R: < 60, B: < 60 } ? 'G' : '.';
            if (now != '.' && (order.Length == 0 || order[^1] != now)) order += now;
        }
        Check("Christmas order at the Down arrow: " + order, order.TrimEnd('W') is "WRGRGR");
    }

    /// <summary>One row per effect, eight moments 0.3 s apart.</summary>
    static void LightAndTyping()
    {
        var keys = new Rgb[Keys.Count];
        double Light(Rgb c) => c.R + c.G + c.B;
        int K(string id) => Keys.IndexOf(id);
        Rgb At(string id) => keys[K(id)];
        void Play(KeyEffect e, double from, double to) { for (int f = (int)Math.Ceiling(from * 60); f <= (int)Math.Floor(to * 60); f++) e.Render(f / 60.0, keys); } // never back in time
        void Type(KeyEffect e, double at, string id) { ((IKeyReactive)e).KeyPressed(K(id)); e.Render(at, keys); }

        var eclipse = new Eclipse();
        eclipse.Render(2, keys);
        Check($"Eclipse: at first only a ring is left (middle H {At("H")}, ring 7 {At("7")}, corner {At("PgDn")})", Light(At("H")) < 120 && keys.Count(c => Light(c) > 450) is >= 6 and <= 16 && Light(At("PgDn")) < 80);
        eclipse.Render(16, keys);
        Check("later the whole sun is out in a blue sky", At("H") == eclipse.Colors[0] && At("PgDn").B > 130 && At("PgDn").R < 30);

        var neon = new BrokenNeon();
        int dark = 0, frames = 60 * 60;
        for (int f = 0; f < frames; f++)
        {
            neon.Render(f / 60.0, keys);
            if (Light(At("Esc")) < 180 || Light(At("End")) < 180 || keys.Where((c, i) => Keys.All[i].Y is > 1 and < 5).Count(c => c.G > 150 && c.R < 60) < 9) dark++;
        }
        Check($"Broken neon: mostly lit, with faults now and then ({100.0 * dark / frames:0}% of the time)", dark > frames * .03 && dark < frames * .4);

        var disco = new DiscoBall();
        var reached = new bool[Keys.Count];
        for (int f = 0; f < 60 * 30; f++) { disco.Render(f / 60.0, keys); for (int i = 0; i < keys.Length; i++) reached[i] |= Light(keys[i]) > 150; }
        Check($"Disco ball: in 30 s the spots pass over {reached.Count(x => x)} of {Keys.Count} keys", reached.Count(x => x) >= 76);

        int Jump(KeyEffect e, double seconds)
        {
            int most = 0;
            e.Render(0, keys);
            for (int f = 1; f < seconds * 60; f++)
            {
                var was = keys.ToArray();
                e.Render(f / 60.0, keys);
                for (int i = 0; i < keys.Length; i++) most = Math.Max(most, Math.Abs(keys[i].R - was[i].R) + Math.Abs(keys[i].G - was[i].G) + Math.Abs(keys[i].B - was[i].B));
            }
            return most;
        }
        int calm = Jump(new Candle(), 60);
        Check($"Candle: very quiet, no key changes by more than {calm} of 765 in a frame; bright in the middle only", calm < 25 && Light(At("H")) > 250 && Light(At("Esc")) < 40 && Light(At("PgDn")) < 40);
        Jump(new Fireplace(), 1);
        double Row(double y) => Enumerable.Range(0, Keys.Count).Where(i => Keys.All[i].Y == y).Average(i => Light(keys[i]));
        Check($"Fireplace: embers glow at the bottom ({Row(5.25):0}) and the top stays dark ({Row(0):0})", Row(5.25) > 150 && Row(0) < 40);
        var fire = new Fireplace();
        int sparks = 0;
        for (int f = 0; f < 60 * 60; f++) { fire.Render(f / 60.0, keys); if (Enumerable.Range(0, Keys.Count).Any(i => Keys.All[i].Y < 2.5 && Light(keys[i]) > 250)) sparks++; }
        Check($"Fireplace: sparks are rare (seen above the embers {sparks / 36.0:0}% of the time)", sparks is > 100 and < 1800);

        var domino = new Dominoes();
        Check("Dominoes: the line passes every key once", Dominoes.Line.Order().SequenceEqual(Enumerable.Range(0, Keys.Count)));
        domino.Render(0, keys);
        Type(domino, .01, "G");
        Play(domino, .02, .2);
        Check("Dominoes: the neighbors fall first, on both sides", At("F") != domino.Colors[0] && At("H") != domino.Colors[0] && At("Esc") == domino.Colors[0] && At("Space") == domino.Colors[0]);
        bool esc = false, right = false;
        for (int f = 12; f < 180; f++) { domino.Render(f / 60.0, keys); esc |= At("Esc") != domino.Colors[0]; right |= At("Right") != domino.Colors[0]; }
        Play(domino, 3, 6);
        Check("Dominoes: the whole keyboard falls, then stands up again", esc && right && keys.All(c => c == domino.Colors[0]));

        var bubbles = new SoapBubbles();
        bubbles.Render(0, keys);
        Type(bubbles, .01, "G");
        Play(bubbles, .02, .2);
        int small = keys.Count(c => Light(c) > 150);
        Play(bubbles, .2, 1.3);
        int big = keys.Count(c => Light(c) > 150);
        Play(bubbles, 1.3, 3);
        Check($"Soap bubbles: one grows ({small} -> {big} keys) and bursts", big > small && small > 0 && keys.All(c => c == bubbles.Colors[0]));

        var magnet = new Magnet();
        magnet.Render(0, keys);
        var rest = keys.ToArray();
        double Around() => Enumerable.Range(0, Keys.Count).Where(i => Math.Abs(Keys.All[i].CenterX - Keys.All[K("H")].CenterX) < 2 && Math.Abs(Keys.All[i].CenterY - Keys.All[K("H")].CenterY) < 1.5).Average(i => Light(keys[i]));
        double loose = Around();
        Type(magnet, .01, "H");
        Play(magnet, .02, .8);
        double close = Around();
        Play(magnet, .8, 8);
        Check($"Magnet: lights gather around the key ({loose:0} -> {close:0}) and go back", close > loose * 1.4 && keys.Zip(rest).All(z => Math.Abs(Light(z.First) - Light(z.Second)) < 12));

        var day = new DateTime(2026, 12, 22, 23, 50, 0);
        var map = new TodaysMap { Now = () => day };
        map.Render(0, keys);
        for (int n = 0; n < 9; n++) map.KeyPressed(K("E"));
        map.KeyPressed(K("Q"));
        Play(map, .1, 4);
        Check($"Today's map: the key used most is the hottest (E {At("E")}, Q {At("Q")}, unused Z {At("Z")})", Light(At("E")) > Light(At("Q")) + 100 && Light(At("Q")) > Light(At("Z")) + 60 && At("Z") == map.Colors[3]);
        map.Render(0, keys); // another effect was chosen in between
        Play(map, 0, 4);
        Check("Today's map: choosing it again keeps the counts", Light(At("E")) > Light(At("Z")) + 200);
        day = day.AddHours(1);
        Play(map, 4, 10);
        Check("Today's map: a new day starts from nothing", keys.All(c => Math.Abs(Light(c) - Light(map.Colors[3])) < 4));

        var vowels = new Vowels();
        vowels.Render(0, keys);
        Type(vowels, .01, "A");
        Type(vowels, .02, "P");
        Type(vowels, .03, "5");
        Check($"Vowels and consonants: A {At("A")}, P {At("P")} and 5 {At("5")} have their own colors", At("A").R > 200 && At("A").B < 40 && At("P").B > 200 && At("P").R < 40 && Math.Abs(At("5").R - At("5").B) < 40 && At("5").R > 100);

        var eraser = new Eraser();
        eraser.Render(0, keys);
        double t = .01;
        foreach (var id in new[] { "S", "A", "L" }) { Type(eraser, t, id); t += .1; }
        Play(eraser, t, t += 1.5);
        Check("Eraser: typed keys stay lit", Light(At("S")) > 150 && Light(At("A")) > 150 && Light(At("L")) > 150);
        Type(eraser, t += .01, "Backspace");
        Play(eraser, t, t += 2);
        bool last = Light(At("L")) < 40 && Light(At("A")) > 150;
        Type(eraser, t += .01, "Backspace");
        Play(eraser, t, t += 2);
        Check("Eraser: Backspace puts out the last one, then the one before", last && Light(At("A")) < 40 && Light(At("S")) > 150);

        var blast = new ExplosiveEnter();
        blast.Render(0, keys);
        Type(blast, .01, "D");
        Play(blast, .02, .5);
        bool quiet = Light(At("Esc")) < 40 && Light(At("J")) < 40;
        Type(blast, .51, "Enter");
        var swept = new bool[Keys.Count];
        bool order = false;
        for (int f = 31; f < 150; f++)
        {
            blast.Render(f / 60.0, keys);
            for (int i = 0; i < keys.Length; i++) swept[i] |= Light(keys[i]) > 250;
            order |= swept[K("P")] && !swept[K("Q")];
        }
        Check($"Explosive Enter: other keys stay small, Enter sweeps {swept.Count(x => x)} of {Keys.Count} keys, starting near it", quiet && order && swept.All(x => x));

        var word = new WordTrail();
        word.Render(0, keys);
        Type(word, .01, "Q");
        Type(word, .1, "P");
        Play(word, .1, 1);
        Check("Word trail: a line joins the letters", new[] { "Q", "T", "Y", "P" }.All(id => Light(At(id)) > 250) && Light(At("G")) < 60 && At("Q") == word.Colors[0]);
        Type(word, 1.01, "Backspace");
        Play(word, 1.02, 2);
        Check("Word trail: Backspace takes back a letter", Light(At("Q")) > 250 && Light(At("Y")) < 40);
        Type(word, 2.01, "P");
        Play(word, 2.02, 2.5);
        Type(word, 2.51, "Space");
        Play(word, 2.52, 5);
        Check("Word trail: Space wipes it away", keys.All(c => Light(c) < Light(word.Colors[2]) + 6));
    }

    static void NewEffects()
    {
        var keys = new Rgb[Keys.Count];
        double Light(Rgb c) => c.R + c.G + c.B;
        double Row(double y) => Enumerable.Range(0, Keys.Count).Where(i => Keys.All[i].Y == y).Average(i => Light(keys[i]));

        var sun = new Sunrise();
        sun.Render(0, keys);
        Check($"Sunrise starts at dawn, lighter at the bottom ({Row(5.25):0}) than at the top ({Row(0):0})", Row(5.25) > Row(0) + 100);
        sun.Render(40, keys);
        Check("a minute in it is full day", keys.All(c => c == sun.Colors[2]));
        sun.Render(100, keys);
        Check("another minute and it is night again", keys.All(c => c == sun.Colors[0]));

        var ball = new BouncingBall();
        int most = 0, least = 99, visited = 0;
        var reached = new bool[Keys.Count];
        for (int f = 0; f < 30 * 30; f++)
        {
            ball.Render(f / 30.0, keys);
            int bright = keys.Count(c => Light(c) > Light(ball.Colors[1]) + .3 * (Light(ball.Colors[0]) - Light(ball.Colors[1])));
            (most, least) = (Math.Max(most, bright), Math.Min(least, bright));
            for (int i = 0; i < keys.Length; i++) reached[i] |= keys[i] == ball.Colors[0];
        }
        visited = reached.Count(r => r);
        Check($"the ball is always on the keyboard ({least}-{most} keys lit) and reaches {visited} of {Keys.Count} keys in 30 s", least >= 1 && most <= 12 && visited > 60);

        var clock = new Clock { Now = () => new DateTime(2026, 12, 19, 14, 5, 0) };
        var digits = Clock.Round(clock.Now(), out double length);
        var spelled = string.Concat(digits.Select(d => d.Digit + (d.Hour ? "h" : "m")));
        Check($"Clock spells 14:05 as {spelled}, every {length:0.0} s", spelled == "1h4h0m5m");
        string Lit(double t)
        {
            clock.Render(t, keys);
            return string.Concat(Enumerable.Range(0, 10).Where(d => keys[Keys.IndexOf(d.ToString())] == clock.Colors[0]).Select(d => d + "h"))
                 + string.Concat(Enumerable.Range(0, 10).Where(d => keys[Keys.IndexOf(d.ToString())] == clock.Colors[1]).Select(d => d + "m"));
        }
        var lit = digits.Select(d => Lit(d.At + .3)).ToArray();
        Check($"on the keyboard one digit at a time: {string.Join(" ", lit)}", string.Concat(lit) == spelled);
        Check("in the pause no digit is lit", Lit(length - .5) == "");
        clock.Now = () => new DateTime(2026, 12, 19, 9, 0, 0);
        Check("9:00 spells 9, 0, 0", string.Concat(Clock.Round(clock.Now(), out _).Select(d => d.Digit)) == "900");
        var zero = Keys.IndexOf("0");
        var digitsOf900 = Clock.Round(clock.Now(), out _);
        clock.Render((digitsOf900[1].At + Clock.On + digitsOf900[2].At) / 2, keys);
        Check("the same digit twice is seen twice: dark between the two zeros", keys[zero] != clock.Colors[1]);

        var waves = new ColorWaves();
        waves.Render(0, keys);
        var first = keys[0];
        waves.KeyPressed(Keys.IndexOf("Esc"));
        waves.Render(.1, keys);
        waves.Render(.3, keys);
        var near = keys[Keys.IndexOf("1")];
        bool farUnchanged = keys[Keys.IndexOf("Right")] == first;
        waves.Render(2, keys);
        Check("Color waves: the new color starts at the key and spreads", near != first && farUnchanged && keys.All(c => c == keys[0]) && keys[0] != first);

        var rain = new Gravity();
        rain.Render(0, keys);
        int f2 = Keys.IndexOf("F2"), alt = Keys.IndexOf("LAlt"), s = Keys.IndexOf("S");
        rain.KeyPressed(f2);
        double top = 0, middle = 0;
        for (int f = 1; f <= 30; f++)
        {
            rain.Render(f / 30.0, keys);
            if (f == 2) top = Light(keys[f2]);
            middle = Math.Max(middle, Light(keys[s]));
        }
        double gathered = Light(keys[alt]), dark = Light(rain.Colors[2]);
        for (int f = 31; f <= 30 * 12; f++) rain.Render(f / 30.0, keys);
        Check($"Gravity: the drop lights F2 ({top:0}), falls past S ({middle:0}), gathers on Alt ({gathered:0}) and melts ({Light(keys[alt]):0})",
            top > 300 && middle > dark + 200 && gathered > dark + 60 && Light(keys[alt]) < gathered / 2);
    }

    // ---- Weather

    static readonly List<string> asked = new();
    static string forecast = """{"current":{"weather_code":63,"is_day":1,"temperature_2m":4.6,"wind_speed_10m":12.5}}""";
    static bool offline;

    static Task<string> FakeOpenMeteo(string url)
    {
        lock (asked) asked.Add(url);
        if (offline) throw new System.Net.Http.HttpRequestException("offline");
        if (url.StartsWith("https://geocoding-api.open-meteo.com/v1/search?"))
            return Task.FromResult(url.Contains("name=Nowhere") ? "{}" : """
                {"results":[{"name":"Chișinău","latitude":47.00556,"longitude":28.8575,"country":"Moldova","admin1":"Chișinău Municipality"},
                            {"name":"Chișinău","latitude":46.3,"longitude":29.1,"country":"Moldova","admin1":"Ștefan Vodă"}]}
                """);
        if (url.StartsWith("https://api.open-meteo.com/v1/forecast?")) return Task.FromResult(forecast);
        throw new System.Net.Http.HttpRequestException("not Open-Meteo: " + url);
    }

    static int Asked() { lock (asked) return asked.Count; }

    static void WeatherTests()
    {
        Check("weather codes: 0 clear, 2 partly cloudy, 3 cloudy, 45 fog, 53 drizzle, 65 heavy rain, 71 light snow, 95 storm",
            WeatherSource.FromCode(0) == (Sky.Clear, 0) && WeatherSource.FromCode(2).Item1 == Sky.PartlyCloudy && WeatherSource.FromCode(3).Item1 == Sky.Cloudy
            && WeatherSource.FromCode(45).Item1 == Sky.Fog && WeatherSource.FromCode(53) == (Sky.Drizzle, .6) && WeatherSource.FromCode(65) == (Sky.Rain, 1)
            && WeatherSource.FromCode(71) == (Sky.Snow, .3) && WeatherSource.FromCode(95).Item1 == Sky.Storm && WeatherSource.FromCode(12345).Item1 == Sky.Cloudy);

        var found = WeatherSource.Search("Chisinau").Result;
        Check($"a city search lists every match with its region ({string.Join(" | ", found.Select(f => f.Name))})",
            found.Count == 2 && found[0].Name == "Chișinău, Chișinău Municipality, Moldova" && found[1].Name == "Chișinău, Ștefan Vodă, Moldova" && found[0].Latitude == 47.00556);
        Check("an unknown city finds nothing", WeatherSource.Search("Nowhere").Result.Count == 0);

        var source = new WeatherSource();
        int before = Asked();
        Check("without a city nothing is asked", source.Latest() == null && Asked() == before);
        source.Place = found[0];
        source.Latest();
        for (int i = 0; i < 50 && source.Known == null; i++) Thread.Sleep(20);
        string url;
        lock (asked) url = asked[^1];
        Check($"the weather is fetched once with the coordinates only ({url})", source.Known is { Sky: Sky.Rain, Strength: .6, Day: true } && Asked() == before + 1
            && url == "https://api.open-meteo.com/v1/forecast?latitude=47.0056&longitude=28.8575&current=weather_code,is_day,temperature_2m,wind_speed_10m");
        for (int i = 0; i < 20; i++) source.Latest();
        Thread.Sleep(100);
        Check("and not again for the next 15 minutes", Asked() == before + 1);
        Check($"in words: {source.Known!.Describe()}", source.Known.Describe() == "Rain, 5 °C");
        Lang.Current.Romanian = true;
        Check($"and in Romanian: {source.Known!.Describe()}", source.Known.Describe() == "Ploaie, 5 °C" && (source.Known with { Strength = .3 }).Describe() == "Ploaie slabă, 5 °C");
        Lang.Current.Romanian = false;

        var lost = new WeatherSource();
        offline = true;
        lost.Place = found[1];
        lost.Latest();
        for (int i = 0; i < 50 && lost.Problem == null; i++) Thread.Sleep(20);
        int tries = Asked();
        lost.Latest();
        Thread.Sleep(100);
        offline = false;
        Check("without internet it says so and waits before trying again", lost.Problem != null && lost.Known == null && Asked() == tries);

        var keys = new Rgb[Keys.Count];
        double Light(Rgb c) => c.R + c.G + c.B;
        (double Mean, double Brightest, double Spread, int Changed) Watch(Weather e, double seconds)
        {
            double mean = 0, brightest = 0, spread = 0;
            int changed = 0, frames = (int)(seconds * 30);
            var was = new Rgb[Keys.Count];
            for (int f = 0; f < frames; f++)
            {
                keys.CopyTo(was, 0);
                e.Render(f / 30.0, keys);
                double m = keys.Average(Light);
                mean += m / frames;
                brightest = Math.Max(brightest, m);
                spread += Math.Sqrt(keys.Average(k => (Light(k) - m) * (Light(k) - m))) / frames;
                if (f > 0 && !keys.SequenceEqual(was)) changed++;
            }
            return (mean, brightest, spread, changed);
        }
        Weather With(Sky sky, bool day, double strength = .6) => new() { Look = () => new WeatherNow(sky, strength, day, 10, 15, DateTime.UtcNow) };

        var sunny = With(Sky.Clear, true);
        sunny.Render(0, keys);
        Rgb f12 = keys[Keys.IndexOf("F12")], ctrl = keys[Keys.IndexOf("LCtrl")];
        Check($"a clear day is blue with the sun in the top right corner (F12 {f12}, Ctrl {ctrl})", f12.R > 200 && f12.G > 150 && ctrl.B > 200 && ctrl.R < 150);
        var night = Watch(With(Sky.Clear, false), 4);
        Check($"a clear night is dark with twinkling stars (mean {night.Mean:0}, spread {night.Spread:0})", night.Mean < 140 && night.Spread > 60 && night.Changed > 100);
        var rain = Watch(With(Sky.Rain, true), 6);
        var cloudy = Watch(With(Sky.Cloudy, true), 6);
        Check($"rain falls over a grey sky ({rain.Changed} of 179 frames change; spread {rain.Spread:0})", rain.Changed > 170 && rain.Spread > 40);
        var heavy = Watch(With(Sky.Rain, true, 1), 6);
        var light = Watch(With(Sky.Rain, true, .3), 6);
        Check($"heavy rain has more drops than light rain ({heavy.Spread:0} vs {light.Spread:0})", heavy.Spread > light.Spread);
        Check($"clouds drift (cloudy: {cloudy.Changed} of 179 frames change)", cloudy.Changed > 150 && cloudy.Spread > 15);
        var snow = With(Sky.Snow, false);
        int white = 0;
        for (int f = 0; f < 180; f++) { snow.Render(f / 30.0, keys); white = Math.Max(white, keys.Count(k => k.R > 200 && k.G > 200 && k.B > 200)); }
        Check($"snow falls in white flakes ({white} keys at once)", white >= 4);
        var fog = Watch(With(Sky.Fog, true), 6);
        Check($"fog is pale and soft (mean {fog.Mean:0}, spread {fog.Spread:0})", fog.Mean > 380 && fog.Spread < 40);
        var storm = Watch(With(Sky.Storm, false), 15);
        Check($"a thunderstorm is dark, with lightning (mean {storm.Mean:0}, brightest {storm.Brightest:0})", storm.Mean < 150 && storm.Brightest > 350);
        var waiting = Watch(new Weather { Look = () => null }, 4);
        Check($"without weather it breathes slowly in blue (brightest {waiting.Brightest:0}, mean {waiting.Mean:0})", waiting.Changed > 100 && waiting.Brightest - waiting.Mean > 15);

        WeatherNow now = new(Sky.Clear, 0, true, 10, 15, DateTime.UtcNow);
        var turning = new Weather { Look = () => now };
        turning.Render(0, keys);
        int jump = 0;
        for (int f = 1; f < 150; f++)
        {
            if (f == 30) now = now with { Sky = Sky.Rain };
            var was = keys.ToArray();
            turning.Render(f / 30.0, keys);
            if (f > 30 && f < 34) for (int i = 0; i < keys.Length; i++) jump = Math.Max(jump, (int)Math.Abs(Light(keys[i]) - Light(was[i])));
        }
        Check($"a change of weather glides in (at most {jump} of 765 in a frame) and settles ({keys.Average(Light):0})", jump < 60 && keys.Average(Light) < 300);
    }

    static void WeatherPage(Window w, ListBox effects, string folder)
    {
        var weather = effects.Items.Cast<KeyEffect>().Single(e => e is Weather);
        effects.SelectedItem = weather;
        Go(w, "Effect");
        Pump(.2);
        var row = (FrameworkElement)w.FindName("WeatherRow");
        var city = (TextBox)w.FindName("CityBox");
        var status = (TextBlock)w.FindName("WeatherStatus");
        Check("the Weather page asks for the city", row.IsVisible && city.Text == "" && status.Text.StartsWith("Type your city"));
        Shot(w, "weather-empty");

        city.Text = "Nowhere";
        ((Button)w.FindName("FindCityButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.3);
        Pump(1.2); // the status line is refreshed every second and must not wipe it away
        Check($"a city that does not exist is said so ({status.Text})", status.Text.StartsWith("No city called") && WeatherSource.Shared.Place == null);

        city.Text = "Chisinau";
        city.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(city), 0, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
        Pump(1.2);
        var choices = All<RadioButton>((DependencyObject)w.FindName("PlaceChoices")).ToList();
        Check($"Enter finds the city and the weather follows ({status.Text})", city.Text == "Chișinău, Chișinău Municipality, Moldova" && choices.Count == 2 && choices[0].IsChecked == true
            && status.Text.StartsWith("Chișinău, Chișinău Municipality, Moldova: Rain, 5 °C. Updated at ") && status.Text.EndsWith("Not the right one? Pick another:"));
        Shot(w, "weather");
        choices[1].IsChecked = true;
        Pump(1.2);
        ((MainWindow)w).GetType().GetMethod("SaveNow", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
        Check("picking another city keeps it", WeatherSource.Shared.Place?.Latitude == 46.3 && city.Text == "Chișinău, Ștefan Vodă, Moldova"
            && new Store(folder).LoadSettings().WeatherPlace == WeatherSource.Shared.Place);
        Go(w, "Effects");
    }

    static void Sheet()
    {
        const double s = 15, cell = Keys_ * s + 14, row = 6.25 * s + 14;
        var all = WithTestScreen(KeyEffect.CreateAll());
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, 8 * cell + 120, all.Length * row));
            for (int e = 0; e < all.Length; e++)
            {
                dc.DrawText(new FormattedText(all[e].Name, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 13, Brushes.White, 1), new Point(4, e * row + 36));
                var keys = new Rgb[Keys.Count];
                for (int f = 0; f < 60 + 8 * 9; f++)
                {
                    if (f % 11 == 0) (all[e] as IKeyReactive)?.KeyPressed(Keys.IndexOf("ASDFGHJKL"[f / 11 % 9].ToString()));
                    all[e].Render(f / 30.0, keys);
                    if (f < 60 || (f - 60) % 9 != 0) continue;
                    for (int i = 0; i < keys.Length; i++)
                    {
                        var k = Keys.All[i];
                        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(keys[i].R, keys[i].G, keys[i].B)), null,
                            new Rect(120 + (f - 60) / 9 * cell + k.X * s, e * row + k.Y * s, k.W * s - 1.5, s - 1.5));
                    }
                }
            }
        }
        var bitmap = new RenderTargetBitmap((int)(8 * cell + 120), (int)(all.Length * row), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, "sheet.png"));
        png.Save(file);
    }

    const double Keys_ = 16;

    /// <summary>A GIF made here: left red and right blue, then green, then blue; each 30 by 10 pixels, wider than the keyboard.</summary>
    static string TestGif(string folder)
    {
        var encoder = new GifBitmapEncoder();
        foreach (var paint in new Func<int, Color>[] { x => x < 15 ? Colors.Red : Colors.Blue, _ => Colors.Lime, _ => Colors.Blue })
        {
            var pixels = new byte[30 * 10 * 4];
            for (int y = 0; y < 10; y++)
                for (int x = 0; x < 30; x++) { var c = paint(x); int at = (y * 30 + x) * 4; (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = (c.B, c.G, c.R, 255); }
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(30, 10, 96, 96, PixelFormats.Bgra32, null, pixels, 30 * 4)));
        }
        var path = Path.Combine(Directory.CreateDirectory(folder).FullName, "Three colours.gif");
        using (var file = File.Create(path)) encoder.Save(file);
        return path;
    }

    static void Media(string data)
    {
        var gif = TestGif(Path.Combine(data, "media"));
        var a = MediaImport.Load(gif);
        Rgb Key(int frame, string id) => a.Frame(frame)[Keys.IndexOf(id)];
        Check($"a GIF becomes an animation named after the file ({a.FrameCount} frames of {a.FrameMs} ms)", a.Name == "Three colours" && a.FrameCount == 3 && a.FrameMs == 100);
        Check("its colours land on the right keys", Key(0, "A") == new Rgb(255, 0, 0) && Key(0, "Enter") == new Rgb(0, 0, 255) && Key(1, "G") == new Rgb(0, 255, 0) && Key(2, "Esc") == new Rgb(0, 0, 255));
        Check("GIFs and videos are recognised by their ending", MediaImport.Handles("x.GIF") && MediaImport.Handles("a.mp4") && MediaImport.Handles("b.mkv") && !MediaImport.Handles("c.json"));

        var fake = Path.Combine(data, "media", "not a video.mp4");
        File.WriteAllText(fake, "hello");
        try { MediaImport.Load(fake); Check("a file that is not a video is refused", false); }
        catch (InvalidDataException e) { Check($"a file that is not a video is refused: {e.Message}", true); }

        // A real video, when one is given: left half red and right half blue for two seconds, then all green
        if (Environment.GetEnvironmentVariable("AULA_TEST_VIDEO") is { } video && File.Exists(video))
        {
            var v = MediaImport.Load(video);
            Rgb At(double seconds, string id) => v.Frame(Math.Min(v.FrameCount - 1, (int)(seconds * 1000 / v.FrameMs)))[Keys.IndexOf(id)];
            Check($"a video becomes an animation ({v.FrameCount} frames of {v.FrameMs} ms)", v.Smooth && v.FrameCount > 10
                && At(.5, "A").R > 240 && At(.5, "Enter").B > 240 && At(3, "A").G > 220 && At(3, "A").R < 20);
        }
    }

    static void Files(string data)
    {
        var documents = Directory.CreateDirectory(Path.Combine(data, "documents")).FullName;
        var earlier = new Store(Path.Combine(documents, "Aula F75 Studio"));
        earlier.Save(new Animation { Name = "Kept" });
        File.WriteAllText(Path.Combine(documents, "Aula F75 Studio", "setari.config"), "{\"Language\":\"ro\"}");
        EarlierName.MoveFiles(documents);
        EarlierName.MoveFiles(documents);
        var carried = new Store(Path.Combine(documents, "PrismKeys"));
        Check("animations and settings from the earlier name carry over", carried.LoadAll(out _).Single().Name == "Kept" && carried.LoadSettings().Language == "ro"
            && !Directory.Exists(Path.Combine(documents, "Aula F75 Studio")));
        var store = new Store(Path.Combine(data, "files"));
        var a = new Animation { Name = "Test: ăîșț / *", FrameMs = 90, Smooth = true };
        var frame = new Rgb[Keys.Count];
        frame[Keys.IndexOf("\\")] = new(1, 2, 3);
        frame[Keys.IndexOf("Space")] = new(255, 0, 128);
        a.Insert(1, frame);
        store.Save(a);
        var b = store.LoadAll(out var bad).Single();
        Check("saved animation reads back the same", bad.Count == 0 && b.Name == a.Name && b.FrameMs == 90 && b.Smooth && b.FrameCount == 2 && b.Frame(1).SequenceEqual(frame));
        var first = b.Path;
        b.Name = "Alt nume";
        store.Save(b);
        Check("renaming moves the file", !File.Exists(first) && File.Exists(b.Path));
        var twin = store.Import(b.Path!);
        Check("import keeps both files", twin.Path != b.Path && File.Exists(twin.Path) && File.Exists(b.Path));
        foreach (var (what, text) in new[] { ("not json", "hello"), ("no frames", "{\"name\":\"x\"}"), ("empty", ""), ("null", "null"), ("wrong type", "{\"frames\":[{\"A\":5}]}") })
        {
            var file = Path.Combine(data, "files", "bad.json");
            File.WriteAllText(file, text);
            try { store.LoadAll(out bad); Check($"broken file is reported, not fatal: {what}", bad.SequenceEqual(new[] { "bad.json" })); }
            catch (Exception e) { Check($"broken file is reported, not fatal: {what} ({e.GetType().Name})", false); }
            File.Delete(file);
        }
        var odd = Animation.FromJson("{\"frameMs\":-5,\"frames\":[{\"Nope\":\"#FF0000\",\"A\":\"red\",\"b\":\"#00ff00\"}]}");
        Check("a null frame becomes an empty one", Animation.FromJson("{\"frames\":[null]}").Frame(0).All(c => c.IsBlack));
        Check("unknown keys and colours are skipped", odd.FrameMs == Animation.MinFrameMs && odd.Frame(0).Count(c => !c.IsBlack) == 1 && odd.Frame(0)[Keys.IndexOf("B")] == new Rgb(0, 255, 0));
    }

    static void Startup()
    {
        Autostart.Root = @"Software\PrismKeys.Tests"; // never the real Run key
        try
        {
            Check("starting with Windows is off at first", !Autostart.IsOn);
            Autostart.Set(true);
            using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Autostart.Root + @"\Run"))
                Check("the entry points at this program, quoted, with --startup",
                    (string?)run!.GetValue("PrismKeys") == $"\"{Environment.ProcessPath}\" --startup" && Autostart.IsOn);
            using (var approved = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Autostart.Root + @"\Explorer\StartupApproved\Run"))
            {
                approved.SetValue("PrismKeys", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                Check("disabled in Task Manager counts as off", !Autostart.IsOn);
                approved.SetValue("PrismKeys", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                Check("enabled in Task Manager counts as on", Autostart.IsOn);
                approved.SetValue("PrismKeys", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            }
            Autostart.Set(true);
            Check("switching it on again in the app works", Autostart.IsOn);
            Autostart.Set(false);
            Check("switching it off removes it", !Autostart.IsOn);

            const string earlier = "Aula F75 Studio";
            using var entries = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Autostart.Root + @"\Run");
            EarlierName.MoveAutostart();
            Check("no earlier entry: starting with Windows stays off", !Autostart.IsOn);
            entries.SetValue(earlier, "old");
            EarlierName.MoveAutostart();
            Check("an earlier entry is replaced by the new one", Autostart.IsOn && entries.GetValue(earlier) == null);
            Autostart.Set(false);
            entries.SetValue(earlier, "old");
            using (var approved = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Autostart.Root + @"\Explorer\StartupApproved\Run")) approved.SetValue(earlier, new byte[] { 3, 0 });
            EarlierName.MoveAutostart();
            Check("an earlier entry disabled in Task Manager stays off", !Autostart.IsOn && entries.GetValue(earlier) == null);
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(Autostart.Root, false); }
    }

    static void Window(string data)
    {
        var folder = Path.Combine(data, "window");
        var w = new MainWindow(new Store(folder)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
        w.Show();
        var effects = (ListBox)w.FindName("EffectList");
        WithTestScreen(effects.Items.Cast<KeyEffect>().ToArray());
        Check("the window opens on Effects, as cards", PageOf(w) == "Effects" && ((FrameworkElement)w.FindName("EffectsPage")).IsVisible
            && effects.ItemContainerStyle != null && new Settings().EffectView == "cards");
        Shot(w, "effects");
        Pages(w, effects);
        WeatherPage(w, effects, folder);
        Go(w, "Effect");
        foreach (KeyEffect e in effects.Items)
        {
            effects.SelectedItem = e;
            for (int i = 0; i < 4; i++) { (e as IKeyReactive)?.KeyPressed(Keys.IndexOf("GKQ/"[i].ToString())); Pump(.2); }
            Pump(e.Id == "christmas" ? 1.2 : .2);
            Shot(w, "effect-" + e.Id);
        }

        Go(w, "Effects");
        effects.ScrollIntoView(effects.Items.Cast<KeyEffect>().Last());
        Pump(.2);
        Shot(w, "list-end");
        var headings = effects.Items.Groups!.Cast<System.Windows.Data.CollectionViewGroup>().ToList();
        Check("effects are listed in two groups, in order", headings.Count == 2 && headings[1].Items.All(e => e is IKeyReactive) && !headings[0].Items.Any(e => e is IKeyReactive)
            && headings.SelectMany(h => h.Items).Cast<KeyEffect>().Select(e => e.Id).SequenceEqual(KeyEffect.CreateAll().Select(e => e.Id)));
        TypingLeavesTheEffectAlone(w, effects);
        Languages(w, effects, folder);
        Favorites(w, effects, folder);
        ((RadioButton)w.FindName("EffectListButton")).IsChecked = true;
        Pump(.2);
        Call(w, "SaveNow");
        Check("the list view lays effects one under another, and is saved", effects.ItemContainerStyle == null && new Store(folder).LoadSettings().EffectView == "list"
            && ((RadioButton)w.FindName("MineListButton")).IsChecked == true);
        Shot(w, "effects-list");
        Reorder(w, effects, folder);
        ((RadioButton)w.FindName("EffectTilesButton")).IsChecked = true;
        Pump(.2);
        Sorting(w, effects, folder);

        var brightness = (Slider)w.FindName("BrightnessSlider");
        var lights = (Player)typeof(MainWindow).GetField("player", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        brightness.Value = 55;
        Call(w, "StepBrightness", -10);
        Pump(.2);
        var seen = new Rgb[Keys.Count];
        lights.CopyShown(seen);
        Check($"Ctrl+Alt+Down goes to the ten below and shows it on keys 1 to 0 ({brightness.Value}%)", brightness.Value == 50 && lights.Brightness == .5f
            && seen[Keys.IndexOf("5")] == LevelBar.Brightness && seen[Keys.IndexOf("6")] == Rgb.Black);
        for (int i = 0; i < 8; i++) Call(w, "StepBrightness", 10);
        Check("and Ctrl+Alt+Up stops at 100%", brightness.Value == 100);
        Call(w, "SetBrightnessKeys", true);
        bool got = (bool)typeof(MainWindow).GetField("brightnessKeys", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        bool installedRuns = Process.GetProcessesByName("PrismKeys").Length > 0; // the installed app may hold the keys meanwhile
        Call(w, "ShowSettings");
        Check(installedRuns ? $"Ctrl+Alt+Up and Down: {(got ? "given to the app" : "held by the PrismKeys already running, and the settings say so")}" : "Windows gives the app Ctrl+Alt+Up and Down",
            got || installedRuns && ((TextBlock)w.FindName("BrightnessKeysNote")).Text.StartsWith("Another program"));
        Call(w, "SetBrightnessKeys", false);
        Call(w, "ShowSettings");
        var volumeBox = (CheckBox)w.FindName("ShowVolumeBox");
        volumeBox.IsChecked = false;
        Check("the volume on the keys can be turned off", !lights.ShowVolume);
        volumeBox.IsChecked = true;
        var keysBox = (CheckBox)w.FindName("BrightnessKeysBox");
        keysBox.IsChecked = false;
        Check("the brightness keys can be turned off", ((TextBlock)w.FindName("BrightnessKeysNote")).Text == "Off.");
        keysBox.IsChecked = true;
        Call(w, "SaveNow");
        var stored = new Store(folder).LoadSettings();
        Check("both are saved, and on by default", stored.ShowVolume && stored.BrightnessKeys && new Settings().ShowVolume && new Settings().BrightnessKeys);
        brightness.Value = 0;
        var player = (Player)typeof(MainWindow).GetField("player", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        Check("brightness goes down to 0%", brightness.Value == 0 && player.Brightness == 0 && ((TextBlock)w.FindName("BrightnessText")).Text == "0%");
        Call(w, "SaveNow");
        var reopened = new MainWindow(new Store(folder)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, ShowActivated = false, ShowInTaskbar = false };
        Check("0% is kept after reopening", ((Slider)reopened.FindName("BrightnessSlider")).Value == 0);
        reopened.Close();
        brightness.Value = 100;

        Go(w, "Settings");
        Check("Settings is a page of its own", ((FrameworkElement)w.FindName("SettingsPanel")).IsVisible && ((RadioButton)w.FindName("NavSettings")).IsChecked == true);
        Shot(w, "settings");

        var board = (KeyboardView)w.FindName("Board");
        Check("clicking a key's centre finds that key", Enumerable.Range(0, Keys.Count).All(i => board.KeyAt(board.PointOf(i)) == i));
        Check("clicking outside finds nothing", board.KeyAt(new Point(1, 1)) == -1);

        Go(w, "Create");
        Check("Create effect without an animation offers to make one", ((FrameworkElement)w.FindName("CreateStart")).IsVisible && !((FrameworkElement)w.FindName("StagePage")).IsVisible);
        Shot(w, "create");
        Go(w, "Mine");
        Shot(w, "mine-empty");
        Click(w, "New animation");
        Check("a new animation opens in Create effect", PageOf(w) == "Create" && ((FrameworkElement)w.FindName("NameRow")).IsVisible);
        var list = (ListBox)w.FindName("AnimationList");
        var a = (Animation)list.SelectedItem;
        var timeline = (ListBox)w.FindName("Timeline");
        Check("a new animation has one empty frame", a.FrameCount == 1 && timeline.Items.Count == 1);
        Check("a new animation is ready to be named", System.Windows.Input.FocusManager.GetFocusedElement(w) is TextBox);
        ((UIElement)board).RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseDownEvent });
        board.ReleaseMouseCapture();
        Check("clicking the board leaves the name box", System.Windows.Input.FocusManager.GetFocusedElement(w) == board);
        Call(w, "SetPaint", new Rgb(0, 200, 255));
        foreach (var id in "QWERTY") { Call(w, "PushUndo"); Call(w, "KeyTouched", Keys.IndexOf(id.ToString()), false); }
        Click(w, "Duplicate frame");
        Call(w, "PushUndo"); Call(w, "KeyTouched", Keys.IndexOf("Q"), true);
        Check("frames are independent", a.FrameCount == 2 && !a.Frame(0)[Keys.IndexOf("Q")].IsBlack && a.Frame(1)[Keys.IndexOf("Q")].IsBlack);
        Pump(2.6); // the brightness shown on the number keys has faded by now
        Shot(w, "editor");
        Call(w, "Undo", null, null);
        Check("undo brings the key back", !a.Frame(1)[Keys.IndexOf("Q")].IsBlack);
        Click(w, "New frame");
        Click(w, "Fill all");
        Check("fill colours every key", a.FrameCount == 3 && a.Frame(2).All(c => c == new Rgb(0, 200, 255)));
        Click(w, "←");
        Check("moving a frame left", a.Frame(1).All(c => !c.IsBlack) && timeline.SelectedIndex == 1);
        Click(w, "Play");
        Check("play shows frames in turn", a.HeldFrame == null);
        Pump(.3);
        Click(w, "Pause");
        for (int i = 0; i < 12; i++) Click(w, "Duplicate frame");
        Pump(.2);
        var last = (ListBoxItem)timeline.SelectedItem;
        Check("the selected frame is fully visible", last.TransformToAncestor(timeline).Transform(new Point(last.ActualWidth, 0)).X <= timeline.ActualWidth + 1);
        Go(w, "Mine");
        list.UpdateLayout();
        Check("My effects shows the animation, with its frame count", Texts(list).Contains(a.Name) && Texts(list).Contains($"{a.FrameCount} frames"));
        Shot(w, "mine");
        All<Button>(list).First(b => b.DataContext == a && AutomationProperties.GetName(b) == "Edit").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Check("Edit opens it in Create effect", PageOf(w) == "Create" && list.SelectedItem == a);
        Shot(w, "editor-many");
        Language(w, "Romanian");
        Check("the editor follows the language and keeps the animation", list.SelectedItem == a && Buttons(w).Contains("Cadru nou") && Buttons(w).Contains("Redă")
            && !Buttons(w).Contains("New frame") && ((TextBox)w.FindName("NameBox")).Text == a.Name);
        w.Width = w.MinWidth; w.Height = w.MinHeight;
        Pump(.3);
        Shot(w, "editor-small-ro");
        Language(w, "English");
        w.Width = w.MinWidth; w.Height = w.MinHeight;
        Pump(.3);
        Shot(w, "editor-small");
        for (int i = 0; i < 40; i++) if (a.FrameCount > 1) Click(w, "Delete frame");
        Check("the last frame cannot be deleted", a.FrameCount == 1);
        ((TextBox)w.FindName("NameBox")).Text = "Animația mea";
        Call(w, "CommitName");
        w.Close();

        var again = new MainWindow(new Store(folder)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -6000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
        again.Show();
        var kept = ((ListBox)again.FindName("AnimationList")).SelectedItem as Animation;
        var order = ((ListBox)again.FindName("EffectList")).Items.Cast<KeyEffect>().Select(e => e.Id).ToList();
        Check("reopening keeps the order the effects were dragged into", order.IndexOf("fire") == order.IndexOf("christmas") - 1 && order.Count == KeyEffect.CreateAll().Length);
        Check("reopening keeps the favorites, in their place", ((ListBox)again.FindName("EffectList")).Items.Cast<KeyEffect>().Where(e => e.Favorite).Select(e => e.Id).SequenceEqual(new[] { "snow" })
            && ((ListBox)again.FindName("EffectList")).Items[0] is KeyEffect { Id: "fire" });
        Check("a fresh copy of the settings keeps the language", new Store(folder).LoadSettings().Language == "en");
        var importing = (ListBox)again.FindName("AnimationList");
        int before = importing.Items.Count;
        Call(again, "ImportMedia", TestGif(Path.Combine(data, "media2")));
        for (int i = 0; i < 50 && importing.Items.Count == before; i++) Pump(.1);
        Check("Import… takes a GIF, saves it and shows it", importing.Items.Count == before + 1 && importing.SelectedItem is Animation { Name: "Three colours", FrameCount: 3 }
            && File.Exists(Path.Combine(folder, "Three colours.json")) && ((Button)again.FindName("ImportButton")).IsEnabled);
        var bad = Path.Combine(data, "media2", "broken.gif");
        File.WriteAllText(bad, "not a picture");
        Call(again, "ImportMedia", bad);
        for (int i = 0; i < 30 && !((Button)again.FindName("ImportButton")).IsEnabled; i++) Pump(.1);
        Pump(.2);
        Check($"a broken GIF is reported, not fatal ({((TextBlock)again.FindName("StatusText")).Text})", importing.Items.Count == before + 1 && ((TextBlock)again.FindName("StatusText")).Text.StartsWith("Could not import"));
        // Deleting goes back to what played before; these animations have no file, so nothing goes to the Recycle Bin
        var effectList = (ListBox)again.FindName("EffectList");
        var snake = effectList.Items.OfType<KeyEffect>().First(x => x.Id == "snake");
        effectList.SelectedItem = snake;
        var temp1 = new Animation { Name = "Temp 1" };
        Call(again, "AddToList", temp1);
        Call(again, "Delete", temp1);
        Check("deleting a new animation goes back to the effect before it", effectList.SelectedItem == snake && importing.SelectedItem == null && !importing.Items.Contains(temp1));
        importing.SelectedItem = kept;
        var temp2 = new Animation { Name = "Temp 2" };
        var temp3 = new Animation { Name = "Temp 3" };
        Call(again, "AddToList", temp2);
        Call(again, "AddToList", temp3);
        Call(again, "Delete", temp3);
        bool second = importing.SelectedItem == temp2;
        Call(again, "Delete", temp2);
        Check("and deleting one after another goes further back, to an animation too", second && importing.SelectedItem == kept && effectList.SelectedItem == null);
        importing.SelectedItem = kept;
        Pump(.1);
        Check("reopening restores the last animation", kept?.Name == "Animația mea" && File.Exists(Path.Combine(folder, "Animația mea.json")));
        again.Close();
    }

    /// <summary>The four places, search, filters, cards and their moving pictures.</summary>
    static void Pages(Window w, ListBox effects)
    {
        List<KeyEffect> Listed() => effects.Items.Cast<KeyEffect>().ToList();
        var search = (TextBox)w.FindName("SearchBox");
        var none = (FrameworkElement)w.FindName("NoEffects");

        foreach (var (nav, page) in new[] { ("NavMine", "MinePage"), ("NavCreate", "CreateStart"), ("NavSettings", "SettingsPage"), ("NavEffects", "EffectsPage") })
        {
            ((RadioButton)w.FindName(nav)).IsChecked = true;
            Pump(.1);
            var shown = new[] { "EffectsPage", "MinePage", "CreateStart", "SettingsPage", "StagePage" }.Where(n => ((FrameworkElement)w.FindName(n)).IsVisible).ToList();
            Check($"{nav} shows {page} alone", shown.SequenceEqual(new[] { page }));
        }

        search.Text = "wave";
        Pump(.1);
        Check($"search finds by name ({string.Join(", ", Listed().Select(e => e.Name))})", Listed().Count >= 3 && Listed().All(e => e.Name.Contains("wave", StringComparison.OrdinalIgnoreCase)) && !none.IsVisible);
        search.Text = "SNOW";
        Pump(.1);
        Check("search ignores capitals", Listed().Select(e => e.Id).SequenceEqual(new[] { "snow" }));
        search.Text = "zzz";
        Pump(.1);
        Check("nothing found says so", Listed().Count == 0 && none.IsVisible);
        Shot(w, "effects-none");
        search.Text = "";
        Pump(.1);
        Check("clearing the search shows them all again, still playing the same", Listed().Count == KeyEffect.CreateAll().Length && effects.SelectedItem != null && !none.IsVisible);

        var playing = effects.SelectedItem;
        ((RadioButton)w.FindName("KindKeys")).IsChecked = true;
        Pump(.1);
        Check("the filter can show only effects that react to keys", Listed().Count > 5 && Listed().All(e => e is IKeyReactive));
        ((RadioButton)w.FindName("KindSelf")).IsChecked = true;
        Pump(.1);
        Check("or only those that play by themselves", Listed().Count > 5 && Listed().All(e => e is not IKeyReactive));
        var favorites = (ToggleButton)w.FindName("FavoritesOnly");
        favorites.IsChecked = true;
        favorites.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Check("Favorites alone, with none chosen yet, shows none", Listed().Count == 0 && none.IsVisible);
        favorites.IsChecked = false;
        favorites.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        ((RadioButton)w.FindName("KindAll")).IsChecked = true;
        Pump(.1);
        Check("after the filters the playing effect is still chosen", effects.SelectedItem == playing && Listed().Count == KeyEffect.CreateAll().Length);

        // cards: two to a row, each with a still, and the one under the mouse moves
        ScrollTop(effects);
        var tiles = Listed().Take(3).Select(e => (ListBoxItem)effects.ItemContainerGenerator.ContainerFromItem(e)).ToList();
        Point At(ListBoxItem t) => t.TranslatePoint(new Point(), effects);
        Check("cards are two to a row", Math.Abs(At(tiles[0]).Y - At(tiles[1]).Y) < 1 && At(tiles[1]).X > At(tiles[0]).X + 100 && At(tiles[2]).Y > At(tiles[0]).Y + 100);
        var previews = (Previews)typeof(MainWindow).GetField("previews", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        var dark = KeyEffect.CreateAll().Where(e => previews.Still(e).All(c => c.IsBlack)).Select(e => e.Id).ToList();
        Check($"every effect has a lit still ({string.Join(", ", dark)})", dark.Count == 0);
        Rgb[] Drawn(KeyboardView v) => (Rgb[])((Rgb[])typeof(KeyboardView).GetField("colors", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(v)!).Clone();
        var card = tiles[0];
        var view = All<KeyboardView>(card).Single();
        var still = Drawn(view);
        Check("a card shows its still", still.SequenceEqual(previews.Still(card.Content)));
        card.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
        var seen = new List<Rgb[]>();
        for (int i = 0; i < 6; i++) { Pump(.1); seen.Add(Drawn(view)); }
        Check("under the mouse it moves", seen.Select(f => string.Join(",", f)).Distinct().Count() >= 4);
        var other = All<KeyboardView>(tiles[1]).Single();
        Check("the others stay still", Drawn(other).SequenceEqual(previews.Still(tiles[1].Content)));
        card.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
        Pump(.1);
        Check("and when the mouse leaves, it is still again", Drawn(view).SequenceEqual(still));

        // a click on a card plays it and opens its page; Back and Esc return
        var drag = (ListDrag)typeof(MainWindow).GetField("drag", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        var second = (KeyEffect)tiles[1].Content;
        drag.Press(All<TextBlock>(tiles[1]).Last(), tiles[1].TranslatePoint(new Point(40, 40), effects));
        drag.Move(tiles[1].TranslatePoint(new Point(40, 300), effects));
        Check("cards cannot be dragged", !drag.Dragging);
        drag.Release();
        Pump(.1);
        Check("a click on a card only plays it", effects.SelectedItem == second && PageOf(w) == "Effects");

        // its ⋮ menu: shown with the mouse on the card, with Favorites and Edit
        var more = All<Button>(tiles[1]).Single(b => b.Style == w.FindResource("More"));
        var menu = (Popup)w.FindName("EffectMenu");
        Check("the ⋮ is hidden while the mouse is elsewhere", more.Visibility == Visibility.Hidden);
        more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.2);
        Check("⋮ opens the menu, offering to add to favorites", menu.IsOpen && ((TextBlock)w.FindName("FavoriteMenuText")).Text == "Add to favorites");
        Picture((FrameworkElement)menu.Child, w.Background, "effect-menu");
        ((Button)w.FindName("FavoriteMenuItem")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Check("Add to favorites marks it, with a star on the card", second.Favorite && !menu.IsOpen && All<TextBlock>(tiles[1]).Any(t => t.Text == "\uE735" && t.IsVisible));
        Shot(w, "effects-favorite");
        more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Check("then the menu offers to remove it", ((TextBlock)w.FindName("FavoriteMenuText")).Text == "Remove from favorites");
        ((Button)w.FindName("FavoriteMenuItem")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Check("and Remove takes the star away", !second.Favorite && !All<TextBlock>(tiles[1]).Any(t => t.Text == "\uE735" && t.IsVisible));
        var third = (KeyEffect)tiles[2].Content;
        All<Button>(tiles[2]).Single(b => b.Style == w.FindResource("More")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        ((Button)w.FindName("EditMenuItem")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Check("Edit plays the effect and opens its page", effects.SelectedItem == third && PageOf(w) == "Effect" && ((TextBlock)w.FindName("EffectTitle")).Text == third.Name
            && ((FrameworkElement)w.FindName("BackButton")).IsVisible && ((RadioButton)w.FindName("NavEffects")).IsChecked == true);
        Shot(w, "effect-page");
        ((Button)w.FindName("BackButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Check("Back returns to all effects", PageOf(w) == "Effects" && effects.SelectedItem == third);
        Go(w, "Effect");
        var esc = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, System.Windows.Input.Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent };
        ((UIElement)w.FindName("Board")).RaiseEvent(esc);
        Pump(.1);
        Check("so does Esc", PageOf(w) == "Effects");
    }

    static void Sorting(Window w, ListBox effects, string folder)
    {
        var groups = () => effects.Items.Groups!.Cast<System.Windows.Data.CollectionViewGroup>().Select(g => g.Items.Cast<KeyEffect>().ToList()).ToList();
        var drag = (ListDrag)typeof(MainWindow).GetField("drag", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        var settings = (Settings)typeof(MainWindow).GetField("settings", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        void Pick(string id) { effects.SelectedItem = effects.Items.Cast<KeyEffect>().Single(e => e.Id == id); Pump(.02); }
        void Sort(string name) { ((RadioButton)w.FindName(name)).IsChecked = true; Pump(.1); }
        Go(w, "Effects");

        var button = (ToggleButton)w.FindName("SortButton");
        var menu = (Popup)w.FindName("SortMenu");
        button.IsChecked = true;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.2);
        Check("the sort button opens its menu, at My order", menu.IsOpen && ((RadioButton)w.FindName("SortMine")).IsChecked == true && ((TextBlock)w.FindName("SortText")).Text == "My order");
        Picture((FrameworkElement)menu.Child, w.Background, "sort-menu");

        Sort("SortName");
        var byName = groups();
        bool Sorted(List<KeyEffect> g) => g.Select(e => e.Name).SequenceEqual(g.Select(e => e.Name).OrderBy(n => n, StringComparer.InvariantCultureIgnoreCase));
        Check($"By name: each heading from A to Z, favorites among the rest ({string.Join(", ", byName[0].Take(4).Select(e => e.Name))}…)",
            !menu.IsOpen && byName.Count == 2 && byName.All(Sorted) && ((TextBlock)w.FindName("SortText")).Text == "By name");
        Shot(w, "sort-name");
        Language(w, "Romanian");
        var romanian = new System.Globalization.CultureInfo("ro-RO").CompareInfo;
        Check("in Romanian too, with its own letters in place", groups().All(g => g.Zip(g.Skip(1)).All(p => romanian.Compare(p.First.Name, p.Second.Name, System.Globalization.CompareOptions.IgnoreCase) <= 0))
            && ((TextBlock)w.FindName("SortText")).Text == "Alfabetic");
        Language(w, "English");
        ((RadioButton)w.FindName("EffectListButton")).IsChecked = true;
        Pump(.1);
        Check("an order the app decides cannot be dragged", !drag.CanReorder);
        Sort("SortMine");
        Check("My order can be dragged again, in the list", drag.CanReorder);
        ((RadioButton)w.FindName("EffectTilesButton")).IsChecked = true;
        Pump(.1);

        Sort("SortRecent");
        Pick("rain"); Pick("vortex");
        Check("playing an effect does not move it under the mouse", groups()[0][0].Id != "vortex" || groups()[0][1].Id != "rain");
        Go(w, "Effect"); Go(w, "Effects");
        Check($"Recently used: the last played first, once back on the list ({string.Join(", ", groups()[0].Take(3).Select(e => e.Id))})", groups()[0][0].Id == "vortex" && groups()[0][1].Id == "rain");

        for (int i = 0; i < 8; i++) { Pick("fire"); Pick("rain"); }
        Sort("SortMost");
        Check($"Most used: the one played most often first ({string.Join(", ", groups()[0].Take(3).Select(e => e.Id))})", groups()[0][0].Id is "fire" or "rain" && groups()[0][1].Id is "fire" or "rain"
            && settings.Used["fire"].Count >= 8);
        Call(w, "SaveNow");
        var stored = new Store(folder).LoadSettings();
        Check("the sort and the use are saved, and nothing more about it", stored.EffectSort == "most" && stored.Used["fire"].Count == settings.Used["fire"].Count
            && File.ReadAllText(Path.Combine(folder, Store.SettingsName)).Contains("\"Last\""));
        var opened = new MainWindow(new Store(folder));
        Call(opened, "SaveNow");
        var after = new Store(folder).LoadSettings();
        Check("opening the app does not count as playing", after.Used.Sum(u => u.Value.Count) == stored.Used.Sum(u => u.Value.Count)
            && ((ListBox)opened.FindName("EffectList")).Items.Cast<KeyEffect>().Select(e => e.Id).SequenceEqual(effects.Items.Cast<KeyEffect>().Select(e => e.Id)));
        opened.Close();
        Sort("SortMine");
        Call(w, "SaveNow");
    }

    static void Favorites(Window w, ListBox effects, string folder)
    {
        string Listed() => string.Join(",", effects.Items.Cast<KeyEffect>().Select(e => e.Id));
        string[] Headings() => effects.Items.Groups!.Cast<System.Windows.Data.CollectionViewGroup>().Select(g => g.Name.ToString()!).ToArray();
        KeyEffect Effect(string id) => effects.Items.Cast<KeyEffect>().Single(e => e.Id == id);
        void Star(string id)
        {
            var item = Effect(id);
            effects.ScrollIntoView(item);
            Pump(.1);
            All<Button>(effects).Single(b => b.DataContext == item && b.Style == w.FindResource("More")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(.05);
            ((Button)w.FindName("FavoriteMenuItem")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Pump(.1);
        }
        var before = Listed();
        var title = (ToggleButton)w.FindName("TitleStar");
        var fire = Effect("fire");
        effects.SelectedItem = fire;
        Pump(.1);

        Star("water");
        Check("a starred effect keeps its place, and the playing one stays", Effect("water").Favorite && Listed() == before && effects.SelectedItem == fire && Headings().Length == 2 && title.IsChecked == false);
        title.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Check("the star by the title marks the playing effect", fire.Favorite && title.IsChecked == true && Listed() == before && effects.SelectedItem == fire);
        var only = (ToggleButton)w.FindName("FavoritesOnly");
        only.IsChecked = true;
        only.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Check($"the Favorites filter shows them alone ({Listed()})", Listed() == "fire,water");
        ScrollTop(effects);
        Shot(w, "favorites");
        Star("water");
        Check("unstarring under that filter takes it away at once", Listed() == "fire");
        only.IsChecked = false;
        only.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.1);
        Star("water");
        Check("and without the filter all are back, in place", Listed() == before);
        Language(w, "Romanian");
        Check("the headings follow the language", Texts(effects).Contains("Reacționează la taste") && !Texts(effects).Contains("React to your keys"));
        Language(w, "English");
        Call(w, "SaveNow");
        Check("favorites are saved", new Store(folder).LoadSettings().Favorites.OrderBy(x => x).SequenceEqual(new[] { "fire", "water" }));

        effects.ScrollIntoView(effects.Items.Cast<KeyEffect>().Last());
        Pump(.1);
        var scroll = All<ScrollViewer>(effects).First();
        double at = scroll.VerticalOffset;
        Star("speedometer");
        Check($"starring far down does not move the list ({at:0} -> {scroll.VerticalOffset:0})", at > 50 && Math.Abs(scroll.VerticalOffset - at) < 1);
        foreach (var id in new[] { "water", "fire", "speedometer" }) Star(id);
        Check("without favorites the list is as before", Listed() == before && effects.Items.Cast<KeyEffect>().All(e => !e.Favorite));
        Star("snow"); // kept for the reopening check
        Call(w, "SaveNow");
    }

    static void Reorder(Window w, ListBox effects, string folder)
    {
        string Listed() => string.Join(",", effects.Items.Cast<KeyEffect>().Select(e => e.Id));
        var drag = (ListDrag)typeof(MainWindow).GetField("drag", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
        var layer = (Canvas)w.FindName("DragLayer");
        ListBoxItem Row(string id) => (ListBoxItem)effects.ItemContainerGenerator.ContainerFromItem(effects.Items.Cast<KeyEffect>().Single(e => e.Id == id));
        Point In(string id, double part) => Row(id).TranslatePoint(new Point(40, Row(id).ActualHeight * part), effects);
        // the real steps of the mouse, without moving the real one
        void Hold(string id) => Check($"{id} can be taken", drag.Press(All<TextBlock>(Row(id)).Last(), In(id, .5)));
        void Drag(string id, string to, double part)
        {
            Hold(id);
            drag.Move(In(to, part));
            drag.Release();
            Pump(.1);
        }

        ScrollTop(effects);
        var playing = effects.SelectedItem;
        Drag("fire", "christmas", .1);
        Check("dragging puts an effect before another one", Listed().StartsWith("fire,christmas"));
        Check("dragging does not change what plays", effects.SelectedItem == playing);
        Drag("fire", "bulbs", .9);
        Check("dragging down puts it after", Listed().StartsWith("christmas,bulbs,fire"));
        var now = Listed();
        Drag("fire", "fire", .9);
        Check("dropping it where it was changes nothing", Listed() == now);
        Hold("fire"); drag.Move(In("christmas", .1));
        Check("while dragging, the name and the line are shown", drag.Dragging && layer.Children.Count == 2);
        Pump(.1);
        Shot(w, "dragging");
        drag.Cancel();
        Check("cancelling changes nothing and cleans up", Listed() == now && layer.Children.Count == 0 && Row("fire").Opacity == 1);
        Hold("fire"); drag.Move(new Point(40, 5000)); drag.Release(); Pump(.1);
        var groups = effects.Items.Groups!.Cast<System.Windows.Data.CollectionViewGroup>().ToList();
        Check("dragging past the heading stops at the end of its own group", ((KeyEffect)groups[0].Items[^1]).Id == "fire" && groups[1].Items.All(e => e is IKeyReactive));
        Drag("fire", "christmas", .1);
        var more = All<Button>(Row("fire")).First();
        Check("pressing ⋮ does not start a drag", !drag.Press(more, new Point()));
        Hold("bulbs"); drag.Release(); Pump(.1);
        Check("a press without moving picks the effect", ((KeyEffect)effects.SelectedItem).Id == "bulbs");

        Drag("snow", "christmas", .1);
        Call(w, "SaveNow");
        Check("a favorite is dragged like any other, and the order is saved", Listed().StartsWith("fire,snow,christmas") && new Store(folder).LoadSettings().Order.Take(3).SequenceEqual(new[] { "fire", "snow", "christmas" }));
        Drag("snow", "bulbs", .9);
        Check("and back", Listed().StartsWith("fire,christmas,bulbs,snow"));

        // an order saved by a version that did not have every effect
        var partial = (List<string>)w.GetType().GetMethod("CompleteOrder", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, new object[] { new List<string> { "water", "gone", "christmas", "water" } })!;
        Check("effects new to a saved order go after their usual neighbour", partial.Count == effects.Items.Count && partial.Distinct().Count() == partial.Count
            && partial[0] == "water" && partial.IndexOf("bulbs") == partial.IndexOf("christmas") + 1);
        Call(w, "SaveNow");
    }

    static void ScrollTop(ListBox list)
    {
        All<ScrollViewer>(list).First().ScrollToTop();
        Pump(.1);
    }

    static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }

    static void Language(Window w, string which)
    {
        ((RadioButton)w.FindName(which + "Button")).IsChecked = true;
        Pump(.2);
    }

    static IEnumerable<string> Buttons(Window w) => Find(w).Where(b => b.IsVisible).Select(b => b.Content as string ?? "");

    static void Languages(Window w, ListBox effects, string folder)
    {
        static bool RomanianIn(IEnumerable<string> texts) => texts.Any(t => t != "Română" && !t.Contains("Chișinău") && t.IndexOfAny("ăâîșțĂÂÎȘȚ".ToCharArray()) >= 0);
        var panel = (FrameworkElement)w.FindName("SettingsPanel");
        Call(w, "ShowSettings");
        Go(w, "Effect");

        var picked = effects.SelectedItem;
        foreach (var e in KeyEffect.CreateAll().Select(e => e.Id).ToList())
        {
            effects.SelectedItem = effects.Items.Cast<KeyEffect>().Single(x => x.Id == e);
            Pump(.02);
            if (RomanianIn(Texts(w)) || RomanianIn(Texts(panel))) Check($"English window with {e} has no Romanian text", false);
        }
        Check("the app starts in English", Texts(w).Contains("Settings") && Texts(w).Contains("My effects") && Texts(effects).Contains("Christmas wave"));

        effects.SelectedItem = picked;
        var english = Texts(w).Concat(Texts(panel)).ToList();
        Language(w, "Romanian");
        var romanian = Texts(w).Concat(Texts(panel)).ToList();
        var same = romanian.Where(t => t.Any(char.IsLetter) && t.Length > 1 && english.Contains(t)).Distinct().ToList();
        Check("the same in both languages: " + string.Join(", ", same), same.All(t => t is "PrismKeys" or "Love" or "Magnet" or "English" or "Română" || t.StartsWith("Chișinău"))); // the city found for Weather is a name, not text
        Check("the chosen effect stays", effects.SelectedItem == picked && ((TextBlock)w.FindName("EffectTitle")).Text == "Urme de taste");
        Shot(w, "main-ro");
        Go(w, "Effects");
        Shot(w, "effects-ro");
        Go(w, "Settings");
        Shot(w, "settings-ro");
        Go(w, "Effect");
        Check("effect names differ between effects in Romanian too", KeyEffect.CreateAll().DistinctBy(e => e.Name).Count() == KeyEffect.CreateAll().Length);
        Call(w, "SaveNow");
        Check("the language is saved", new Store(folder).LoadSettings().Language == "ro");

        Language(w, "English");
        Check("and back", Texts(w).Concat(Texts(panel)).SequenceEqual(english));
        Go(w, "Effects");
    }

    /// <summary>Trying out an effect means pressing keys with the window open; none of them may operate the window.</summary>
    static void TypingLeavesTheEffectAlone(Window w, ListBox effects)
    {
        var keyboard = System.Windows.Input.Keyboard.PrimaryDevice;
        var board = (UIElement)w.FindName("Board");
        var trails = effects.Items.Cast<KeyEffect>().Single(e => e.Id == "trails");
        effects.SelectedItem = trails;
        Go(w, "Effect");

        effects.RaiseEvent(new System.Windows.Input.TextCompositionEventArgs(keyboard, new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current, effects, "f"))
            { RoutedEvent = System.Windows.Input.TextCompositionManager.TextInputEvent });
        Pump(.1);
        Check("typing a letter in the list does not change the effect", effects.SelectedItem == trails);

        foreach (var clicked in new[] { (UIElement)w.FindName("BackButton"), (UIElement)w.FindName("LiveButton"), (UIElement)w.FindName("SpeedSlider") })
        {
            clicked.Focus();
            clicked.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseUpEvent });
            Pump(.1);
            Check($"after a mouse click on {((FrameworkElement)clicked).Name} the keys go to the board", System.Windows.Input.FocusManager.GetFocusedElement(w) == board);
        }

        bool Swallowed(System.Windows.Input.Key key)
        {
            var e = new System.Windows.Input.KeyEventArgs(keyboard, PresentationSource.FromVisual(w)!, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent };
            board.RaiseEvent(e);
            return e.Handled;
        }
        Check("arrows, Space, Enter and letters do nothing to the window", new[] { System.Windows.Input.Key.Down, System.Windows.Input.Key.Left, System.Windows.Input.Key.Space,
            System.Windows.Input.Key.Enter, System.Windows.Input.Key.V, System.Windows.Input.Key.Home }.All(Swallowed));
        Check("Tab still moves through the window", !Swallowed(System.Windows.Input.Key.Tab));
        Check("the effect is still the chosen one", effects.SelectedItem == trails);
    }

    static void RealKeyboard(double seconds)
    {
        using var live = new Mutex(false, "PrismKeysLive", out bool first);
        if (!first || Process.GetProcessesByName("OemDrv").Length > 0) { Check("nothing else is using the keyboard", false); return; }
        var player = new Player(new ChristmasWave()) { Live = true };
        player.Start();
        var clock = Stopwatch.StartNew();
        int sending = 0, looks = 0;
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            Thread.Sleep(50);
            if (clock.Elapsed.TotalSeconds < 1) continue;
            looks++;
            if (player.Link == LinkState.Sending) sending++;
        }
        Console.WriteLine($"     frames sent {player.FramesSent}, {player.FramesSent / seconds:0.0} per second, link ok in {sending}/{looks} looks");
        Check("the keyboard accepted the animation throughout", looks > 0 && sending == looks);
        player.Dispose();
    }

    // ---- helpers

    static void Call(object target, string method, params object?[] args)
    {
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
        Pump(.01);
    }

    static void Click(Window w, string caption)
    {
        var b = Find(w).First(b => b.Content as string == caption && b.IsVisible);
        if (!b.IsEnabled) { Check($"button '{caption}' is enabled", false); return; }
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(.01);
    }

    static IEnumerable<Button> Find(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button b) yield return b;
            foreach (var inner in Find(child)) yield return inner;
        }
    }

    static IEnumerable<string> Texts(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock t) yield return t.Text;
            foreach (var inner in Texts(child)) yield return inner;
        }
    }

    /// <summary>Shows one of the window's places: Effects, Effect, Mine, Create or Settings.</summary>
    static void Go(Window w, string page)
    {
        var type = typeof(MainWindow).GetNestedType("Page", BindingFlags.NonPublic)!;
        typeof(MainWindow).GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, new[] { Enum.Parse(type, page) });
        Pump(.15);
    }

    static string PageOf(Window w) => typeof(MainWindow).GetField("page", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!.ToString()!;

    static void Pump(double seconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static void Shot(Window w, string name) => Picture((FrameworkElement)w.Content, w.Background, name);

    static void Picture(FrameworkElement root, Brush background, string name)
    {
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen()) dc.DrawRectangle(background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        bitmap.Render(back);
        bitmap.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name + ".png"));
        png.Save(file);
    }
}

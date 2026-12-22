using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PrismKeys;

public enum LinkState { Off, Searching, Sending }

/// <summary>Renders the current source about 30 times a second for the preview and, when live, for the keyboard.</summary>
public sealed class Player : IDisposable
{
    const double FrameSeconds = 1 / 30.0;

    readonly Thread thread;
    readonly object gate = new();
    Rgb[] shown = new Rgb[Keys.Count];
    volatile bool quit, live, visible = true;
    ILightSource source;
    double time, speed = 1;

    public volatile float Brightness = 1;
    public volatile bool ShowVolume = true;
    readonly LevelBar bar = new();
    public LinkState Link { get; private set; }

    /// <summary>The keyboard to look for: its key, or KeyboardSearch.Automatic. A change takes effect at once.</summary>
    public string Choice { get => choice; set { if (choice != value) (choice, again) = (value, true); } }
    volatile string choice = KeyboardSearch.Automatic;
    volatile bool again;

    /// <summary>The keyboard that is playing, or null.</summary>
    public Connection? Connected => connected;
    volatile Connection? connected;

    /// <summary>A keyboard answered. Comes from the lights' thread.</summary>
    public event Action<Connection>? Found;

    internal Func<string, Connection?> Connect = KeyboardSearch.Connect;
    public int FramesSent { get; private set; }

    public Player(ILightSource source)
    {
        this.source = source;
        thread = new Thread(Run) { IsBackground = true, Name = "Lights" };
    }

    public void Start() => thread.Start();

    public bool Live { get => live; set => live = value; }

    /// <summary>Whether someone can see the preview. Hidden and not live, the player rests and does not look at the keys.</summary>
    public bool Visible { get => visible; set => visible = value; }

    public double Time { get { lock (gate) return time; } }
    public double Speed { set { lock (gate) speed = value; } }

    public void Play(ILightSource next, double atSpeed)
    {
        lock (gate) (source, speed, time) = (next, atSpeed, 0);
    }

    /// <summary>Changes the keyboard the lights are made for. What played was made for the old one, so the caller gives it anew.</summary>
    internal void ChangeLayout(KeyLayout next, Func<ILightSource> again)
    {
        lock (gate)
        {
            Keys.Current = next;
            source = again();
            shown = new Rgb[Keys.Count];
        }
    }

    /// <summary>Shows a level on the number keys for a moment, as the volume is shown.</summary>
    public void ShowLevel(double level, Rgb color) => bar.Show(level, color, Seconds);

    readonly Stopwatch clock = Stopwatch.StartNew();
    double Seconds => clock.Elapsed.TotalSeconds;

    /// <summary>The colours on screen: full strength, so dimming the keyboard does not hide the drawing.</summary>
    public void CopyShown(Rgb[] to) { lock (gate) if (to.Length == shown.Length) shown.CopyTo(to, 0); }

    void Run()
    {
        timeBeginPeriod(1);
        Task<Connection?>? search = null;
        LedMap? map = null;
        var leds = Array.Empty<Rgb>();
        using var volume = new VolumeWatch();
        double last = 0, retryAt = 0;
        var colors = new Rgb[Keys.Count];
        IKeyReactive? watching = null;
        try
        {
            while (!quit)
            {
                double now = Seconds, dt = Math.Min(now - last, .25);
                last = now;

                if (!live && !visible)
                {
                    LetGo();
                    retryAt = 0;
                    watching = null;
                    volume.Dispose(); // a change made meanwhile is not shown later
                    Link = LinkState.Off;
                    Thread.Sleep(100);
                    continue;
                }

                ILightSource current;
                KeyLayout layout;
                lock (gate) (current, layout) = (source, Keys.Current);
                if (current is IKeyReactive reactive) { WatchKeys(reactive, layout, report: watching == reactive); watching = reactive; }
                else watching = null;

                lock (gate)
                {
                    time += dt * speed;
                    layout = Keys.Current;
                    if (colors.Length != Keys.Count) colors = new Rgb[Keys.Count];
                    source.Render(time, colors);
                    colors.CopyTo(shown, 0);
                }
                if (ShowVolume && volume.Changed(out float sound, out bool muted)) bar.Show(sound, muted ? LevelBar.Muted : LevelBar.Volume, now);
                lock (gate) bar.Draw(shown, now, 1);

                if (!live)
                {
                    LetGo();
                    retryAt = 0;
                    Link = LinkState.Off;
                }
                else
                {
                    if (again)
                    {
                        again = false;
                        LetGo();
                        retryAt = 0;
                    }
                    if (connected == null)
                    {
                        Link = LinkState.Searching;
                        if (search == null && now >= retryAt)
                        {
                            var wanted = choice;
                            search = Task.Run(() => Connect(wanted)); // some take a while to answer; the picture goes on meanwhile
                        }
                        else if (search is { IsCompleted: true })
                        {
                            var found = search.Status == TaskStatus.RanToCompletion ? search.Result : null;
                            search = null;
                            retryAt = now + 2;
                            if (found != null)
                            {
                                (connected, map, leds) = (found, null, new Rgb[found.Link.Leds.Length]);
                                Found?.Invoke(found);
                            }
                        }
                    }
                    if (connected is { } to)
                        try
                        {
                            double level = Brightness;
                            if (level < 1) for (int i = 0; i < colors.Length; i++) colors[i] = colors[i].Dim(level);
                            lock (gate) if (layout == Keys.Current) bar.Draw(colors, now, level <= 0 ? 0 : Math.Max(level, .3)); // still readable on a dimmed keyboard, but not when it is turned off
                            if (map?.Layout != layout) map = new(layout, to.Link.Leds);
                            map.Apply(colors, leds);
                            to.Link.Send(leds);
                            Link = LinkState.Sending;
                            FramesSent++;
                        }
                        catch (Exception e) when (KeyboardSearch.IsLost(e))
                        {
                            LetGo();
                            Link = LinkState.Searching;
                            retryAt = Seconds + 1;
                        }
                }

                double rest = now + FrameSeconds - Seconds;
                if (rest > 0) Thread.Sleep((int)(rest * 1000));
            }
        }
        finally
        {
            LetGo();
            timeEndPeriod(1);
        }

        void LetGo()
        {
            search?.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) KeyboardSearch.Release(t.Result); }, TaskScheduler.Default);
            search = null;
            var was = connected;
            connected = null;
            KeyboardSearch.Release(was);
        }
    }

    bool[] down = Array.Empty<bool>();
    int[] codes = Array.Empty<int>();
    KeyLayout? watched;
    nint typed;

    /// <summary>Letters and signs are told apart by their place: on a German keyboard, the key right of T is Z.</summary>
    internal static int CodeOf(LedKey key, nint language)
    {
        var known = KeyInfo.Of(key.Id);
        if (known.Usb is not (>= 0x04 and <= 0x27 or >= 0x2D and <= 0x38 or 0x64)) return key.Vk;
        int code = MapVirtualKeyEx((uint)known.Scan, 1, language); // 1: from the place to the code
        return code != 0 ? code : key.Vk;
    }

    /// <summary>Looks at which keys are down right now. Nothing is stored apart from the previous up/down state.</summary>
    void WatchKeys(IKeyReactive target, KeyLayout layout, bool report)
    {
        nint language = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), 0));
        if (watched != layout || language != typed)
        {
            if (watched != layout) (down, report) = (new bool[layout.All.Length], false);
            (watched, typed) = (layout, language);
            codes = layout.All.Select(k => CodeOf(k, language)).ToArray();
        }
        for (int i = 0; i < down.Length; i++)
        {
            if (codes[i] == 0) continue;
            short state = GetAsyncKeyState(codes[i]);
            bool isDown = state < 0, tapped = (state & 1) != 0; // tapped: went down and up between two looks
            if (report && (isDown || tapped) && !down[i]) target.KeyPressed(i);
            down[i] = isDown;
        }
    }

    public void Dispose()
    {
        quit = true;
        if (thread.IsAlive) thread.Join(4000);
    }

    [DllImport("user32")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint window, nint process);
    [DllImport("user32")] static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32", EntryPoint = "MapVirtualKeyExW")] static extern int MapVirtualKeyEx(uint code, uint how, nint language);
    [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm")] static extern uint timeEndPeriod(uint ms);
}

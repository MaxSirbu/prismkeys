using System.ComponentModel;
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
        Device? device = null;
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
                    device?.Dispose();
                    device = null;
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
                    device?.Dispose();
                    device = null;
                    retryAt = 0;
                    Link = LinkState.Off;
                }
                else
                {
                    if (device == null && now >= retryAt)
                    {
                        Link = LinkState.Searching;
                        device = Device.TryOpen();
                        retryAt = now + 2;
                    }
                    if (device != null)
                        try
                        {
                            double level = Brightness;
                            if (level < 1) for (int i = 0; i < colors.Length; i++) colors[i] = colors[i].Dim(level);
                            lock (gate) if (layout == Keys.Current) bar.Draw(colors, now, level <= 0 ? 0 : Math.Max(level, .3)); // still readable on a dimmed keyboard, but not when it is turned off
                            device.Send(layout, colors);
                            Link = LinkState.Sending;
                            FramesSent++;
                        }
                        catch (Exception e) when (e is Win32Exception or ObjectDisposedException)
                        {
                            device.Dispose();
                            device = null;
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
            device?.Dispose();
            timeEndPeriod(1);
        }
    }

    bool[] down = Array.Empty<bool>();

    /// <summary>Looks at which keys are down right now. Nothing is stored apart from the previous up/down state.</summary>
    void WatchKeys(IKeyReactive target, KeyLayout layout, bool report)
    {
        if (down.Length != layout.All.Length) (down, report) = (new bool[layout.All.Length], false);
        for (int i = 0; i < down.Length; i++)
        {
            if (layout.All[i].Vk == 0) continue;
            short state = GetAsyncKeyState(layout.All[i].Vk);
            bool isDown = state < 0, tapped = (state & 1) != 0; // tapped: went down and up between two looks
            if (report && (isDown || tapped) && !down[i]) target.KeyPressed(i);
            down[i] = isDown;
        }
    }

    public void Dispose()
    {
        quit = true;
        if (thread.IsAlive) thread.Join(1500);
    }

    [DllImport("user32")] static extern short GetAsyncKeyState(int vk);
    [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm")] static extern uint timeEndPeriod(uint ms);
}

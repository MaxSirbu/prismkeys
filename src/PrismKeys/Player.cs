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
    readonly Rgb[] shown = new Rgb[Keys.Count];
    volatile bool quit, live, visible = true;
    ILightSource source;
    double time, speed = 1;

    public volatile float Brightness = 1;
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

    /// <summary>The colours on screen: full strength, so dimming the keyboard does not hide the drawing.</summary>
    public void CopyShown(Rgb[] to) { lock (gate) shown.CopyTo(to, 0); }

    void Run()
    {
        timeBeginPeriod(1);
        Device? device = null;
        var clock = Stopwatch.StartNew();
        double last = 0, retryAt = 0;
        var colors = new Rgb[Keys.Count];
        IKeyReactive? watching = null;
        try
        {
            while (!quit)
            {
                double now = clock.Elapsed.TotalSeconds, dt = Math.Min(now - last, .25);
                last = now;

                if (!live && !visible)
                {
                    device?.Dispose();
                    device = null;
                    retryAt = 0;
                    watching = null;
                    Link = LinkState.Off;
                    Thread.Sleep(100);
                    continue;
                }

                ILightSource current;
                lock (gate) current = source;
                if (current is IKeyReactive reactive) { WatchKeys(reactive, report: watching == reactive); watching = reactive; }
                else watching = null;

                lock (gate)
                {
                    time += dt * speed;
                    source.Render(time, colors);
                    colors.CopyTo(shown, 0);
                }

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
                            if (level < 1) for (int i = 0; i < colors.Length; i++) colors[i] = colors[i].Scale(level);
                            device.Send(colors);
                            Link = LinkState.Sending;
                            FramesSent++;
                        }
                        catch (Exception e) when (e is Win32Exception or ObjectDisposedException)
                        {
                            device.Dispose();
                            device = null;
                            Link = LinkState.Searching;
                            retryAt = clock.Elapsed.TotalSeconds + 1;
                        }
                }

                double rest = now + FrameSeconds - clock.Elapsed.TotalSeconds;
                if (rest > 0) Thread.Sleep((int)(rest * 1000));
            }
        }
        finally
        {
            device?.Dispose();
            timeEndPeriod(1);
        }
    }

    readonly bool[] down = new bool[Keys.Count];

    /// <summary>Looks at which keys are down right now. Nothing is stored apart from the previous up/down state.</summary>
    void WatchKeys(IKeyReactive target, bool report)
    {
        for (int i = 0; i < Keys.Count; i++)
        {
            if (Keys.All[i].Vk == 0) continue;
            short state = GetAsyncKeyState(Keys.All[i].Vk);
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

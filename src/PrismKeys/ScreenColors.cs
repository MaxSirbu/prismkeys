using System.Runtime.InteropServices;

namespace PrismKeys;

/// <summary>Stretches the main screen over the keyboard: every key takes the colour of its part of the picture.</summary>
public sealed class ScreenColors : SteppedEffect
{
    readonly double[] shown = new double[Keys.Count * 3];

    /// <summary>Where the colours come from: red, green and blue from 0 to 1 for every key. Tests put their own picture here.</summary>
    internal Action<double[]> Look = ScreenReader.Shared.CopyLatest;
    readonly double[] target = new double[Keys.Count * 3];

    public override string Id => "screen";
    public override string Name => Lang.T("Screen colors", "Culorile ecranului");
    public override string About => Lang.T(
        "The keys follow the colors on your main screen. The picture is only looked at for a moment and is never saved. Speed sets how quickly they follow.",
        "Tastele urmăresc culorile de pe ecranul principal. Imaginea e privită doar o clipă și nu se salvează nicăieri. Viteza arată cât de repede o urmează.");

    protected override void Restart() => Array.Clear(shown);

    protected override void Step(double time, double dt, Span<Rgb> keys)
    {
        Look(target);
        for (int i = 0; i < keys.Length; i++)
        {
            int at = i * 3;
            double change = 0;
            for (int c = at; c < at + 3; c++) change = Math.Max(change, Math.Abs(target[c] - shown[c]));
            double follow = 1 - Math.Exp(-dt * Math.Min(22, 10 + 40 * change)); // a new scene glides in within about a tenth of a second; small flicker is smoothed more
            for (int c = at; c < at + 3; c++) shown[c] += (target[c] - shown[c]) * follow;
            keys[i] = new(Byte(shown[at]), Byte(shown[at + 1]), Byte(shown[at + 2]));
        }
    }

    static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
}

/// <summary>
/// Reads a small version of the main screen on its own thread, only while someone keeps asking for it.
/// The pixels stay in one buffer that the next reading overwrites; only the average colour of each key leaves this class.
/// </summary>
sealed class ScreenReader
{
    const int Pause = 24, CardPause = 15, GiveUpAfter = 500; // ms; the card is cheap enough to look at almost every picture
    const int FirstRetry = 1000, LastRetry = 30000;

    public static readonly ScreenReader Shared = new();

    static readonly double[] Light = Enumerable.Range(0, 256).Select(v => Math.Pow(v / 255.0, 2.2)).ToArray();

    readonly object gate = new();
    KeyLayout layout = Keys.Current;
    double[] latest = new double[Keys.Count * 3];
    long asked;
    bool reading;

    /// <summary>Whether the last reading came from the graphics card. Tests can forbid that to check the other way.</summary>
    internal bool Duplicating { get; private set; }
    internal bool MayDuplicate = true;

    public void CopyLatest(double[] to)
    {
        lock (gate)
        {
            asked = Environment.TickCount64;
            if (latest.Length == to.Length) latest.CopyTo(to, 0); // otherwise the keyboard has just changed: right again after the next reading
            if (reading) return;
            reading = true;
            new Thread(Read) { IsBackground = true, Name = "Screen", Priority = ThreadPriority.BelowNormal }.Start();
        }
    }

    internal bool Reading { get { lock (gate) return reading; } }

    void Read()
    {
        var made = layout;
        var colors = new double[made.All.Length * 3];
        using var plain = new PlainScreen();
        DesktopDuplication? card = null;
        long tryCardAt = 0, retry = FirstRetry;
        bool first = true;
        try
        {
            while (true)
            {
                if (made != Keys.Current) lock (gate)
                {
                    made = layout = Keys.Current;
                    (colors, latest, first) = (new double[made.All.Length * 3], new double[made.All.Length * 3], true);
                }
                if (card == null && MayDuplicate && Environment.TickCount64 >= tryCardAt)
                {
                    card = DesktopDuplication.Start();
                    (tryCardAt, retry) = (Environment.TickCount64 + retry, Math.Min(retry * 2, LastRetry)); // used only if this one fails or is lost
                }

                bool fresh;
                if (card == null || first) fresh = plain.Read(made, colors); // the card tells only about changes, so a still screen needs one plain reading
                else
                {
                    var result = card.Read(100, made, colors);
                    fresh = result == DesktopDuplication.Result.New;
                    if (fresh) retry = FirstRetry;
                    if (result == DesktopDuplication.Result.Lost)
                    {
                        card.Dispose();
                        card = null;
                        first = true;
                        tryCardAt = Environment.TickCount64 + 200; // a game is switching the screen: try again soon, the plain way bridges it
                    }
                }
                if (card != null) first = false;

                lock (gate)
                {
                    Duplicating = card != null;
                    if (fresh) colors.CopyTo(latest, 0); // nothing fresh while Windows shows its lock or permission screen: keep the last colours
                    if (Environment.TickCount64 - asked > GiveUpAfter)
                    {
                        Array.Clear(latest);
                        reading = false;
                        return;
                    }
                }
                if (card == null) Thread.Sleep(Pause); else if (fresh) Thread.Sleep(CardPause);
            }
        }
        finally { card?.Dispose(); }
    }

    /// <summary>The colour of every key from a picture with 4 bytes a pixel: blue, green, red, unused.</summary>
    internal static void Average(ReadOnlySpan<byte> pixels, int width, int height, int stride, KeyLayout layout, double[] colors)
    {
        for (int i = 0; i < layout.All.Length; i++)
        {
            var k = layout.All[i];
            int left = Math.Clamp((int)(k.X / layout.Width * width), 0, width - 1), right = Math.Clamp((int)((k.X + k.W) / layout.Width * width), left + 1, width);
            int top = Math.Clamp((int)(k.Y / layout.Height * height), 0, height - 1), bottom = Math.Clamp((int)((k.Y + k.H) / layout.Height * height), top + 1, height);
            double r = 0, g = 0, b = 0;
            for (int y = top; y < bottom; y++)
            {
                var row = pixels.Slice(y * stride + left * 4, (right - left) * 4);
                for (int at = 0; at < row.Length; at += 4) (b, g, r) = (b + Light[row[at]], g + Light[row[at + 1]], r + Light[row[at + 2]]);
            }
            int count = (right - left) * (bottom - top);
            (r, g, b) = (r / count, g / count, b / count);
            double gray = .3 * r + .59 * g + .11 * b;
            (colors[i * 3], colors[i * 3 + 1], colors[i * 3 + 2]) = (Vivid(r, gray), Vivid(g, gray), Vivid(b, gray));
        }
    }

    /// <summary>Averages look washed out and keys have no black around them, so colours move away from gray; then from light to lamp level.</summary>
    static double Vivid(double v, double gray) => Math.Pow(Math.Clamp(gray + (v - gray) * 1.7, 0, 1), 1 / 1.4);
}

/// <summary>Reads the main screen the plain way, for when Desktop Duplication is not available. Does not see some full-screen games.</summary>
sealed class PlainScreen : IDisposable
{
    internal const int Width = 320, Height = 125;

    readonly nint memory, bitmap, before, bits;

    public PlainScreen()
    {
        var info = new BitmapInfo { Size = 40, Width = Width, Height = -Height, Planes = 1, Bits = 32 };
        memory = CreateCompatibleDC(0);
        bitmap = CreateDIBSection(memory, ref info, 0, out bits, 0, 0);
        before = SelectObject(memory, bitmap);
        SetStretchBltMode(memory, 3); // takes single pixels instead of blending all of them: much lighter, and plenty for an average
    }

    public bool Read(KeyLayout layout, double[] colors)
    {
        nint screen = GetDC(0);
        bool ok = bits != 0 && StretchBlt(memory, 0, 0, Width, Height, screen, 0, 0, GetSystemMetrics(0), GetSystemMetrics(1), 0xCC0020);
        GdiFlush();
        ReleaseDC(0, screen);
        if (ok) unsafe { ScreenReader.Average(new ReadOnlySpan<byte>((void*)bits, Width * Height * 4), Width, Height, Width * 4, layout, colors); }
        return ok;
    }

    public void Dispose()
    {
        SelectObject(memory, before);
        DeleteObject(bitmap);
        DeleteDC(memory);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, PerMeterX, PerMeterY, Used, Important, Colors; }

    [DllImport("user32")] static extern nint GetDC(nint window);
    [DllImport("user32")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32")] static extern int GetSystemMetrics(int index);
    [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32")] static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32")] static extern bool DeleteObject(nint item);
    [DllImport("gdi32")] static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32")] static extern bool GdiFlush();
    [DllImport("gdi32")] static extern bool StretchBlt(nint to, int x, int y, int w, int h, nint from, int fromX, int fromY, int fromW, int fromH, uint operation);
}

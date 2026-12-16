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
        double follow = 1 - Math.Exp(-dt * 9);
        for (int i = 0; i < shown.Length; i++) shown[i] += (target[i] - shown[i]) * follow;
        for (int i = 0; i < keys.Length; i++) keys[i] = new(Byte(shown[i * 3]), Byte(shown[i * 3 + 1]), Byte(shown[i * 3 + 2]));
    }

    static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
}

/// <summary>
/// Reads a small version of the main screen on its own thread, only while someone keeps asking for it.
/// The pixels stay in one buffer that the next reading overwrites; only the average colour of each key leaves this class.
/// </summary>
sealed class ScreenReader
{
    /// <summary>20 pixels for every key unit, so keys line up with whole pixels.</summary>
    internal const int Scale = 20, Width = (int)Keys.Width * Scale, Height = (int)(Keys.Height * Scale);
    const int Pause = 24, GiveUpAfter = 500; // ms; reading itself waits for the screen, about 16 ms more

    public static readonly ScreenReader Shared = new();

    static readonly double[] Light = Enumerable.Range(0, 256).Select(v => Math.Pow(v / 255.0, 2.2)).ToArray();

    readonly object gate = new();
    readonly double[] latest = new double[Keys.Count * 3];
    long asked;
    bool reading;

    public void CopyLatest(double[] to)
    {
        lock (gate)
        {
            asked = Environment.TickCount64;
            latest.CopyTo(to, 0);
            if (reading) return;
            reading = true;
            new Thread(Read) { IsBackground = true, Name = "Screen", Priority = ThreadPriority.BelowNormal }.Start();
        }
    }

    internal bool Reading { get { lock (gate) return reading; } }

    void Read()
    {
        var colors = new double[latest.Length];
        var info = new BitmapInfo { Size = 40, Width = Width, Height = -Height, Planes = 1, Bits = 32 };
        nint memory = CreateCompatibleDC(0), bitmap = CreateDIBSection(memory, ref info, 0, out nint bits, 0, 0), before = SelectObject(memory, bitmap);
        SetStretchBltMode(memory, 3); // takes single pixels instead of blending all of them: much lighter, and plenty for an average
        try
        {
            while (true)
            {
                nint screen = GetDC(0);
                bool ok = bits != 0 && StretchBlt(memory, 0, 0, Width, Height, screen, 0, 0, GetSystemMetrics(0), GetSystemMetrics(1), 0xCC0020);
                GdiFlush();
                ReleaseDC(0, screen);
                if (ok) unsafe { Average(new ReadOnlySpan<byte>((void*)bits, Width * Height * 4), colors); }
                lock (gate)
                {
                    if (ok) colors.CopyTo(latest, 0); // not ok while Windows shows its lock or permission screen: keep the last colours
                    if (Environment.TickCount64 - asked > GiveUpAfter)
                    {
                        Array.Clear(latest);
                        reading = false;
                        return;
                    }
                }
                Thread.Sleep(Pause);
            }
        }
        finally
        {
            SelectObject(memory, before);
            DeleteObject(bitmap);
            DeleteDC(memory);
        }
    }

    /// <summary>The colour of every key from a Width x Height picture with 4 bytes a pixel: blue, green, red, unused.</summary>
    internal static void Average(ReadOnlySpan<byte> pixels, double[] colors)
    {
        for (int i = 0; i < Keys.Count; i++)
        {
            var k = Keys.All[i];
            int left = (int)(k.X * Scale), right = (int)((k.X + k.W) * Scale), top = (int)(k.Y * Scale), bottom = top + Scale;
            double r = 0, g = 0, b = 0;
            for (int y = top; y < bottom; y++)
            {
                var row = pixels.Slice((y * Width + left) * 4, (right - left) * 4);
                for (int at = 0; at < row.Length; at += 4) (b, g, r) = (b + Light[row[at]], g + Light[row[at + 1]], r + Light[row[at + 2]]);
            }
            int count = (right - left) * Scale;
            (r, g, b) = (r / count, g / count, b / count);
            double gray = .3 * r + .59 * g + .11 * b;
            (colors[i * 3], colors[i * 3 + 1], colors[i * 3 + 2]) = (Vivid(r, gray), Vivid(g, gray), Vivid(b, gray));
        }
    }

    /// <summary>Averages look washed out and keys have no black around them, so colours move away from gray; then from light to lamp level.</summary>
    static double Vivid(double v, double gray) => Math.Pow(Math.Clamp(gray + (v - gray) * 1.7, 0, 1), 1 / 1.4);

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

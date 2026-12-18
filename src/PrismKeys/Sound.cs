using System.Numerics;
using System.Runtime.InteropServices;

namespace PrismKeys;

/// <summary>
/// Listens to what the computer plays (WASAPI loopback: the sound going to the speakers, never the microphone), only while
/// someone keeps asking. Nothing is recorded: each piece of sound is turned into loudness per pitch band and then dropped.
/// </summary>
sealed unsafe class SoundReader
{
    public const int Bands = 32;
    const int Window = 2048, GiveUpAfter = 500, Pause = 12;

    public static readonly SoundReader Shared = new();

    readonly object gate = new();
    readonly float[] latest = new float[Bands];
    long asked;
    bool listening;

    /// <summary>Loudness per band from 0 to 1, low pitches first. All zero when nothing plays.</summary>
    public void CopyLatest(float[] to)
    {
        lock (gate)
        {
            asked = Environment.TickCount64;
            latest.CopyTo(to, 0);
            if (listening) return;
            listening = true;
            new Thread(Listen) { IsBackground = true, Name = "Sound", Priority = ThreadPriority.BelowNormal }.Start();
        }
    }

    internal bool Listening { get { lock (gate) return listening; } }
    internal bool Heard { get; private set; } // whether the sound device could be opened, for the checks

    void Listen()
    {
        CoreAudio.Start();
        var analysis = new Spectrum(Window);
        var bands = new float[Bands];
        var ring = new float[Window];
        int filled = 0;
        Loopback? loop = null;
        long retryAt = 0, deviceCheckAt = 0;
        try
        {
            while (true)
            {
                long now = Environment.TickCount64;
                if (loop != null && now >= deviceCheckAt)
                {
                    deviceCheckAt = now + 2000;
                    if (!loop.StillDefault()) { loop.Dispose(); loop = null; } // headphones plugged in or out: follow the new default
                }
                if (loop == null && now >= retryAt)
                {
                    loop = Loopback.Open();
                    retryAt = now + 2000;
                    Heard |= loop != null;
                }
                if (loop != null && !loop.Read(ring, ref filled)) { loop.Dispose(); loop = null; }

                analysis.Analyze(ring, filled, loop?.Rate ?? 48000, bands);
                lock (gate)
                {
                    bands.CopyTo(latest, 0);
                    if (Environment.TickCount64 - asked > GiveUpAfter)
                    {
                        Array.Clear(latest);
                        listening = false;
                        return;
                    }
                }
                Thread.Sleep(Pause);
            }
        }
        finally { loop?.Dispose(); }
    }

    /// <summary>One capture of the default speakers. The newest samples, mixed to mono, go to the end of a ring.</summary>
    sealed class Loopback : IDisposable
    {
        nint device, client, capture;
        string id = "";
        int channels, bytes;
        bool floats;
        public int Rate;

        public static Loopback? Open()
        {
            var l = new Loopback();
            if (l.Start()) return l;
            l.Dispose();
            return null;
        }

        bool Start()
        {
            device = CoreAudio.DefaultSpeakers(out id);
            if (device == 0 || !CoreAudio.Activate(device, CoreAudio.AudioClient, out client)) return false;
            nint format = 0;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)CoreAudio.Method(client, 8))(client, &format) < 0) return false;
            try
            {
                var f = (WaveFormat*)format;
                (channels, Rate, bytes) = (f->Channels, f->Rate, f->Bits / 8);
                floats = f->Tag == 3 || (f->Tag == 0xFFFE && f->Size >= 22 && ((WaveFormatExtensible*)format)->SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
                if (channels == 0 || !(floats && bytes == 4 || !floats && bytes == 2)) return false;
                // shared, loopback, 100 ms of buffer
                if (((delegate* unmanaged[Stdcall]<nint, int, int, long, long, nint, nint, int>)CoreAudio.Method(client, 3))(client, 0, 0x20000, 1_000_000, 0, format, 0) < 0) return false;
            }
            finally { Marshal.FreeCoTaskMem(format); }
            var kind = CoreAudio.CaptureClient;
            fixed (nint* to = &capture) if (((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)CoreAudio.Method(client, 14))(client, &kind, to) < 0) return false;
            return ((delegate* unmanaged[Stdcall]<nint, int>)CoreAudio.Method(client, 10))(client) >= 0;
        }

        public bool StillDefault()
        {
            nint now = CoreAudio.DefaultSpeakers(out var nowId);
            CoreAudio.Release(ref now);
            return nowId == id;
        }

        public bool Read(float[] ring, ref int filled)
        {
            while (true)
            {
                uint packet;
                if (((delegate* unmanaged[Stdcall]<nint, uint*, int>)CoreAudio.Method(capture, 5))(capture, &packet) < 0) return false;
                if (packet == 0) return true;
                byte* data; uint frames, flags; ulong position, clock;
                if (((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, ulong*, ulong*, int>)CoreAudio.Method(capture, 3))(capture, &data, &frames, &flags, &position, &clock) < 0) return false;
                int n = (int)Math.Min(frames, (uint)ring.Length);
                Array.Copy(ring, n, ring, 0, ring.Length - n);
                for (int i = 0; i < n; i++)
                {
                    float sum = 0;
                    if ((flags & 2) == 0) // otherwise silence
                        for (int c = 0; c < channels; c++)
                        {
                            byte* at = data + ((long)(frames - n + i) * channels + c) * bytes;
                            sum += floats ? *(float*)at : *(short*)at / 32768f;
                        }
                    ring[ring.Length - n + i] = sum / channels;
                }
                filled = Math.Min(ring.Length, filled + n);
                if (((delegate* unmanaged[Stdcall]<nint, uint, int>)CoreAudio.Method(capture, 4))(capture, frames) < 0) return false;
            }
        }

        public void Dispose()
        {
            if (client != 0) ((delegate* unmanaged[Stdcall]<nint, int>)CoreAudio.Method(client, 11))(client);
            CoreAudio.Release(ref capture);
            CoreAudio.Release(ref client);
            CoreAudio.Release(ref device);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct WaveFormat { public ushort Tag, Channels; public int Rate, BytesPerSecond; public ushort Align, Bits, Size; }
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct WaveFormatExtensible { public WaveFormat Format; public ushort Valid; public uint Mask; public Guid SubFormat; }
    }
}

/// <summary>Turns sound into loudness per band, on a pitch scale: equal steps for equal musical intervals, as the ear hears them.</summary>
sealed class Spectrum
{
    const double Lowest = 40, Highest = 16000, Range = 42; // Hz, Hz, and decibels between the loudest band and silence

    readonly int size;
    readonly float[] hann;
    readonly Complex[] work;
    double loudest = -60; // dB, falls slowly so quiet songs still fill the bars

    public Spectrum(int size)
    {
        this.size = size;
        hann = Enumerable.Range(0, size).Select(i => (float)(.5 - .5 * Math.Cos(2 * Math.PI * i / (size - 1)))).ToArray();
        work = new Complex[size];
    }

    public void Analyze(float[] samples, int filled, int rate, float[] bands)
    {
        if (filled < size) { Array.Clear(bands); return; }
        for (int i = 0; i < size; i++) work[i] = new(samples[i] * hann[i], 0);
        Fft(work);

        int count = bands.Length;
        double top = -200;
        var level = new double[count];
        for (int b = 0; b < count; b++)
        {
            double from = Lowest * Math.Pow(Highest / Lowest, (double)b / count), to = Lowest * Math.Pow(Highest / Lowest, (double)(b + 1) / count);
            int first = Math.Max(1, (int)(from * size / rate)), last = Math.Max(first, Math.Min(size / 2 - 1, (int)(to * size / rate)));
            double energy = 0;
            for (int k = first; k <= last; k++) energy = Math.Max(energy, work[k].Magnitude);
            level[b] = 20 * Math.Log10(energy / size + 1e-12) + 3 * Math.Log2(from / Lowest); // high notes carry less energy: lift them a little
            top = Math.Max(top, level[b]);
        }
        loudest = top > loudest ? top : Math.Max(top, loudest - .15); // follows a louder song at once, a quieter one over seconds
        bool silent = loudest < -95;
        for (int b = 0; b < count; b++) bands[b] = silent ? 0 : (float)Math.Clamp((level[b] - (loudest - Range)) / Range, 0, 1);
    }

    static void Fft(Complex[] a)
    {
        int n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (a[i], a[j]) = (a[j], a[i]);
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / len);
            for (int i = 0; i < n; i += len)
            {
                Complex w = 1;
                for (int k = 0; k < len / 2; k++)
                {
                    var u = a[i + k];
                    var v = a[i + k + len / 2] * w;
                    a[i + k] = u + v;
                    a[i + k + len / 2] = u - v;
                    w *= step;
                }
            }
        }
    }
}

/// <summary>Watches the volume of the default speakers. Used from the player's thread only.</summary>
sealed unsafe class VolumeWatch : IDisposable
{
    nint device, volume;
    string id = "";
    long checkAt;
    (float Level, bool Muted)? last;

    /// <summary>True when the volume or mute changed since the last look; a change of speakers is not one.</summary>
    public bool Changed(out float level, out bool muted)
    {
        (level, muted) = (0, false);
        long now = Environment.TickCount64;
        if (now >= checkAt)
        {
            checkAt = now + 2000;
            nint current = CoreAudio.DefaultSpeakers(out var currentId);
            if (currentId != id || volume == 0)
            {
                Dispose();
                (device, id, last) = (current, currentId, null);
                if (device != 0) CoreAudio.Activate(device, CoreAudio.EndpointVolume, out volume);
            }
            else CoreAudio.Release(ref current);
        }
        if (volume == 0) return false;
        float l;
        int m;
        if (((delegate* unmanaged[Stdcall]<nint, float*, int>)CoreAudio.Method(volume, 9))(volume, &l) < 0
            || ((delegate* unmanaged[Stdcall]<nint, int*, int>)CoreAudio.Method(volume, 15))(volume, &m) < 0)
        {
            Dispose();
            return false;
        }
        var state = (l, m != 0);
        bool changed = last != null && last != state;
        last = state;
        (level, muted) = state;
        return changed;
    }

    public void Dispose()
    {
        CoreAudio.Release(ref volume);
        CoreAudio.Release(ref device);
        id = "";
    }
}

/// <summary>The few Windows Core Audio calls PrismKeys needs; numbers are positions in the interfaces' method tables (mmdeviceapi.h, audioclient.h, endpointvolume.h).</summary>
static unsafe class CoreAudio
{
    public static readonly Guid AudioClient = new("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");
    public static readonly Guid CaptureClient = new("c8adbd64-e71e-48a0-a4de-185c395cd317");
    public static readonly Guid EndpointVolume = new("5cdf2c82-841e-4546-9722-0cf74078229a");

    [ThreadStatic] static bool started;

    public static void Start()
    {
        if (started) return;
        CoInitializeEx(0, 0); // the thread's own apartment, or the one it already has
        started = true;
    }

    /// <summary>The speakers Windows plays to now, with their id; zero if there are none.</summary>
    public static nint DefaultSpeakers(out string id)
    {
        Start();
        id = "";
        var clsid = new Guid("bcde0395-e52f-467c-8e3d-c4579291692e");
        var iid = new Guid("a95664d2-9614-4f35-a746-de8db63617e6");
        if (CoCreateInstance(ref clsid, 0, 1, ref iid, out nint enumerator) < 0) return 0;
        nint device = 0;
        try
        {
            if (((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Method(enumerator, 4))(enumerator, 0, 0, &device) < 0) return 0;
            nint text = 0;
            if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(device, 5))(device, &text) >= 0 && text != 0)
            {
                id = Marshal.PtrToStringUni(text) ?? "";
                Marshal.FreeCoTaskMem(text);
            }
            return device;
        }
        finally { Release(ref enumerator); }
    }

    public static bool Activate(nint device, Guid kind, out nint made)
    {
        nint found = 0;
        bool ok = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)Method(device, 3))(device, &kind, 0x17, 0, &found) >= 0;
        made = found;
        return ok;
    }

    public static void* Method(nint of, int at) => (*(void***)of)[at];

    public static void Release(ref nint item)
    {
        if (item != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Method(item, 2))(item);
        item = 0;
    }

    [DllImport("ole32")] static extern int CoInitializeEx(nint reserved, uint model);
    [DllImport("ole32")] static extern int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid, out nint made);
}

using System.IO;
using System.Runtime.InteropServices;

namespace PrismKeys;

/// <summary>
/// Turns a GIF or a video into an animation: the middle of each picture, cut to the keyboard's shape, and every key takes
/// the average colour of its part. Videos are read with Windows' own decoders (Media Foundation), so what Windows plays works.
/// </summary>
public static class MediaImport
{
    public static readonly string[] Videos = { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv" };
    const int VideoFrameMs = 50, SlowestVideoFrameMs = 100, DefaultGifDelay = 100;

    public static bool Handles(string path) => Path.GetExtension(path).ToLowerInvariant() is var e && (e == ".gif" || Videos.Contains(e));

    /// <summary>May take a while for a long video: call it away from the window's thread.</summary>
    public static Animation Load(string path, CancellationToken stop = default)
    {
        var a = Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase) ? FromGif(path) : FromVideo(path, stop);
        var name = Path.GetFileNameWithoutExtension(path).Trim();
        a.Name = name.Length == 0 ? Lang.T("Animation", "Animație") : name.Length > 60 ? name[..60] : name;
        return a;
    }

    // ---- GIF

    static Animation FromGif(string path)
    {
        var layout = Keys.Current;
        using var stream = File.OpenRead(path);
        var decoder = new System.Windows.Media.Imaging.GifBitmapDecoder(stream, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        int count = decoder.Frames.Count;
        if (count == 0) throw new InvalidDataException(Lang.T("The GIF has no pictures.", "GIF-ul nu conține imagini."));
        int width = Number(decoder.Metadata, "/logscrdesc/Width", decoder.Frames[0].PixelWidth), height = Number(decoder.Metadata, "/logscrdesc/Height", decoder.Frames[0].PixelHeight);
        if (width <= 0 || height <= 0 || (long)width * height > 50_000_000) throw new InvalidDataException(Lang.T("The GIF has an odd size.", "GIF-ul are o mărime ciudată."));

        // Each picture of a GIF may cover only part of it and say what happens to it afterwards, so they are put together here
        var canvas = new byte[width * height * 4];
        var delays = new int[count];
        var pictures = new List<Rgb[]>();
        var crop = Sample.Middle(layout, width, height);
        for (int f = 0; f < count; f++)
        {
            var frame = decoder.Frames[f];
            var meta = frame.Metadata as System.Windows.Media.Imaging.BitmapMetadata;
            int left = Number(meta, "/imgdesc/Left", 0), top = Number(meta, "/imgdesc/Top", 0), disposal = Number(meta, "/grctlext/Disposal", 0);
            delays[f] = Number(meta, "/grctlext/Delay", 0) * 10;
            var bgra = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var pixels = new byte[w * h * 4];
            bgra.CopyPixels(pixels, w * 4, 0);
            var before = disposal == 3 ? (byte[])canvas.Clone() : null;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int cx = left + x, cy = top + y, from = (y * w + x) * 4;
                    if (cx >= width || cy >= height || pixels[from + 3] < 128) continue; // see-through: what was there stays
                    int to = (cy * width + cx) * 4;
                    (canvas[to], canvas[to + 1], canvas[to + 2], canvas[to + 3]) = (pixels[from], pixels[from + 1], pixels[from + 2], 255);
                }
            pictures.Add(Sample.Keys(layout, canvas.AsSpan((crop.Y * width + crop.X) * 4), crop.Width, crop.Height, width * 4));
            if (disposal == 2) // back to nothing where this picture was
                for (int y = top; y < Math.Min(height, top + h); y++) Array.Clear(canvas, (y * width + left) * 4, Math.Max(0, Math.Min(w, width - left)) * 4);
            else if (before != null) canvas = before;
        }
        for (int i = 0; i < count; i++) if (delays[i] < 20) delays[i] = DefaultGifDelay; // as browsers do: 0 and 10 ms mean "as fast as allowed"

        int total = delays.Sum(), frameMs = FrameMsFor(total, delays.Min());
        var frames = new List<Rgb[]>();
        for (int t = 0, source = 0, ends = delays[0]; t < total && frames.Count < Animation.MaxFrames; t += frameMs)
        {
            while (t >= ends && source < count - 1) ends += delays[++source];
            frames.Add(pictures[source]);
        }
        return Animation.FromFrames(layout, frames, frameMs, smooth: false);
    }

    static int Number(System.Windows.Media.ImageMetadata? metadata, string query, int fallback)
    {
        try
        {
            return (metadata as System.Windows.Media.Imaging.BitmapMetadata)?.GetQuery(query) switch
            {
                ushort u => u, byte b => b, int i => i, uint u => (int)u, _ => fallback,
            };
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidOperationException) { return fallback; }
    }

    /// <summary>A frame length the player allows, short enough for the source and long enough to fit it all.</summary>
    static int FrameMsFor(int totalMs, int shortestMs) =>
        Math.Clamp(Math.Max(Math.Min(shortestMs, VideoFrameMs * 2), (int)Math.Ceiling(totalMs / (double)Animation.MaxFrames)), Animation.MinFrameMs, Animation.MaxFrameMs);

    // ---- video

    static unsafe Animation FromVideo(string path, CancellationToken stop)
    {
        var layout = Keys.Current; // the keyboard may change before a long video is read
        Media.Check(MFStartup(0x20070, 0), "Media Foundation");
        nint attributes = 0, reader = 0, wanted = 0;
        try
        {
            Media.Check(MFCreateAttributes(out attributes, 1), "attributes");
            Media.SetUInt32(attributes, Media.EnableAdvancedProcessing, 1); // lets Windows turn any video into small plain RGB pictures
            int opened = MFCreateSourceReaderFromURL(path, attributes, out reader);
            if (opened < 0) throw new InvalidDataException(Lang.T("Windows cannot play this video.", "Windows nu poate reda acest video."));

            ((delegate* unmanaged[Stdcall]<nint, uint, int, int>)Media.Method(reader, 4))(reader, Media.AllStreams, 0);
            if (((delegate* unmanaged[Stdcall]<nint, uint, int, int>)Media.Method(reader, 4))(reader, Media.FirstVideo, 1) < 0)
                throw new InvalidDataException(Lang.T("The file has no video.", "Fișierul nu conține video."));
            Media.Check(MFCreateMediaType(out wanted), "media type");
            Media.SetGuid(wanted, Media.MajorType, Media.Video);
            Media.SetGuid(wanted, Media.SubType, Media.Rgb32);
            var (fullWidth, fullHeight) = Media.NativeSize(reader);
            if (fullWidth > 0 && fullHeight > 0) // only enough pixels for the averages: much less work for every picture
            {
                int smallWidth = Math.Min(fullWidth, 384) & ~1, smallHeight = Math.Max(2, (int)Math.Round(smallWidth * (double)fullHeight / fullWidth) & ~1);
                Media.SetUInt64(wanted, Media.FrameSize, ((ulong)smallWidth << 32) | (uint)smallHeight);
            }
            if (((delegate* unmanaged[Stdcall]<nint, uint, nint, nint, int>)Media.Method(reader, 7))(reader, Media.FirstVideo, 0, wanted) < 0)
                throw new InvalidDataException(Lang.T("Windows cannot play this video.", "Windows nu poate reda acest video."));

            long length = Media.Duration(reader); // 100 ns units, 0 if unknown
            int frameMs = length > 0 ? Math.Clamp((int)Math.Ceiling(length / 10_000.0 / Animation.MaxFrames), VideoFrameMs, SlowestVideoFrameMs) : VideoFrameMs;
            var frames = new List<Rgb[]>();
            var (width, height, stride) = Media.Size(reader);
            Rgb[]? last = null;
            while (frames.Count < Animation.MaxFrames)
            {
                stop.ThrowIfCancellationRequested();
                uint stream, flags;
                long time;
                nint sample = 0;
                Media.Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint*, uint*, long*, nint*, int>)Media.Method(reader, 9))(reader, Media.FirstVideo, 0, &stream, &flags, &time, &sample), "reading the video");
                if ((flags & 0x20) != 0) (width, height, stride) = Media.Size(reader); // the picture changed size
                if (sample != 0)
                {
                    try
                    {
                        if (frames.Count * frameMs * 10_000L <= time + frameMs * 5_000L) // this picture is due: take it, and repeat it over a gap
                        {
                            last = Media.Colors(layout, sample, width, height, stride) ?? last;
                            while (last != null && frames.Count * frameMs * 10_000L <= time + frameMs * 5_000L && frames.Count < Animation.MaxFrames) frames.Add(last);
                        }
                    }
                    finally { Media.Release(ref sample); }
                }
                if ((flags & 2) != 0) break; // the end
            }
            if (frames.Count == 0) throw new InvalidDataException(Lang.T("No pictures could be read from the video.", "Nu am putut citi imagini din video."));
            return Animation.FromFrames(layout, frames, frameMs, smooth: true);
        }
        finally
        {
            Media.Release(ref wanted);
            Media.Release(ref reader);
            Media.Release(ref attributes);
            MFShutdown();
        }
    }

    /// <summary>Picture helpers shared by both kinds.</summary>
    static class Sample
    {
        /// <summary>The largest part from the middle with the keyboard's shape.</summary>
        public static System.Drawing.Rectangle Middle(KeyLayout layout, int width, int height)
        {
            double shape = layout.Width / layout.Height;
            if (width >= height * shape) { int w = (int)Math.Round(height * shape); return new((width - w) / 2, 0, Math.Max(1, w), height); }
            int h = (int)Math.Round(width / shape);
            return new(0, (height - h) / 2, width, Math.Max(1, h));
        }

        public static Rgb[] Keys(KeyLayout layout, ReadOnlySpan<byte> pixels, int width, int height, int stride)
        {
            var light = new double[layout.All.Length * 3];
            ScreenReader.Average(pixels, width, height, stride, layout, light);
            var colors = new Rgb[layout.All.Length];
            for (int i = 0; i < colors.Length; i++) colors[i] = new(Byte(light[i * 3]), Byte(light[i * 3 + 1]), Byte(light[i * 3 + 2]));
            return colors;
        }

        static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
    }

    /// <summary>The Media Foundation calls used here; numbers are positions in the interfaces' method tables (mfobjects.h, mfreadwrite.h).</summary>
    static unsafe class Media
    {
        public const uint FirstVideo = 0xFFFFFFFC, AllStreams = 0xFFFFFFFE, MediaSource = 0xFFFFFFFF;
        public static readonly Guid EnableAdvancedProcessing = new("0f81da2c-b537-4672-a8b2-a681b17307a3");
        public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        public static readonly Guid SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        public static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
        public static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
        public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
        static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        static readonly Guid DurationKey = new("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

        public static void* Method(nint of, int at) => (*(void***)of)[at];

        public static void Release(ref nint item)
        {
            if (item != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Method(item, 2))(item);
            item = 0;
        }

        public static void Check(int result, string what)
        {
            if (result < 0) throw new InvalidDataException($"{Lang.T("The video could not be read", "Video-ul nu a putut fi citit")} ({what}, 0x{result:X8}).");
        }

        public static void SetUInt32(nint attributes, Guid key, uint value) =>
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Method(attributes, 21))(attributes, &key, value), "setting");

        public static void SetGuid(nint attributes, Guid key, Guid value) =>
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Method(attributes, 24))(attributes, &key, &value), "setting");

        public static void SetUInt64(nint attributes, Guid key, ulong value) =>
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Method(attributes, 22))(attributes, &key, value), "setting");

        /// <summary>The video's own picture size, or zeros if unknown.</summary>
        public static (int Width, int Height) NativeSize(nint reader)
        {
            nint type = 0;
            if (((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Method(reader, 5))(reader, FirstVideo, 0, &type) < 0) return (0, 0);
            try
            {
                ulong size;
                var key = FrameSize;
                return ((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Method(type, 8))(type, &key, &size) < 0 ? (0, 0) : ((int)(size >> 32), (int)(uint)size);
            }
            finally { Release(ref type); }
        }

        public static (int Width, int Height, int Stride) Size(nint reader)
        {
            nint type = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(reader, 6))(reader, FirstVideo, &type), "picture format");
            try
            {
                ulong size;
                var key = FrameSize;
                Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Method(type, 8))(type, &key, &size), "picture size");
                int width = (int)(size >> 32), height = (int)(uint)size;
                uint stride;
                key = DefaultStride;
                bool known = ((delegate* unmanaged[Stdcall]<nint, Guid*, uint*, int>)Method(type, 7))(type, &key, &stride) >= 0;
                return (width, height, known ? (int)stride : width * 4);
            }
            finally { Release(ref type); }
        }

        public static long Duration(nint reader)
        {
            var value = stackalloc byte[24]; // PROPVARIANT: type, then the value at 8
            new Span<byte>(value, 24).Clear();
            var key = DurationKey;
            if (((delegate* unmanaged[Stdcall]<nint, uint, Guid*, void*, int>)Method(reader, 12))(reader, MediaSource, &key, value) < 0) return 0;
            return *(ushort*)value == 21 ? *(long*)(value + 8) : 0; // VT_UI8
        }

        /// <summary>The key colours of one decoded picture, or null if it is not the size it should be.</summary>
        public static Rgb[]? Colors(KeyLayout layout, nint sample, int width, int height, int stride)
        {
            nint buffer = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(sample, 41))(sample, &buffer), "picture");
            try
            {
                byte* data;
                uint most, used;
                Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Method(buffer, 3))(buffer, &data, &most, &used), "picture");
                try
                {
                    int rowBytes = Math.Abs(stride);
                    if (width <= 0 || height <= 0 || rowBytes < width * 4 || used < (long)rowBytes * height) return null;
                    var crop = Sample.Middle(layout, width, height);
                    var whole = new ReadOnlySpan<byte>(data, rowBytes * height);
                    if (stride < 0) // bottom row first: turn it the right way up
                    {
                        var upright = new byte[rowBytes * height];
                        for (int y = 0; y < height; y++) whole.Slice((height - 1 - y) * rowBytes, rowBytes).CopyTo(upright.AsSpan(y * rowBytes));
                        whole = upright;
                    }
                    return Sample.Keys(layout, whole[(crop.Y * rowBytes + crop.X * 4)..], crop.Width, crop.Height, rowBytes);
                }
                finally { ((delegate* unmanaged[Stdcall]<nint, int>)Method(buffer, 4))(buffer); }
            }
            finally { Release(ref buffer); }
        }
    }

    [DllImport("mfplat")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat")] static extern int MFShutdown();
    [DllImport("mfplat")] static extern int MFCreateAttributes(out nint attributes, uint size);
    [DllImport("mfplat")] static extern int MFCreateMediaType(out nint type);
    [DllImport("mfreadwrite", CharSet = CharSet.Unicode)] static extern int MFCreateSourceReaderFromURL(string url, nint attributes, out nint reader);
}

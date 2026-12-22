using System.Runtime.InteropServices;

namespace PrismKeys;

/// <summary>
/// Reads the main screen through Windows' Desktop Duplication, which also sees most full-screen games.
/// The graphics card shrinks the picture, so only a few hundred pixels a side reach the processor, and nothing at all while the screen stands still.
/// The calls go straight to the Direct3D interfaces; the numbers are positions in their method tables (dxgi1_2.h, d3d11.h).
/// </summary>
sealed unsafe class DesktopDuplication : IDisposable
{
    public enum Result { New, Unchanged, Lost }

    const uint SmallestWidth = 200;
    const int WaitTimeout = unchecked((int)0x887A0027), StillDrawing = unchecked((int)0x887A000A);
    const uint Typeless = 90, Plain = 87, Srgb = 91; // B8G8R8A8; shrinking through the sRGB view averages light, as the eye would

    nint device, context, duplication, shrinking, view, small;
    uint level, width, height;

    DesktopDuplication() { }

    /// <summary>Null when Windows or the graphics card does not allow it right now.</summary>
    public static DesktopDuplication? Start()
    {
        var made = new DesktopDuplication();
        try { if (made.Open()) return made; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        made.Dispose();
        return null;
    }

    bool Open()
    {
        nint factory = 0, adapter = 0, output = 0, output1 = 0;
        try
        {
            if (CreateDXGIFactory1(new Guid("770aae78-f26f-4dba-a829-253c83d1b387"), out factory) < 0) return false;
            for (uint a = 0; output == 0; a++)
            {
                Release(ref adapter);
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(factory, 7))(factory, a, &adapter) < 0) return false;
                output = MainOutput(adapter);
            }
            if (D3D11CreateDevice(adapter, 0, 0, 0x20, 0, 0, 7, out device, out _, out context) < 0) return false;
            if (!Query(output, new Guid("00cddea8-939b-4b83-a340-a685226666cc"), out output1)) return false;
            fixed (nint* to = &duplication) if (((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Method(output1, 22))(output1, device, to) < 0) return false;

            var about = new DuplicationInfo();
            ((delegate* unmanaged[Stdcall]<nint, DuplicationInfo*, void>)Method(duplication, 7))(duplication, &about);
            if (about.Rotation > 1 || about.Width == 0 || about.Height == 0) return false; // the picture of a turned screen comes unturned: leave it to the other way

            while (about.Width >> (int)(level + 1) >= SmallestWidth && about.Height >> (int)(level + 1) > 0) level++;
            (width, height) = (about.Width >> (int)level, about.Height >> (int)level);
            var large = new TextureInfo { Width = about.Width, Height = about.Height, Levels = level + 1, Count = 1, Format = Typeless, Samples = 1, Bind = 0x28, Misc = 1 };
            var little = new TextureInfo { Width = width, Height = height, Levels = 1, Count = 1, Format = Typeless, Samples = 1, Usage = 3, Access = 0x20000 };
            var look = new ViewInfo { Format = Srgb, Kind = 4, Levels = uint.MaxValue };
            fixed (nint* s = &shrinking, l = &small, v = &view)
            {
                var texture = (delegate* unmanaged[Stdcall]<nint, TextureInfo*, void*, nint*, int>)Method(device, 5);
                return texture(device, &large, null, s) >= 0 && texture(device, &little, null, l) >= 0
                    && ((delegate* unmanaged[Stdcall]<nint, nint, ViewInfo*, nint*, int>)Method(device, 7))(device, shrinking, &look, v) >= 0;
            }
        }
        finally
        {
            Release(ref output1);
            Release(ref output);
            Release(ref adapter);
            Release(ref factory);
        }
    }

    /// <summary>The output showing the main screen, which always starts at 0, 0; or zero if another card shows it.</summary>
    static nint MainOutput(nint adapter)
    {
        for (uint o = 0; ; o++)
        {
            nint output = 0;
            if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(adapter, 7))(adapter, o, &output) < 0) return 0;
            var about = new OutputInfo();
            if (((delegate* unmanaged[Stdcall]<nint, OutputInfo*, int>)Method(output, 7))(output, &about) >= 0 && about.Attached != 0 && about.Left == 0 && about.Top == 0) return output;
            Release(ref output);
        }
    }

    /// <summary>Waits up to the given time for the screen to change. Lost means Windows took it back, as when a game goes full screen: start again.</summary>
    public Result Read(uint wait, KeyLayout layout, double[] colors)
    {
        var frame = new FrameInfo();
        nint resource = 0;
        int got = ((delegate* unmanaged[Stdcall]<nint, uint, FrameInfo*, nint*, int>)Method(duplication, 8))(duplication, wait, &frame, &resource);
        if (got == WaitTimeout) return Result.Unchanged;
        if (got < 0) return Result.Lost;

        bool changed = frame.Presented != 0; // otherwise only the mouse moved
        var copy = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, void*, void>)Method(context, 46);
        if (changed)
        {
            changed = Query(resource, new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"), out nint picture);
            if (changed) copy(context, shrinking, 0, 0, 0, 0, picture, 0, null);
            Release(ref picture);
        }
        Release(ref resource);
        if (((delegate* unmanaged[Stdcall]<nint, int>)Method(duplication, 14))(duplication) < 0) return Result.Lost;
        if (!changed) return Result.Unchanged;

        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Method(context, 54))(context, view);
        copy(context, small, 0, 0, 0, 0, shrinking, level, null);

        ((delegate* unmanaged[Stdcall]<nint, void>)Method(context, 111))(context); // hand the work over now, not when more has gathered

        var map = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, Mapped*, int>)Method(context, 14);
        var pixels = new Mapped();
        int ready;
        for (int tries = 0; (ready = map(context, small, 0, 1, 0x100000, &pixels)) == StillDrawing && tries < 200; tries++) Thread.Sleep(1); // rest instead of holding the processor
        if (ready == StillDrawing) return Result.Unchanged;
        if (ready < 0) return Result.Lost;
        ScreenReader.Average(new ReadOnlySpan<byte>((void*)pixels.Data, (int)(pixels.Row * height)), (int)width, (int)height, (int)pixels.Row, layout, colors);
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Method(context, 15))(context, small, 0);
        return Result.New;
    }

    public void Dispose()
    {
        Release(ref view);
        Release(ref small);
        Release(ref shrinking);
        Release(ref duplication);
        Release(ref context);
        Release(ref device);
    }

    static void* Method(nint of, int at) => (*(void***)of)[at];

    static bool Query(nint from, Guid kind, out nint to)
    {
        nint found = 0;
        int ok = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Method(from, 0))(from, &kind, &found);
        to = found;
        return ok >= 0;
    }

    static void Release(ref nint item)
    {
        if (item != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Method(item, 2))(item);
        item = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TextureInfo { public uint Width, Height, Levels, Count, Format, Samples, Quality, Usage, Bind, Access, Misc; }
    [StructLayout(LayoutKind.Sequential)]
    struct ViewInfo { public uint Format, Kind, First, Levels, Unused1, Unused2; }
    [StructLayout(LayoutKind.Sequential)]
    struct DuplicationInfo { public uint Width, Height, RateTop, RateBottom, Format, Lines, Scaling, Rotation; public int InMemory; }
    [StructLayout(LayoutKind.Sequential)]
    struct FrameInfo { public long Presented, MouseMoved; public uint Frames; public int Merged, Masked, MouseX, MouseY, MouseShown; public uint Extra, Shape; }
    [StructLayout(LayoutKind.Sequential)]
    struct OutputInfo { public fixed char Name[32]; public int Left, Top, Right, Bottom, Attached, Rotation; public nint Monitor; }
    [StructLayout(LayoutKind.Sequential)]
    struct Mapped { public nint Data; public uint Row, Depth; }

    [DllImport("dxgi")] static extern int CreateDXGIFactory1(in Guid kind, out nint factory);
    [DllImport("d3d11")] static extern int D3D11CreateDevice(nint adapter, int driver, nint software, uint flags, nint levels, uint levelCount, uint version, out nint device, out int level, out nint context);
}

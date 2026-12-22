using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PrismKeys;

/// <summary>
/// The F75's lighting channel over the cable (258A:010C, 520-byte feature report 06).
/// Only two commands are ever sent: the model query, and live colour frames, which the keyboard does not store.
/// When frames stop, the keyboard returns to its own effect.
/// </summary>
public sealed class Device : IDisposable
{
    const int ReportLength = 520, LedCount = 126;
    static readonly byte[] Model = { 3, 0, 0, 0, 0, 0xCD };

    readonly SafeFileHandle handle;
    readonly byte[] packet = new byte[ReportLength];

    Device(SafeFileHandle handle)
    {
        this.handle = handle;
        new byte[] { 0x06, 0x08, 0x00, 0x00, 0x01, 0x00, 0x7A, 0x01 }.CopyTo(packet, 0);
    }

    /// <summary>Returns null when no F75 answers on the cable.</summary>
    public static Device? TryOpen()
    {
        foreach (var path in InterfacePaths())
        {
            var h = CreateFile(path, 0xC0000000, 3, 0, 3, 0, 0);
            if (h.IsInvalid) { h.Dispose(); continue; }
            var device = new Device(h);
            try
            {
                if (IsLightingChannel(h) && device.IsF75()) return device;
            }
            catch (Win32Exception) { }
            device.Dispose();
        }
        return null;
    }

    public void Send(KeyLayout layout, ReadOnlySpan<Rgb> colors)
    {
        foreach (var (id, led) in AulaModel.F75.Leds)
        {
            int i = layout.IndexOf(id), at = 8 + led * 3;
            if (i < 0) continue;
            (packet[at], packet[at + 1], packet[at + 2]) = (colors[i].R, colors[i].G, colors[i].B);
        }
        SetFeature(packet);
    }

    bool IsF75()
    {
        var ask = new byte[ReportLength];
        new byte[] { 0x06, 0x82, 0x01, 0x00, 0x01, 0x00, 0x06, 0x00 }.CopyTo(ask, 0);
        SetFeature(ask);
        Thread.Sleep(20);
        var reply = new byte[ReportLength];
        reply[0] = 0x06;
        if (!HidD_GetFeature(handle, reply, ReportLength)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return reply.AsSpan(8, 6).SequenceEqual(Model);
    }

    /// <summary>A busy keyboard can refuse a packet; the vendor software also tries 3 times, 200 ms apart.</summary>
    void SetFeature(byte[] data)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (HidD_SetFeature(handle, data, data.Length)) return;
            int error = Marshal.GetLastWin32Error();
            if (attempt == 3) throw new Win32Exception(error);
            Thread.Sleep(200);
        }
    }

    public void Dispose() => handle.Dispose();

    static bool IsLightingChannel(SafeFileHandle h)
    {
        if (!HidD_GetPreparsedData(h, out nint data)) return false;
        try
        {
            var caps = new ushort[64]; // HIDP_CAPS: usage, usage page, input, output, feature length, ...
            HidP_GetCaps(data, caps);
            return caps[1] == 0xFF00 && caps[4] == ReportLength;
        }
        finally { HidD_FreePreparsedData(data); }
    }

    static List<string> InterfacePaths()
    {
        var paths = new List<string>();
        HidD_GetHidGuid(out var guid);
        nint set = SetupDiGetClassDevs(ref guid, null, 0, 0x12); // present | device interface
        if (set == -1) return paths;
        try
        {
            var item = new InterfaceData { Size = Marshal.SizeOf<InterfaceData>() };
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, 0, ref guid, i, ref item); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref item, 0, 0, out int size, 0);
                nint detail = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(detail, nint.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref item, detail, size, out _, 0)) continue;
                    var path = Marshal.PtrToStringUni(detail + 4)!;
                    if (path.Contains("vid_258a&pid_010c&mi_01", StringComparison.OrdinalIgnoreCase)) paths.Add(path);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return paths;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct InterfaceData { public int Size; public Guid Class; public int Flags; public nint Reserved; }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [DllImport("hid")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_SetFeature(SafeFileHandle h, byte[] data, int length);
    [DllImport("hid", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetFeature(SafeFileHandle h, byte[] data, int length);
    [DllImport("hid")] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetPreparsedData(SafeFileHandle h, out nint data);
    [DllImport("hid")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid")] static extern int HidP_GetCaps(nint data, [Out] ushort[] caps);
    [DllImport("setupapi", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")]
    static extern nint SetupDiGetClassDevs(ref Guid guid, string? enumerator, nint parent, int flags);
    [DllImport("setupapi")]
    static extern bool SetupDiEnumDeviceInterfaces(nint set, nint info, ref Guid guid, int index, ref InterfaceData data);
    [DllImport("setupapi", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
    static extern bool SetupDiGetDeviceInterfaceDetail(nint set, ref InterfaceData data, nint detail, int size, out int needed, nint info);
    [DllImport("setupapi")] static extern bool SetupDiDestroyDeviceInfoList(nint set);
}

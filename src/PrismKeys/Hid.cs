using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PrismKeys;

/// <summary>One channel of a USB device, as Windows lists it. Looking at the list sends nothing to the device.</summary>
public sealed record HidInfo(string Path, int Vendor, int Product, int UsagePage, int Usage, int InputLength, int OutputLength, int FeatureLength, string Name = "", string Serial = "");

/// <summary>One field of a feature report: which report it is in and how many of it there are.</summary>
public sealed record HidField(int Report, int Group, int Usage, int Bits, int Count);

/// <summary>An open channel. All calls throw Win32Exception or IOException when the device is gone.</summary>
public interface IHidPort : IDisposable
{
    void SetFeature(byte[] report);
    void GetFeature(byte[] report);
    void Write(byte[] report);
    /// <returns>The next report, or null if none came in time.</returns>
    byte[]? Read(int milliseconds);
}

/// <summary>Everything that touches Windows' list of USB devices. The checks put their own devices here.</summary>
public static class Hid
{
    internal static Func<IReadOnlyList<HidInfo>> List = Windows;
    internal static Func<HidInfo, bool, IHidPort?> Open = (info, waits) => HidPort.TryOpen(info, waits);
    internal static Func<HidInfo, int, IReadOnlyList<HidField>> Fields = FieldsOf;

    /// <summary>Makers whose names are read, and the two standard ways of controlling lights.</summary>
    static bool WantsName(HidInfo d) => d.Vendor is 0x1532 or 0x1038 or 0x046D || (d.UsagePage, d.Usage) is (0x59, 1) or (0xFF60, 0x61);

    static IReadOnlyList<HidInfo> Windows()
    {
        var found = new List<HidInfo>();
        foreach (var path in Paths())
        {
            using var h = CreateFile(path, 0, 3, 0, 3, 0, 0); // no access asked for: only what Windows itself knows about the device
            if (h.IsInvalid) continue;
            var ids = new Attributes { Size = Marshal.SizeOf<Attributes>() };
            if (!HidD_GetAttributes(h, ref ids) || !HidD_GetPreparsedData(h, out nint data)) continue;
            var caps = new ushort[64]; // HIDP_CAPS: usage, usage page, input, output, feature length, ...
            try { HidP_GetCaps(data, caps); }
            finally { HidD_FreePreparsedData(data); }
            var info = new HidInfo(path, ids.Vendor, ids.Product, caps[1], caps[0], caps[2], caps[3], caps[4]);
            if (WantsName(info)) info = info with { Name = Text(h, HidD_GetProductString), Serial = Text(h, HidD_GetSerialNumberString) };
            found.Add(info);
        }
        return found;
    }

    static string Text(SafeFileHandle h, Func<SafeFileHandle, byte[], int, bool> read)
    {
        var bytes = new byte[254];
        return read(h, bytes, bytes.Length) ? System.Text.Encoding.Unicode.GetString(bytes).Split('\0')[0].Trim() : "";
    }

    static List<string> Paths()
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
                    if (SetupDiGetDeviceInterfaceDetail(set, ref item, detail, size, out _, 0)) paths.Add(Marshal.PtrToStringUni(detail + 4)!);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return paths;
    }

    /// <summary>What is in the feature reports of a device, on one usage page.</summary>
    static IReadOnlyList<HidField> FieldsOf(HidInfo info, int page)
    {
        var found = new List<HidField>();
        using var h = CreateFile(info.Path, 0, 3, 0, 3, 0, 0);
        if (h.IsInvalid || !HidD_GetPreparsedData(h, out nint data)) return found;
        try
        {
            const int Size = 72; // HIDP_VALUE_CAPS and HIDP_BUTTON_CAPS start alike
            foreach (var read in new Func<int, byte[], ushort[], nint, int>[] { HidP_GetValueCaps, HidP_GetButtonCaps })
            {
                var bytes = new byte[512 * Size];
                var count = new ushort[] { 512 };
                if (read(2, bytes, count, data) != 0x110000) continue; // 2: feature reports; HIDP_STATUS_SUCCESS
                for (int i = 0; i < count[0]; i++)
                {
                    int U16(int at) => BitConverter.ToUInt16(bytes, i * Size + at);
                    if (U16(0) == page) found.Add(new(bytes[i * Size + 2], U16(8), U16(56), read == HidP_GetButtonCaps ? 1 : U16(18), read == HidP_GetButtonCaps ? 1 : U16(20)));
                }
            }
        }
        finally { HidD_FreePreparsedData(data); }
        return found;
    }

    [StructLayout(LayoutKind.Sequential)] struct InterfaceData { public int Size; public Guid Class; public int Flags; public nint Reserved; }
    [StructLayout(LayoutKind.Sequential)] struct Attributes { public int Size; public ushort Vendor, Product, Version; }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    internal static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [DllImport("hid")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetAttributes(SafeFileHandle h, ref Attributes ids);
    [DllImport("hid")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] text, int length);
    [DllImport("hid")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetSerialNumberString(SafeFileHandle h, byte[] text, int length);
    [DllImport("hid")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out nint data);
    [DllImport("hid")] [return: MarshalAs(UnmanagedType.U1)] static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid")] static extern int HidP_GetCaps(nint data, [Out] ushort[] caps);
    [DllImport("hid")] static extern int HidP_GetValueCaps(int kind, [Out] byte[] caps, [In, Out] ushort[] count, nint data);
    [DllImport("hid")] static extern int HidP_GetButtonCaps(int kind, [Out] byte[] caps, [In, Out] ushort[] count, nint data);
    [DllImport("setupapi", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetClassDevsW")]
    static extern nint SetupDiGetClassDevs(ref Guid guid, string? enumerator, nint parent, int flags);
    [DllImport("setupapi")]
    static extern bool SetupDiEnumDeviceInterfaces(nint set, nint info, ref Guid guid, int index, ref InterfaceData data);
    [DllImport("setupapi", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
    static extern bool SetupDiGetDeviceInterfaceDetail(nint set, ref InterfaceData data, nint detail, int size, out int needed, nint info);
    [DllImport("setupapi")] static extern bool SetupDiDestroyDeviceInfoList(nint set);
}

sealed class HidPort : IHidPort
{
    readonly SafeFileHandle handle;
    readonly FileStream? stream;
    readonly HidInfo info;
    Task<byte[]>? reading;

    HidPort(SafeFileHandle handle, HidInfo info, bool waits)
    {
        (this.handle, this.info) = (handle, info);
        if (waits) stream = new FileStream(handle, FileAccess.ReadWrite, 0, true);
    }

    /// <param name="waits">For devices that answer in input reports, so a missing answer cannot hang the app.</param>
    public static HidPort? TryOpen(HidInfo info, bool waits)
    {
        var h = Hid.CreateFile(info.Path, 0xC0000000, 3, 0, 3, waits ? 0x40000000u : 0, 0);
        if (h.IsInvalid && !waits)
        {
            h.Dispose();
            h = Hid.CreateFile(info.Path, 0, 3, 0, 3, 0, 0); // Windows keeps reading and writing keyboards and mice to itself, but lets feature reports through
        }
        if (!h.IsInvalid) return new(h, info, waits);
        h.Dispose();
        return null;
    }

    public void SetFeature(byte[] report)
    {
        if (!HidD_SetFeature(handle, report, report.Length)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void GetFeature(byte[] report)
    {
        if (!HidD_GetFeature(handle, report, report.Length)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public void Write(byte[] report)
    {
        if (!stream!.WriteAsync(report, 0, report.Length).Wait(1000)) throw new IOException("The keyboard does not take data");
    }

    public byte[]? Read(int milliseconds)
    {
        reading ??= Next();
        if (!reading.Wait(milliseconds)) return null; // what comes later is given to the next call
        var done = reading.Result;
        reading = null;
        return done;
    }

    async Task<byte[]> Next()
    {
        var report = new byte[info.InputLength];
        int read = await stream!.ReadAsync(report).ConfigureAwait(false);
        return read > 0 ? report : throw new IOException("The keyboard is gone");
    }

    public void Dispose()
    {
        reading?.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // ends when the handle closes
        stream?.Dispose();
        handle.Dispose();
    }

    [DllImport("hid", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_SetFeature(SafeFileHandle h, byte[] data, int length);
    [DllImport("hid", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)]
    static extern bool HidD_GetFeature(SafeFileHandle h, byte[] data, int length);
}

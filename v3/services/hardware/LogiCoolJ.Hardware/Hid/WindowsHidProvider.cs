using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LogiCoolJ.Hardware.Hid;

/// <summary>Win32 HID access: SetupDi enumeration, CreateFile (overlapped), HidD/HidP caps, async FileStream I/O.</summary>
public sealed class WindowsHidProvider : IHidProvider
{
    private static readonly Guid HidClass = new("4d1e55b2-f16f-11cf-88cb-001111000030");

    public IReadOnlyList<HidCollectionInfo> Enumerate()
    {
        var result = new List<HidCollectionInfo>();
        var devs = NativeMethods.SetupDiGetClassDevs(ref s_hidClass, null, IntPtr.Zero, NativeMethods.DIGCF_PRESENT | NativeMethods.DIGCF_DEVICEINTERFACE);
        if (devs == NativeMethods.InvalidHandle) return result;
        try
        {
            for (uint i = 0; ; i++)
            {
                var data = new NativeMethods.SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<NativeMethods.SP_DEVICE_INTERFACE_DATA>() };
                if (!NativeMethods.SetupDiEnumDeviceInterfaces(devs, IntPtr.Zero, ref s_hidClass, i, ref data)) break;
                var path = GetPath(devs, ref data);
                if (path == null) continue;
                var info = ReadInfo(path);
                if (info != null) result.Add(info);
            }
        }
        finally { NativeMethods.SetupDiDestroyDeviceInfoList(devs); }
        return result;
    }

    private static Guid s_hidClass = HidClass;

    private static string? GetPath(IntPtr devs, ref NativeMethods.SP_DEVICE_INTERFACE_DATA data)
    {
        NativeMethods.SetupDiGetDeviceInterfaceDetail(devs, ref data, IntPtr.Zero, 0, out var needed, IntPtr.Zero);
        if (needed == 0) return null;
        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W
            if (!NativeMethods.SetupDiGetDeviceInterfaceDetail(devs, ref data, buffer, needed, out _, IntPtr.Zero)) return null;
            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static HidCollectionInfo? ReadInfo(string path)
    {
        using var handle = NativeMethods.CreateFile(path, 0, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
            IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        var attrs = new NativeMethods.HIDD_ATTRIBUTES { Size = Marshal.SizeOf<NativeMethods.HIDD_ATTRIBUTES>() };
        if (!NativeMethods.HidD_GetAttributes(handle, ref attrs)) return null;
        if (!NativeMethods.HidD_GetPreparsedData(handle, out var pre)) return null;
        try
        {
            if (NativeMethods.HidP_GetCaps(pre, out var caps) != NativeMethods.HIDP_STATUS_SUCCESS) return null;
            return new HidCollectionInfo(path, attrs.VendorID, attrs.ProductID, ParseCollection(path),
                caps.UsagePage, caps.Usage, caps.InputReportByteLength, caps.OutputReportByteLength);
        }
        finally { NativeMethods.HidD_FreePreparsedData(pre); }
    }

    /// <summary>Collection number from the "&amp;ColNN" suffix of the interface path; 0 when absent.</summary>
    internal static int ParseCollection(string path)
    {
        var i = path.IndexOf("&col", StringComparison.OrdinalIgnoreCase);
        if (i < 0 || i + 6 > path.Length) return 0;
        return int.TryParse(path.AsSpan(i + 4, 2), System.Globalization.NumberStyles.HexNumber, null, out var n) ? n : 0;
    }

    public IHidCollection Open(HidCollectionInfo info, HidAccess access)
    {
        uint desired = access switch
        {
            HidAccess.ReadShared => NativeMethods.GENERIC_READ,
            HidAccess.ReadWriteShared => NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE,
            _ => NativeMethods.GENERIC_WRITE,
        };
        uint share = access == HidAccess.WriteExclusive ? 0 : NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE;
        var handle = NativeMethods.CreateFile(info.Path, desired, share, IntPtr.Zero, NativeMethods.OPEN_EXISTING,
            NativeMethods.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException($"Could not open HID collection (Win32 error {error}).", new Win32Exception(error));
        }
        return new WindowsHidCollection(info, handle, access);
    }

    private sealed class WindowsHidCollection : IHidCollection
    {
        private readonly FileStream _stream;
        private readonly HidAccess _access;
        public HidCollectionInfo Info { get; }

        public WindowsHidCollection(HidCollectionInfo info, SafeFileHandle handle, HidAccess access)
        {
            Info = info;
            _access = access;
            _stream = new FileStream(handle, access == HidAccess.ReadShared ? FileAccess.Read
                : access is HidAccess.WriteExclusive or HidAccess.WriteShared ? FileAccess.Write : FileAccess.ReadWrite, 1, isAsync: true);
        }

        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var length = Math.Min(buffer.Length, Math.Max(1, Info.InputReportLength));
            return await _stream.ReadAsync(buffer[..length], cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> report, CancellationToken cancellationToken)
        {
            if (_access == HidAccess.ReadShared) throw new InvalidOperationException("Collection opened read-only.");
            await _stream.WriteAsync(report, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            try { await _stream.DisposeAsync().ConfigureAwait(false); } catch { /* handle already gone */ }
        }
    }
}

internal static class NativeMethods
{
    public const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
    public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, FILE_FLAG_OVERLAPPED = 0x40000000;
    public const int HIDP_STATUS_SUCCESS = 0x00110000;
    public static readonly IntPtr InvalidHandle = new(-1);

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, uint detailSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr security, uint creationDisposition, uint flags, IntPtr template);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_GetAttributes(SafeFileHandle handle, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr preparsed);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool HidD_FreePreparsedData(IntPtr preparsed);

    [DllImport("hid.dll")]
    public static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskHashWatch;

public static class Native
{
    const uint ShareAll = 7,
        OpenExisting = 3;

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeNameForVolumeMountPoint(
        string path,
        StringBuilder volume,
        int length
    );

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(
        string file,
        uint access,
        uint share,
        IntPtr security,
        uint mode,
        uint flags,
        IntPtr template
    );

    [DllImport("kernel32", SetLastError = true)]
    static extern bool DeviceIoControl(
        SafeFileHandle h,
        uint code,
        IntPtr input,
        int inputSize,
        [Out] byte[] output,
        int max,
        out int count,
        IntPtr overlap
    );

    [DllImport("kernel32", EntryPoint = "DeviceIoControl", SetLastError = true)]
    static extern bool QueryDeviceProperty(
        SafeFileHandle h,
        uint code,
        [In] byte[] input,
        int inputSize,
        [Out] byte[] output,
        int max,
        out int count,
        IntPtr overlap
    );

    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(
        SafeFileHandle h,
        int kind,
        [Out] byte[] data,
        int size
    );

    [DllImport("kernel32", SetLastError = true)]
    static extern bool SetFileInformationByHandle(
        SafeFileHandle h,
        int kind,
        ref int value,
        int size
    );

    public static void PreferBackgroundReads(SafeFileHandle handle)
    {
        const int fileIoPriorityHintInfo = 12;
        int low = 1;
        // A driver may decline this hint. The physical-disk activity gate remains in effect.
        _ = SetFileInformationByHandle(handle, fileIoPriorityHintInfo, ref low, sizeof(int));
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(
        SafeFileHandle h,
        StringBuilder path,
        uint length,
        uint flags
    );

    public static void CheckLocation(SafeFileHandle handle, string path, string volume)
    {
        var final = new StringBuilder(512);
        uint n = GetFinalPathNameByHandle(handle, final, (uint)final.Capacity, 1);
        if (n >= final.Capacity)
        {
            final.EnsureCapacity((int)n + 1);
            n = GetFinalPathNameByHandle(handle, final, (uint)final.Capacity, 1);
        }
        if (n == 0)
            throw Error();
        var expected = volume + path[Path.GetPathRoot(path)!.Length..];
        if (!final.ToString().Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new IOException("路径指向其他位置或卷，已跳过读取。");
    }

    static Win32Exception Error() => new(Marshal.GetLastWin32Error());

    public static string VolumeId(string root) =>
        VolumeId(FolderAccess.LocalDrive(root) ?? throw new IOException("请选择在线的本机磁盘目录。"));

    internal static string VolumeId(DriveInfo drive)
    {
        var id = new StringBuilder(128);
        if (!GetVolumeNameForVolumeMountPoint(drive.Name, id, id.Capacity))
            throw Error();
        return id.ToString();
    }

    public static int DiskNumber(string root)
    {
        using var h = CreateFile(
            @"\\.\" + Path.GetPathRoot(root)!.TrimEnd('\\'),
            0,
            ShareAll,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero
        );
        var b = new byte[12];
        if (
            h.IsInvalid
            || !DeviceIoControl(h, 0x2D1080, IntPtr.Zero, 0, b, b.Length, out _, IntPtr.Zero)
        )
            throw Error();
        return BitConverter.ToInt32(b, 4);
    }

    public static SafeFileHandle OpenCounter(int disk)
    {
        var h = CreateFile(
            @"\\.\PhysicalDrive" + disk,
            0,
            ShareAll,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero
        );
        if (h.IsInvalid)
        {
            var e = Error();
            h.Dispose();
            throw e;
        }
        return h;
    }

    public static (string Model, string Bus, string Media) StorageDescription(int disk)
    {
        // STORAGE_PROPERTY_QUERY requesting StorageDeviceProperty / PropertyStandardQuery.
        const uint queryProperty = 0x002D1400;
        var query = new byte[12];
        using var handle = OpenCounter(disk); // zero desired access; shared with existing I/O.

        int ReadDescriptor(byte[] destination)
        {
            if (
                !QueryDeviceProperty(
                    handle,
                    queryProperty,
                    query,
                    query.Length,
                    destination,
                    destination.Length,
                    out int returned,
                    IntPtr.Zero
                )
            )
                throw Error();
            return returned;
        }

        var header = new byte[8];
        if (ReadDescriptor(header) < header.Length)
            return ("", "", "");
        uint size = BitConverter.ToUInt32(header, 4);
        if (size < 32 || size > 1024 * 1024)
            return ("", "", "");

        var data = new byte[size];
        int length = Math.Min(ReadDescriptor(data), data.Length);
        if (length < 32)
            return ("", "", "");

        // Offsets in STORAGE_DEVICE_DESCRIPTOR refer to NUL-terminated ASCII strings.
        string Field(int offsetPosition)
        {
            uint offset = BitConverter.ToUInt32(data, offsetPosition);
            if (offset < 32 || offset >= length)
                return "";
            int start = (int)offset;
            int end = Array.IndexOf(data, (byte)0, start, length - start);
            if (end < 0)
                return "";
            var value = Encoding.ASCII.GetString(data, start, end - start).Trim();
            return value.Any(char.IsControl) ? "" : value;
        }

        string vendor = Field(12);
        string model = Field(16);
        if (
            model.Length != 0
            && vendor.Length != 0
            && !new[] { "ATA", "NVMe", "SCSI" }.Contains(vendor, StringComparer.OrdinalIgnoreCase)
            && !model.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)
        )
            model = vendor + " " + model;
        uint busType = BitConverter.ToUInt32(data, 28);
        string bus = busType switch
        {
            1 => "SCSI",
            2 => "ATAPI",
            3 => "ATA",
            4 => "IEEE 1394",
            5 => "SSA",
            6 => "Fibre Channel",
            7 => "USB",
            8 => "RAID",
            9 => "iSCSI",
            10 => "SAS",
            11 => "SATA",
            12 => "SD",
            13 => "MMC",
            14 => "虚拟设备",
            15 => "虚拟磁盘",
            16 => "存储空间",
            17 => "NVMe",
            18 => "SCM",
            19 => "UFS",
            20 => "NVMe-oF",
            _ => "",
        };

        string media = QueryStorageMedia(handle, busType);
        return (model, bus, media);
    }

    static string QueryStorageMedia(SafeFileHandle handle, uint busType)
    {
        if (busType is 17 or 18 or 19 or 20)
            return "SSD";

        const uint queryProperty = 0x002D1400;
        var descriptor = new byte[12];

        // StorageDeviceSeekPenaltyProperty (PropertyId = 7, QueryType = 0)
        var seekQuery = new byte[12];
        BitConverter.TryWriteBytes(seekQuery.AsSpan(0, 4), 7u);
        if (
            QueryDeviceProperty(
                handle,
                queryProperty,
                seekQuery,
                seekQuery.Length,
                descriptor,
                descriptor.Length,
                out int seekBytes,
                IntPtr.Zero
            )
            && seekBytes >= 9
        )
            return descriptor[8] == 0 ? "SSD" : "HDD";

        // Fallback for bridges that omit seek penalty: StorageDeviceTrimProperty (PropertyId = 8)
        var trimQuery = new byte[12];
        BitConverter.TryWriteBytes(trimQuery.AsSpan(0, 4), 8u);
        if (
            QueryDeviceProperty(
                handle,
                queryProperty,
                trimQuery,
                trimQuery.Length,
                descriptor,
                descriptor.Length,
                out int trimBytes,
                IntPtr.Zero
            )
            && trimBytes >= 9
            && descriptor[8] != 0
        )
            return "SSD";

        return busType == 7 ? "USB" : "";
    }

    public static (long Idle, long Time, uint Queue) Counter(SafeFileHandle h)
    {
        var b = new byte[88];
        if (
            !DeviceIoControl(h, 0x70020, IntPtr.Zero, 0, b, b.Length, out int count, IntPtr.Zero)
            || count < 64
        )
            throw Error();
        return (
            BitConverter.ToInt64(b, 32),
            BitConverter.ToInt64(b, 56),
            BitConverter.ToUInt32(b, 48)
        );
    }

    internal static (long Birth, uint Links)? IdentityGuard(SafeFileHandle handle)
    {
        var basic = new byte[40];
        var standard = new byte[24];
        if (!GetFileInformationByHandleEx(handle, 0, basic, basic.Length)
            || !GetFileInformationByHandleEx(handle, 1, standard, standard.Length))
            return null;
        return (BitConverter.ToInt64(basic), BitConverter.ToUInt32(standard, 16));
    }

    internal static string? FileId(SafeFileHandle handle)
    {
        var id = new byte[24];
        if (GetFileInformationByHandleEx(handle, 18, id, id.Length))
            return Convert.ToHexString(id);
        int error = Marshal.GetLastWin32Error();
        if (error is 1 or 50 or 87 or 120 or 124) return null;
        throw new Win32Exception(error);
    }

    internal static bool ValidRootId(string? id) => id is { Length: 48 }
        && id.All(Uri.IsHexDigit) && id.AsSpan(16).ContainsAnyExcept('0');

    internal static string RootFileId(string root, string volume)
    {
        using var handle = OpenMetadata(root);
        CheckLocation(handle, root, volume);
        var info = new byte[8]; // FILE_ATTRIBUTE_TAG_INFO
        if (!GetFileInformationByHandleEx(handle, 9, info, info.Length)) throw Error();
        var flags = (FileAttributes)BitConverter.ToUInt32(info);
        if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("请选择实际目录，避免通过链接或挂载目录跨盘读取。");
        var id = FileId(handle);
        return ValidRootId(id) ? id! : throw new IOException("无法确认监控根目录身份。");
    }

    internal static SafeFileHandle OpenMetadata(string path, bool listDirectory = false)
    {
        var full = FolderAccess.ExtendedPath(path);
        var handle = CreateFile(full, listDirectory ? 0x81u : 0x80u, ShareAll, IntPtr.Zero, OpenExisting,
            0x02000000 | 0x00200000, IntPtr.Zero); // BACKUP_SEMANTICS | OPEN_REPARSE_POINT
        if (!handle.IsInvalid) return handle;
        var error = Error();
        handle.Dispose();
        throw error;
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, [Out] byte[] info);

    public static (long Change, long Size, string Id) Stamp(SafeFileHandle h) => Stamp(h, out _);

    internal static (long Change, long Size, string Id) Stamp(SafeFileHandle h, out long lastWrite)
    {
        var basic = new byte[40];
        var standard = new byte[24];
        var id = FileId(h);
        if (id != null && GetFileInformationByHandleEx(h, 0, basic, basic.Length)
            && GetFileInformationByHandleEx(h, 1, standard, standard.Length))
        {
            lastWrite = BitConverter.ToInt64(basic, 16);
            return (BitConverter.ToInt64(basic, 24), BitConverter.ToInt64(standard, 8), id);
        }

        // Some local drivers only implement BY_HANDLE_FILE_INFORMATION. This
        // value is useful during one locked read, never as a persistent file ID.
        var legacy = new byte[52];
        if (!GetFileInformationByHandle(h, legacy)) throw Error();
        long size = ((long)BitConverter.ToUInt32(legacy, 32) << 32) | BitConverter.ToUInt32(legacy, 36);
        string token = "weak:" + Convert.ToHexString(legacy.AsSpan(28, 4))
            + Convert.ToHexString(legacy.AsSpan(44, 8));
        lastWrite = BitConverter.ToInt64(legacy, 20);
        long change = GetFileInformationByHandleEx(h, 0, basic, basic.Length)
            ? BitConverter.ToInt64(basic, 24) : lastWrite;
        return (change, size, token);
    }
}

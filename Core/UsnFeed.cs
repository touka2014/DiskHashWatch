using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskHashWatch;

internal readonly record struct JournalHead(ulong Id, long First, long Next)
{
    public bool Contains(ulong id, long cursor) => Id == id && cursor >= First && cursor <= Next;
}

internal readonly record struct JournalRecord(string Id, string Parent, string Name, uint Reason,
    FileAttributes Attributes, ushort Version, long Usn, long Time = 0);

internal sealed class UsnFeed : IDisposable
{
    internal const uint Namespace = 0x100 | 0x200 | 0x1000 | 0x2000 | 0x10000 | 0x100000;
    const uint ReasonMask = Namespace | 0x7 | 0x00400000; // main stream overwrite/extend/truncate and TxF writes
    readonly SafeFileHandle handle;
    readonly string root;
    readonly string rootId;
    readonly byte[] buffer = new byte[64 * 1024];
    internal string Serial { get; }
    internal string ScopeIdentity => Serial + rootId;

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint mode, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? input, int inputSize,
        [Out] byte[] output, int outputSize, out int size, IntPtr overlap);
    [DllImport("kernel32", SetLastError = true)]
    static extern SafeFileHandle OpenFileById(SafeFileHandle volume, byte[] descriptor, uint access,
        uint share, IntPtr security, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder value, uint capacity, uint flags);

    static string FinalName(SafeFileHandle dir)
    {
        var path = new StringBuilder(512);
        uint n = GetFinalPathNameByHandle(dir, path, (uint)path.Capacity, 1); // VOLUME_NAME_GUID
        if (n >= path.Capacity)
        {
            path.EnsureCapacity(checked((int)n + 1));
            n = GetFinalPathNameByHandle(dir, path, (uint)path.Capacity, 1);
        }
        if (n == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (n >= path.Capacity) throw new IOException("Directory changed during path resolution");
        return path.ToString().TrimEnd('\\');
    }

    internal UsnFeed(string directory, string volume)
    {
        using var dir = Native.OpenMetadata(directory);
        Native.CheckLocation(dir, directory, volume);
        string identity = Native.FileId(dir) ?? throw new IOException("Volume does not expose file identifiers");
        rootId = identity[16..];
        Serial = identity[..16];
        root = FinalName(dir);
        handle = CreateFile(volume.TrimEnd('\\'), 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            handle.Dispose();
            throw error;
        }
    }

    internal JournalHead Query()
    {
        if (!DeviceIoControl(handle, 0x900f4, null, 0, buffer, buffer.Length, out int size, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (size < 56) throw new InvalidDataException("Incomplete USN journal information");
        var head = new JournalHead(BitConverter.ToUInt64(buffer),
            Math.Max(BitConverter.ToInt64(buffer, 8), BitConverter.ToInt64(buffer, 24)), BitConverter.ToInt64(buffer, 16));
        if (head.First < 0 || head.Next < head.First) throw new InvalidDataException("Invalid USN journal range");
        return head;
    }

    internal (long Next, List<JournalRecord> Records) Read(ulong id, long cursor, long until)
    {
        var request = new byte[48]; // READ_USN_JOURNAL_DATA_V1, nonblocking
        BitConverter.TryWriteBytes(request, cursor);
        BitConverter.TryWriteBytes(request.AsSpan(8), ReasonMask);
        BitConverter.TryWriteBytes(request.AsSpan(32), id);
        BitConverter.TryWriteBytes(request.AsSpan(40), (ushort)2);
        BitConverter.TryWriteBytes(request.AsSpan(42), (ushort)3);
        if (!DeviceIoControl(handle, 0x900bb, request, request.Length, buffer, buffer.Length, out int size, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return Parse(buffer.AsSpan(0, size), cursor, until);
    }

    internal static (long Next, List<JournalRecord> Records) Parse(ReadOnlySpan<byte> data, long cursor, long until)
    {
        if (data.Length < 8) throw new InvalidDataException("Incomplete USN page");
        long next = Math.Min(BitConverter.ToInt64(data), until);
        if (cursor < 0 || next <= cursor) throw new InvalidDataException("USN read made no progress");
        List<JournalRecord> records = [];
        long previous = cursor - 1;
        for (int at = 8; at < data.Length;)
        {
            var row = data[at..];
            if (row.Length < 8) throw new InvalidDataException("Incomplete USN record");
            int len = BinaryPrimitives.ReadInt32LittleEndian(row);
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(row[4..]);
            int width = version == 2 ? 8 : 16;
            int usnAt = 8 + 2 * width;
            int minimum = usnAt + 36;
            if (version is not (2 or 3) || len < minimum || len > row.Length || len % 8 != 0)
                throw new InvalidDataException("Unsupported or truncated USN record");
            row = row[..len];
            long usn = BitConverter.ToInt64(row[usnAt..]);
            if (usn >= until) break; // bounded snapshot, remaining records belong to a later replay
            if (usn <= previous || usn >= next) throw new InvalidDataException("Invalid USN record order");
            previous = usn;
            int chars = BitConverter.ToUInt16(row[(usnAt + 32)..]), nameAt = BitConverter.ToUInt16(row[(usnAt + 34)..]);
            if (chars == 0 || (chars & 1) != 0 || nameAt < minimum || nameAt + chars > len)
                throw new InvalidDataException("Invalid USN filename bounds");
            string name = Encoding.Unicode.GetString(row.Slice(nameAt, chars));
            if (name is "." or ".." || name.AsSpan().IndexOfAny("\\/:\0") >= 0)
                throw new InvalidDataException("Invalid USN filename component");
            string id = Convert.ToHexString(row.Slice(8, width)).PadRight(32, '0');
            string parent = Convert.ToHexString(row.Slice(8 + width, width)).PadRight(32, '0');
            long fileTime = BitConverter.ToInt64(row[(usnAt + 8)..]);
            long observed = fileTime > 116444736000000000 && fileTime <= 2650467743999999999
                ? fileTime / 10_000_000 - 11644473600 : 0;
            records.Add(new(id, parent, name, BitConverter.ToUInt32(row[(usnAt + 16)..]),
                (FileAttributes)BitConverter.ToUInt32(row[(usnAt + 28)..]), version, usn, observed));
            at += len;
        }
        return (next, records);
    }

    // Null means the old parent cannot be resolved. Empty is the watched root.
    // A rooted return value marks a resolved directory outside the watched tree.
    internal string? RelativeParent(JournalRecord entry)
    {
        if (entry.Parent == rootId) return "";
        byte[] descriptor = new byte[24]; // FILE_ID_DESCRIPTOR
        BitConverter.TryWriteBytes(descriptor, 24);
        BitConverter.TryWriteBytes(descriptor.AsSpan(4), entry.Version == 2 ? 0 : 2);
        Convert.FromHexString(entry.Parent).CopyTo(descriptor, 8);
        using var parent = OpenFileById(handle, descriptor, 0x80, 7, IntPtr.Zero, 0x02000000 | 0x00200000);
        if (parent.IsInvalid) return null;
        string absolute = FinalName(parent);
        if (absolute.Equals(root, StringComparison.Ordinal)) return "";
        if (absolute.StartsWith(root + "\\", StringComparison.Ordinal)) return absolute[(root.Length + 1)..];
        // Be conservative for case-sensitive trees and spelling aliases.
        if (absolute.Equals(root, StringComparison.OrdinalIgnoreCase)
            || absolute.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return null;
        return absolute;
    }

    public void Dispose() => handle.Dispose();
}

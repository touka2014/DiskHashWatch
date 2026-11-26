using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskHashWatch;

internal readonly record struct InventoryEntry(string Path, FileAttributes Attributes,
    (long Modified, long Size)? FolderStamp, (long Change, long Size, string Id)? Stamp = null, long Birth = 0);

internal static class DirectoryInventory
{
    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle directory, int infoClass,
        [Out] byte[] buffer, int size);

    internal static IEnumerable<InventoryEntry> Read(string path, bool extended)
    {
        if (!extended)
        {
            foreach (var entry in ReadFolder(path)) yield return entry;
            yield break;
        }
        using var directory = Native.OpenMetadata(path, listDirectory: true);
        var volumeId = Native.FileId(directory)?[..16];
        if (volumeId != null)
        {
            const int pageSize = 64 * 1024;
            var buffer = ArrayPool<byte>.Shared.Rent(pageSize);
            try
            {
                bool first = true;
                while (true)
                {
                    if (!GetFileInformationByHandleEx(directory, first ? 20 : 19, buffer, pageSize))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == 18) yield break; // ERROR_NO_MORE_FILES
                        if (first && error is 1 or 50 or 87 or 120 or 124) break;
                        throw new Win32Exception(error);
                    }
                    first = false;
                    foreach (var entry in DecodePage(path, volumeId, buffer, pageSize)) yield return entry;
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        // A driver may expose the volume but decline extended directory information.
        foreach (var entry in ReadFolder(path)) yield return entry;
    }

    internal static IEnumerable<InventoryEntry> DecodePage(string path, string volumeId, byte[] page, int size)
    {
        const int header = 88;
        int offset = 0;
        while (true)
        {
            int remaining = size - offset;
            if (remaining < header) throw new InvalidDataException("Incomplete directory record.");
            int next = BitConverter.ToInt32(page, offset);
            int length = BitConverter.ToInt32(page, offset + 60);
            if ((next != 0 && (next < header || next > remaining - header || (next & 7) != 0))
                || length <= 0 || (length & 1) != 0 || length > (next == 0 ? remaining : next) - header)
                throw new InvalidDataException("Invalid directory record length.");
            string name = Encoding.Unicode.GetString(page, offset + header, length);
            if (name is not ("." or ".."))
            {
                if (name.AsSpan().IndexOfAny("\\/:\0") >= 0)
                    throw new InvalidDataException("Invalid directory entry name.");
                long fileSize = BitConverter.ToInt64(page, offset + 40);
                var attr = (FileAttributes)BitConverter.ToInt32(page, offset + 56);
                yield return new(Path.Combine(path, name), attr, (BitConverter.ToInt64(page, offset + 24), fileSize),
                    (BitConverter.ToInt64(page, offset + 32), fileSize, volumeId + Convert.ToHexString(page, offset + 72, 16)),
                    BitConverter.ToInt64(page, offset + 8));
            }
            if (next == 0) yield break;
            offset += next;
        }
    }

    static IEnumerable<InventoryEntry> ReadFolder(string path)
    {
        foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            var attributes = item.Attributes;
            (long, long)? stamp = null;
            if (item is FileInfo file && (attributes & FileAttributes.ReparsePoint) == 0)
            {
                try { stamp = (file.LastWriteTimeUtc.ToFileTimeUtc(), file.Length); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { }
            }
            yield return new(item.FullName, attributes, stamp);
        }
    }
}

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskHashWatch;

// Journal evidence for a missing path with no recorded file ID.
// No journal is created. If permissions, retained records or names are insufficient,
// the ordinary missing-file finding and its user actions remain available.
internal static class JournalMoves
{
    internal readonly record struct Entry(string Id, string Parent, string Name, uint Reason, long Time);
    internal readonly record struct Move(string Id, string OldParent, string OldName, string NewParent, string NewName, long MissingAt);
    const uint Create = 0x100, Delete = 0x200, Old = 0x1000, New = 0x2000, Links = 0x10000, Close = 0x80000000;
    const uint Reasons = Create | Delete | Old | New | Links;
    const long MaxSpan = 8L << 20;

    internal static bool Proves(Move move, IReadOnlyList<Entry> entries)
    {
        (string Parent, string Name)? position = null;
        bool started = false;
        foreach (var e in entries)
        {
            bool original = e.Parent == move.OldParent && e.Name == move.OldName;
            if (e.Id != move.Id)
            {
                // A different object reused the original pathname, or its parent
                // moved. Its later disappearance could have a different cause.
                if (started && (original || e.Id == move.OldParent)) return false;
                continue;
            }
            if (!started)
            {
                if (!original || (e.Reason & Reasons) != Old || e.Time > move.MissingAt) continue;
                started = true;
                continue;
            }
            if ((e.Reason & (Links | Delete | Create)) != 0) return false;
            var here = (e.Parent,e.Name);
            switch (e.Reason & (Old | New))
            {
                case New:
                    if (position != null && (position != here || (e.Reason & Close) == 0)) return false;
                    position = here;
                    break;
                case Old:
                    if (position != here) return false;
                    position = null;
                    break;
                default: return false;
            }
        }
        return started && position == (move.NewParent,move.NewName);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint mode, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle volume, uint code, byte[]? input, int inSize,
        [Out] byte[] output, int outSize, out int used, IntPtr overlap);

    internal static List<Entry>? Read(string volume, IReadOnlyList<Move> moves, CancellationToken token)
    {
        using var handle = CreateFile(volume.TrimEnd('\\'), 0x80000000, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        var info = new byte[80];
        if (handle.IsInvalid || !DeviceIoControl(handle, 0x900f4, null, 0, info, info.Length, out int size, IntPtr.Zero)
            || size < 56) return null;
        long first = BitConverter.ToInt64(info, 8), end = BitConverter.ToInt64(info, 16);
        if (first < 0 || end < first) return null;
        long cursor = Math.Max(first, (end - MaxSpan + 4095) & ~4095L);
        var input = new byte[48];
        BitConverter.TryWriteBytes(input.AsSpan(8), Reasons);
        Array.Copy(info, 0, input, 32, 8); // Journal ID guards truncation and replacement.
        BitConverter.TryWriteBytes(input.AsSpan(40), (ushort)2);
        BitConverter.TryWriteBytes(input.AsSpan(42), (ushort)3);
        var ids = moves.SelectMany(m => new[] { m.Id, m.OldParent }).ToHashSet();
        var names = moves.Select(m => (m.OldParent, m.OldName)).ToHashSet();
        var data = new byte[64 * 1024];
        List<Entry> entries = [];
        while (cursor < end)
        {
            token.ThrowIfCancellationRequested();
            BitConverter.TryWriteBytes(input, cursor);
            if (!DeviceIoControl(handle, 0x900bb, input, input.Length, data, data.Length, out size, IntPtr.Zero)
                || size < 8 || BitConverter.ToInt64(data) <= cursor) return null;
            for (int offset = 8; offset < size;)
            {
                var row = data.AsSpan(offset, size-offset);
                if (row.Length < 8) return null;
                int length = BinaryPrimitives.ReadInt32LittleEndian(row);
                int major = BinaryPrimitives.ReadUInt16LittleEndian(row[4..]);
                int width = major == 2 ? 8 : 16, at = 8 + width * 2;
                if (major is not (2 or 3) || length < at+36 || length > row.Length) return null;
                row = row[..length];
                if (BitConverter.ToInt64(row[at..]) >= end) break;
                int nameLen = BitConverter.ToUInt16(row[(at+32)..]), nameAt = BitConverter.ToUInt16(row[(at+34)..]);
                if ((nameLen & 1) != 0 || nameAt < at+36 || nameAt+nameLen > length) return null;
                string id = Convert.ToHexString(row.Slice(8,width)).PadRight(32,'0');
                string parent = Convert.ToHexString(row.Slice(8+width,width)).PadRight(32,'0');
                string name = Encoding.Unicode.GetString(row.Slice(nameAt,nameLen));
                if (ids.Contains(id) || names.Contains((parent,name)))
                {
                    long time = BitConverter.ToInt64(row[(at+8)..]);
                    if (time < 0 || time > DateTime.MaxValue.ToFileTimeUtc() || entries.Count >= 8192) return null;
                    entries.Add(new(id,parent,name,BitConverter.ToUInt32(row[(at+16)..]),
                        new DateTimeOffset(DateTime.FromFileTimeUtc(time)).ToUnixTimeSeconds()));
                }
                offset += length;
            }
            cursor = BitConverter.ToInt64(data);
        }
        return entries;
    }

    internal static Move? Inspect(string root, string volume, Finding issue, string target, out string? fullId)
    {
        fullId = null;
        string old = Path.Combine(root, issue.Path), current = Path.Combine(root, target);
        using var file = Native.OpenMetadata(current);
        Native.CheckLocation(file,current,volume);
        if (Native.IdentityGuard(file) is not { Links: 1 } || Native.FileId(file) is not { Length: 48 } id) return null;
        string? Parent(string path)
        {
            string parent = Path.GetDirectoryName(path)!;
            using var dir = Native.OpenMetadata(parent);
            Native.CheckLocation(dir,parent,volume);
            return Native.FileId(dir) is {Length:48} p && p[..16] == id[..16] ? p[16..] : null;
        }
        if (Parent(old) is not { } a || Parent(current) is not { } b) return null;
        fullId = id;
        return new(id[16..],a,Path.GetFileName(old),b,Path.GetFileName(current),issue.Seen);
    }
}

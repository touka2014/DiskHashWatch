using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskHashWatch;

// An NTFS directory can opt in to case-sensitive lookup even when its parent
// is insensitive. Ask the filesystem for each parent's rule; retain both
// spellings on volumes that distinguish them. A scope lasts one import/lookup.
internal sealed class PathSpelling
{
    sealed record Folder(string FullPath, string RelativePath, bool Exists, bool? CaseSensitive);
    readonly Dictionary<string, Folder> folders = new(StringComparer.Ordinal);

    public PathSpelling(string root)
    {
        bool exists = Directory.Exists(root);
        folders[""] = new(root, "", exists, exists ? WindowsDirectoryCaseSensitive(root) : null);
    }

    Folder GetFolder(string relative)
    {
        if (folders.TryGetValue(relative, out var parent)) return parent;
        var chain = new Stack<string>();
        while (!folders.TryGetValue(relative, out parent))
        {
            chain.Push(relative);
            relative = Path.GetDirectoryName(relative) ?? "";
        }
        while (chain.TryPop(out var child))
        {
            var name = Path.GetFileName(child);
            bool unknown = false;
            var found = parent.Exists ? FindChild(parent, name, out unknown) : null;
            bool accessible = found is { } item && item.Attributes.HasFlag(FileAttributes.Directory)
                && !item.Attributes.HasFlag(FileAttributes.ReparsePoint);
            var diskName = found?.Name ?? name;
            var full = Path.Combine(parent.FullPath, diskName);
            bool? sensitive = accessible ? WindowsDirectoryCaseSensitive(full)
                : unknown || found.HasValue ? null : parent.CaseSensitive;
            parent = new Folder(full, Path.Combine(parent.RelativePath, diskName), accessible, sensitive);
            folders.Add(child, parent);
        }
        return parent;
    }

    public string OnDiskSpelling(string relative)
    {
        var parent = GetFolder(Path.GetDirectoryName(relative) ?? "");
        var name = Path.GetFileName(relative);
        var found = parent.Exists ? FindChild(parent, name, out _) : null;
        return Path.Combine(parent.RelativePath, found?.Name ?? name);
    }

    public bool Equivalent(string a, string b) => Compare(a, b) == true;

    public bool? Compare(string a, string b)
    {
        if (a == b) return true;
        if (!string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return false;
        var left = a.Split(Path.DirectorySeparatorChar);
        var right = b.Split(Path.DirectorySeparatorChar);
        string parent = "";
        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
            {
                var sensitive = GetFolder(parent).CaseSensitive;
                if (sensitive == true) return false;
                if (sensitive == null) return null;
            }
            parent = Path.Combine(parent, left[i]);
        }
        return true;
    }

    internal static bool? WindowsDirectoryCaseSensitive(string path)
    {
        // FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT
        using var handle = CreateFileW(FolderAccess.ExtendedPath(path), 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        if (GetFileInformationByHandleEx(handle, 23, out uint flags, sizeof(uint)))
            return (flags & 1) != 0;
        // Older volumes without FileCaseSensitiveInfo use ordinary Win32 lookup.
        return Marshal.GetLastWin32Error() is 1 or 50 or 87 ? false : null;
    }

    static (string Name, FileAttributes Attributes)? FindChild(Folder parent, string name, out bool unknown)
    {
        // FindFirstFileEx returns the spelling stored by the filesystem and
        // avoids enumerating an entire large directory for each manifest line.
        unknown = parent.CaseSensitive == null;
        if (unknown) return null;
        var handle = FindFirstFileExW(FolderAccess.ExtendedPath(Path.Combine(parent.FullPath, name)),
            1, out var info, 0, IntPtr.Zero, parent.CaseSensitive == true ? 1u : 0u);
        if (handle == new IntPtr(-1))
        {
            unknown = Marshal.GetLastWin32Error() is not (2 or 3);
            return null;
        }
        try { return (info.Name, info.Attributes); }
        finally { FindClose(handle); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FindData
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint SizeHigh, SizeLow, Reserved0, Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Alternate;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint mode, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out uint flags, uint size);
    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern IntPtr FindFirstFileExW(string path, int level, out FindData data, int search,
        IntPtr filter, uint flags);
    [DllImport("kernel32")]
    static extern bool FindClose(IntPtr handle);
}

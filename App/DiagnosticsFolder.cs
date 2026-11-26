using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskHashWatch;

internal static class DiagnosticsFolder
{
    // An app launched by a packaged host can see a redirected LocalAppData.
    // Explorer runs outside that view. Resolve the actual writer's location before
    // asking the shell to open it, including when the directory is a merged view.
    internal static string Resolve(string folder)
    {
        string logical = Directory.CreateDirectory(Path.GetFullPath(folder)).FullName;
        string file = Path.Combine(logical, "monitor.jsonl");
        using var log = OpenAttributes(file);
        if (!log.IsInvalid) return Path.GetDirectoryName(ResolvedName(log))!;
        int error = Marshal.GetLastPInvokeError();
        if (error is not (2 or 3)) throw new Win32Exception(error);

        using var directory = OpenAttributes(logical);
        if (directory.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return ResolvedName(directory);
    }

    static SafeFileHandle OpenAttributes(string path) =>
        CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);

    static string ResolvedName(SafeFileHandle handle)
    {
        var path = new StringBuilder(512);
        while (true)
        {
            uint length = GetFinalPathNameByHandleW(handle, path, (uint)path.Capacity, 0);
            if (length == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (length < path.Capacity) break;
            path = new StringBuilder(checked((int)length + 1));
        }
        string final = path.ToString();
        if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + final[8..];
        if (final.StartsWith(@"\\?\", StringComparison.Ordinal) && final.Length >= 7 && final[5] == ':')
            return final[4..];
        return final;
    }

    internal static void Open(string folder)
    {
        string fullPath = Resolve(folder);
        string currentLog = Path.Combine(fullPath, "monitor.jsonl");
        if (File.Exists(currentLog) && ShowLog(currentLog)) return;

        // On first launch the writer may not have produced a log yet. Use a
        // separate literal argument so spaces and punctuation remain part of the path.
        var start = new ProcessStartInfo(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false
        };
        start.ArgumentList.Add(fullPath);
        using var explorer = Process.Start(start);
        if (explorer == null) throw new IOException("Windows Explorer");
    }

    static bool ShowLog(string file)
    {
        int result = SHParseDisplayName(file, IntPtr.Zero, out var pidl, 0, IntPtr.Zero);
        try
        {
            return result >= 0 && pidl != IntPtr.Zero
                && SHOpenFolderAndSelectItems(pidl, 0, IntPtr.Zero, 0) >= 0;
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr pidl, uint attributes, IntPtr resultAttributes);

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHOpenFolderAndSelectItems(IntPtr pidl, uint count, IntPtr children, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
}

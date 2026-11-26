using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Loaded by Update-Local.ps1 in Windows PowerShell 5.1 as well as PowerShell 7.
public static class DiskHashWatchUpdateProcess
{
    [DllImport("advapi32", SetLastError = true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFullName(ref uint length, StringBuilder name);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);
    public static string Owner(Process process)
    {
        IntPtr token;
        if (!OpenProcessToken(process.Handle, 8, out token)) throw new Win32Exception();
        try { using (var identity = new WindowsIdentity(token)) return identity.User.Value; }
        finally { CloseHandle(token); }
    }

    public static string PhysicalPath(string path)
    {
        using (var file = CreateFile(path, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
        {
            if (file.IsInvalid) throw new Win32Exception();
            var value = new StringBuilder(512);
            uint count = GetFinalPathNameByHandle(file, value, (uint)value.Capacity, 0);
            if (count >= value.Capacity)
            {
                value.EnsureCapacity(checked((int)count + 1));
                count = GetFinalPathNameByHandle(file, value, (uint)value.Capacity, 0);
            }
            if (count == 0) throw new Win32Exception();
            if (count >= value.Capacity) throw new IOException("The physical path changed during verification.");
            string result = value.ToString();
            if (result.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + result.Substring(8);
            return result.StartsWith(@"\\?\", StringComparison.Ordinal) ? result.Substring(4) : result;
        }
    }

    public static bool IsPackagedHost()
    {
        uint length = 0;
        int result = GetCurrentPackageFullName(ref length, null);
        if (result == 15700) return false; // APPMODEL_ERROR_NO_PACKAGE
        if (result == 122 || result == 0) return true;
        throw new Win32Exception(result);
    }
}

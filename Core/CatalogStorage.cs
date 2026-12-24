using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace DiskHashWatch;

public sealed partial class Catalog
{
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    static extern IntPtr sqlite3_vfs_find([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    static readonly Lazy<bool> LongPathSupported = new(() =>
    {
        try { return sqlite3_vfs_find("win32-longpath") != IntPtr.Zero; }
        catch (EntryPointNotFoundException) { return false; }
    });

    internal static string LongPathVfs(bool available) =>
        available ? "win32-longpath" : throw new NotSupportedException(CatalogFault.LongPath);

    // File.Exists also returns false on access failures. Only definite absence
    // permits creation, and only for a newly selected monitoring location.
    static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    static void CheckSidecars(string filename)
    {
        if (Exists(filename + "-wal") || Exists(filename + "-shm") || Exists(filename + "-journal"))
            throw new InvalidDataException(CatalogFault.Orphan);
    }

    static bool NeedsCreation(string filename, bool requireExisting)
    {
        if (!Exists(filename))
        {
            CheckSidecars(filename);
            if (requireExisting) throw new FileNotFoundException(CatalogFault.Missing, filename);
            return true;
        }
        var info = new FileInfo(filename);
        if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException(CatalogFault.Invalid);
        if (info.Length == 0) throw new InvalidDataException(CatalogFault.Empty);
        if (info.IsReadOnly) throw new UnauthorizedAccessException(CatalogFault.Access);
        return false;
    }
}

public static class CatalogFault
{
    internal const string Missing = "找不到原校验库。请检查存储位置，必要时从同一份完整备份恢复后重试。";
    internal const string Empty = "校验库为空。请保留现场文件，核对备份后恢复原库。";
    internal const string Orphan = "只找到校验库的配套文件。请保留主库和日志，核对完整备份后再恢复。";
    internal const string Invalid = "校验库无法识别或内容异常。请保留原文件，核对备份后再恢复。";
    internal const string Access = "校验库不可写。请检查只读属性及数据库目录的读写权限。";
    internal const string Full = "校验库存储空间不足。请在数据库所在磁盘释放空间后重试。";
    internal const string LongPath = "系统 SQLite 不支持此校验库的长路径。请检查系统版本及数据库位置。";
    internal const string Busy = "校验库正被占用。请等待其他操作完成后重试。";
    internal const string Unavailable = "校验库不可用。请检查数据库路径、磁盘连接、可用空间及访问权限。";

    public static string Describe(Exception error) => error switch
    {
        SqliteException e => e.SqliteErrorCode switch
        {
            3 or 8 => Access,
            5 or 6 => Busy,
            11 or 26 => Invalid,
            13 => Full,
            _ => Unavailable
        },
        _ => error.Message
    };

    internal static string OpeningError(Exception error) => error switch
    {
        UnauthorizedAccessException => Access,
        PathTooLongException => LongPath,
        IOException e when (e.HResult & 0xffff) is 39 or 112 => Full,
        IOException e when e.Message != Missing => Unavailable,
        _ => Describe(error)
    };
}

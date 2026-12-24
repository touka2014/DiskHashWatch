namespace DiskHashWatch;

public static class FolderAccess
{
    const string Unsupported = "仅支持本机 NTFS、ReFS、exFAT 和 FAT32 卷。请选择这些卷上的目录。";
    const string VolumePrefix = @"\\?\Volume";

    internal static bool HasDriveLetter(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0])
        && path[1] == ':' && path[2] is '\\' or '/';

    internal static DriveInfo? LocalDrive(string path)
    {
        if (!HasDriveLetter(path)) return null;
        var drive = new DriveInfo(path[..3]);
        return drive.DriveType is DriveType.Fixed or DriveType.Removable ? drive : null;
    }

    public static bool IsLocalDrivePath(string path) => LocalDrive(path) != null;

    internal static void RequireWindowsBinding(string path, string volume)
    {
        // Check the saved provider and the entire path prefix before any filesystem I/O.
        // An unplugged local volume still has a valid saved GUID and drive path.
        if (!HasDriveLetter(path) || !volume.StartsWith(VolumePrefix, StringComparison.OrdinalIgnoreCase)
            || !volume.EndsWith('\\') || !Guid.TryParseExact(volume.AsSpan()[VolumePrefix.Length..^1], "B", out _))
            throw new IOException(Unsupported);
    }

    public static bool IsSupportedFileSystem(string format) => format.ToUpperInvariant()
        is "NTFS" or "REFS" or "EXFAT" or "FAT32";

    internal static bool HasStableIdentity(string format) => format.Equals("NTFS", StringComparison.OrdinalIgnoreCase)
        || format.Equals("ReFS", StringComparison.OrdinalIgnoreCase);

    static string RequireFormat(string format) => IsSupportedFileSystem(format) ? format : throw new IOException(Unsupported);

    internal static string SupportedFormat(string path) =>
        RequireFormat((LocalDrive(path) ?? throw new IOException(Unsupported)).DriveFormat);

    static bool Disconnected(int error) => error is 2 or 3 or 15 or 21 or 55 or 1112 or 1167;

    internal static string? ConnectedFormat(string path, string volume)
    {
        var drive = LocalDrive(path);
        if (drive == null || !drive.IsReady) return null;
        string format;
        try
        {
            if (!Native.VolumeId(drive).Equals(volume, StringComparison.OrdinalIgnoreCase)) return null;
            format = drive.DriveFormat;
        }
        // Media may be removed between IsReady and the identity or filesystem query.
        catch (System.ComponentModel.Win32Exception e) when (Disconnected(e.NativeErrorCode))
        { return null; }
        catch (IOException e) when (Disconnected(e.HResult & 0xffff))
        { return null; }
        return RequireFormat(format);
    }

    internal static string ExtendedPath(string path) => HasDriveLetter(path)
        ? @"\\?\" + path : throw new IOException(Unsupported);
}

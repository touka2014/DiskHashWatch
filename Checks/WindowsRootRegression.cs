using System.IO;
using DiskHashWatch;

internal static partial class Program
{
    static async Task WindowsRoots()
    {
        string area = Directory.CreateDirectory(Path.Combine(workspace, "windows-roots")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(area, "Archive")).FullName;
        var selected = Settings.Bind(root, new Settings { QuietSeconds = 1, IdleSeconds = 1, Weekly = false });
        string profile = ProfilePaths.StateHome(area);
        Check(profile == Path.Combine(area, "DiskHashWatch") && !Directory.Exists(profile),
            "the desktop and updater resolve the current profile without creating it");
        string home = Path.Combine(area, "windows-state");
        var good = new[] { "nTfS", "ReFS", "exFAT", "FAT32" };
        var unsupported = new[] { "ext2", "ext3", "ext4", "Btrfs", "UDF", "FAT", "RAW", "" };
        Check(good.All(FolderAccess.IsSupportedFileSystem) && !unsupported.Any(FolderAccess.IsSupportedFileSystem),
            "monitoring accepts the four supported Windows filesystems");
        foreach (string path in new[] { @"\\wsl$\Unknown\home", @"\\wsl.localhost\Unknown\home", "//WSL$/Unknown/home",
            @"\\example.invalid\share", @"\\?\UNC\example.invalid\share", @"\\.\" + root, @"\\?\" + root, @"C:relative" })
        {
            bool refused = false;
            try { Settings.Bind(path, selected); }
            catch (IOException) { refused = true; }
            Check(!FolderAccess.IsLocalDrivePath(path) && refused, "binding refuses a non-local or device path: " + path);
        }
        File.WriteAllText(Path.Combine(root, "sample.txt"), "Windows baseline");
        selected.Save(home);
        await using (var monitor = new MonitorEngine(Settings.Load(home), home, () => new SwitchGate { Allow = true }))
            await Wait(() => monitor.Data.ReadFiles("", "").SingleOrDefault()?.Expected == Sha("Windows baseline"), monitor);
        var alias = Settings.Bind(Path.Combine(area, ".", "archive") + Path.DirectorySeparatorChar, selected);
        await using (var reopened = new MonitorEngine(alias, home, startImmediately: false))
            Check(reopened.Data.ReadFiles("", "").Single().Expected == Sha("Windows baseline")
                && alias.Database(home) == selected.Database(home),
                "ordinary Windows case, dot-component and trailing-slash aliases reopen the original baseline");
    }
}

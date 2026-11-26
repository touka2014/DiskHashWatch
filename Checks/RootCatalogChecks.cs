using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DiskHashWatch;

internal static class RootCatalogChecks
{
    const string Item = "item.txt";
    static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    static string Scope(string root)
    {
        using var handle = Native.OpenMetadata(root);
        return Native.FileId(handle) ?? throw new IOException("The test requires an NTFS root file ID.");
    }

    static void EnableCaseSensitivity(string parent)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "fsutil.exe"))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "file", "setCaseSensitiveInfo", parent, "enable" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException("The NTFS root regression needs permission to enable case sensitivity on its temporary directory. "
                + process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd());
    }

    public static async Task RunAsync(string workspace, Action<bool, string> check)
    {
        string area = Directory.CreateDirectory(Path.Combine(workspace, "root-catalog")).FullName;
        string parent = Directory.CreateDirectory(Path.Combine(area, "case-sensitive")).FullName;
        EnableCaseSensitivity(parent);
        var upper = Settings.Bind(Directory.CreateDirectory(Path.Combine(parent, "Archive")).FullName, new());
        var lower = Settings.Bind(Directory.CreateDirectory(Path.Combine(parent, "archive")).FullName, new());
        check(Scope(upper.Root) != Scope(lower.Root), "fixture has two distinct live NTFS directories");
        string fresh = Path.Combine(area, "new-state");
        var previous = new Settings { Weekly = false, QuietSeconds = 1, IdleSeconds = 1 };
        foreach (var (root, content) in new[] { (upper.Root, "first"), (lower.Root, "second") })
        {
            var settings = Settings.Bind(root, previous);
            previous = settings;
            File.WriteAllText(Path.Combine(settings.Root, Item), content);
            await using var monitor = new MonitorEngine(settings, fresh, () => new Program.SwitchGate { Allow = true });
            string expected = Hash(content);
            await Program.Wait(() => monitor.Data.ReadFiles(Item, "").SingleOrDefault() is { Pending: false } file
                && file.Actual == expected, monitor);
            var row = monitor.Data.ReadFiles(Item, "").Single();
            check(!row.Pending && row.State == "ok" && row.Expected == expected && row.Actual == expected,
                $"case-sensitive root {Path.GetFileName(settings.Root)} keeps its own item.txt digest");
        }
        foreach (var (settings, content) in new[] { (upper, "first"), (lower, "second"), (upper, "first") })
        {
            previous = Settings.Bind(settings.Root, previous);
            await using var monitor = new MonitorEngine(previous, fresh, startImmediately: false);
            check(monitor.Data.ReadFiles("", "").Single().Expected == Hash(content),
                $"switching back to {Path.GetFileName(settings.Root)} reopens its original digest");
        }

        var ordinary = Settings.Bind(Directory.CreateDirectory(Path.Combine(area, "Ordinary")).FullName, new());
        string alias = Path.Combine(area, "ordinary");
        check(Scope(alias) == Scope(ordinary.Root)
            && ordinary.Database(fresh) == Settings.Bind(alias, ordinary).Database(fresh),
            "ordinary NTFS case aliases address the same catalog");
        var otherLetter = ordinary with { Root = "Z:" + ordinary.Root[2..] };
        check(otherLetter.Database(fresh) == ordinary.Database(fresh),
            "identical volume and directory identities select the same catalog across drive letters");
    }
}

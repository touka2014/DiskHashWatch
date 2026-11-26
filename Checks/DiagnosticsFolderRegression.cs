using System.IO;
using DiskHashWatch;

internal static class DiagnosticsFolderRegression
{
    public static void Run(string workspace, Action<bool, string> check)
    {
        string logical = Path.Combine(workspace, "诊断 folder, test");
        string visible = DiagnosticsFolder.Resolve(logical);
        check(Directory.Exists(visible), "an empty diagnostic folder has an accessible Explorer path");

        string marker = Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(logical, "monitor.jsonl"), marker);
        string resolved = DiagnosticsFolder.Resolve(logical);
        check(File.ReadAllText(Path.Combine(resolved, "monitor.jsonl")) == marker,
            "the shell-visible folder contains the actual writer's log");

        string alias = Path.Combine(workspace, "diagnostic-link");
        try { Directory.CreateSymbolicLink(alias, resolved); }
        catch (Exception e) when (e is UnauthorizedAccessException ||
            e is IOException && (e.HResult & 0xffff) == 1314)
        { return; } // Creating a link requires developer mode or a privileged test runner.
        try
        {
            check(DiagnosticsFolder.Resolve(alias) == resolved,
                "a redirected diagnostic folder is unfolded before handing it to Explorer");
        }
        finally { Directory.Delete(alias); }
    }
}

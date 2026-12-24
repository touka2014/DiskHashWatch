using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DiskHashWatch;
using Microsoft.Data.Sqlite;

internal static class IdentityRegression
{
    sealed class Idle : IReadGate
    {
        public int Load => 0;
        public ValueTask<bool> Ready(CancellationToken token) => ValueTask.FromResult(true);
        public void Dispose() { }
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string file, string existing, IntPtr reserved);

    public static async Task RunAsync(string workspace, Action<bool, string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(workspace, "identity", "monitored")).FullName;
        var home = Path.Combine(workspace, "identity", "catalog");
        var outside = Directory.CreateDirectory(Path.Combine(workspace, "identity", "outside")).FullName;
        var settings = Settings.Bind(root, new Settings { Review = ReviewMode.Custom, Weekly = false, QuietSeconds = 1, IdleSeconds = 1 });
        string At(string path) => Path.Combine(root, path);
        FileEntry? Row(MonitorEngine m, string path) =>
            m.Data.ReadFiles(Path.GetFileName(path), "").SingleOrDefault(f => f.RelativePath == path);
        async Task Wait(MonitorEngine m, Func<bool> predicate)
        {
            var clock = Stopwatch.StartNew();
            while (!predicate())
            {
                if (clock.Elapsed.TotalSeconds > 30)
                    throw new TimeoutException($"Identity reconciliation: {m.Activity} / {m.Data.ReadSummary()}");
                await Task.Delay(75);
            }
        }
        long Audit(string action, string source, string target)
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = settings.Database(home), Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM history WHERE action=$a AND path=$s AND newhash=$t";
            cmd.Parameters.AddWithValue("$a", action);
            cmd.Parameters.AddWithValue("$s", source);
            cmd.Parameters.AddWithValue("$t", target);
            return (long)cmd.ExecuteScalar()!;
        }
        MonitorEngine Engine() => new(settings, home, () => new Idle());
        Directory.CreateDirectory(At("folder"));
        foreach (var path in new[] { "root.bin", "edited", "copy-only", "swap", "folder/a", "folder/b", "hard1", "return",
            "source-with-conflict", "already-registered", "creation-guard" })
            File.WriteAllText(At(path), path);
        if (!CreateHardLinkW(At("hard2"), At("hard1"), IntPtr.Zero))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        string trusted = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(At("edited"))));
        await using (var m = Engine())
        {
            await Wait(m, () => m.Data.ReadSummary() is { Files: 12, Pending: 0 });
            File.Move(At("return"), Path.Combine(outside, "held"));
            await Wait(m, () => Row(m, "return")?.State == "missing");
            // Move the object back via an Added event after its old path was confirmed missing.
            File.Move(Path.Combine(outside, "held"), At("returned"));
            await Wait(m, () => Row(m, "returned") is { State: "ok", Pending: false });
            check(Row(m, "return") == null && Audit("rename-id", "return", "returned") == 1,
                "unpaired live move back from outside retains the missing object's baseline and logs both names");
        }
        long roundId;
        using (var catalog = new Catalog(settings.Database(home)))
            roundId = catalog.StartRound();
        Directory.Move(At("folder"), At("relocated"));
        File.Move(At("root.bin"), At(@"relocated\movie.bin"));
        File.Move(At("edited"), At("offline-edit"));
        File.WriteAllText(At("offline-edit"), "changed while offline");
        File.Copy(At("copy-only"), At("identical-copy"));
        File.Delete(At("copy-only"));
        File.Move(At("hard1"), At("hard3"));
        File.Move(At("swap"), At("new-object"));
        File.WriteAllText(At("swap"), "a new object occupies the old pathname");
        File.WriteAllText(At("new-object"), "the rotated file also changed");
        File.Move(At("source-with-conflict"), At("already-registered"), true);
        File.Move(At("creation-guard"), At("guard-mismatch"));
        File.SetCreationTimeUtc(At("guard-mismatch"), DateTime.UtcNow.AddDays(-2));
        File.Move(At("returned"), At("RETURNED"));
        await using (var m = Engine())
        {
            await Wait(m, () => m.Data.ReadSummary().Pending == 0
                && Row(m, "offline-edit")?.Actual != null && Row(m, @"relocated\movie.bin")?.Actual != null);
            check(Row(m, @"relocated\movie.bin")?.State == "ok" && Row(m, "root.bin") == null
                && Audit("rename-id", "root.bin", @"relocated\movie.bin") == 1,
                "offline NTFS move from root into a new folder follows the same baselined file");
            check(Row(m, @"relocated\a")?.State == "ok" && Row(m, @"relocated\b")?.State == "ok"
                && Row(m, @"folder\a") == null && Row(m, @"folder\b") == null,
                "offline folder renames reconcile individual file identities");
            check(Row(m, "offline-edit") is { State: "changed" } edited && edited.Expected == trusted
                && Row(m, "edited") == null, "an offline edit during a rename is compared to the pre-move hash");
            check(Row(m, "copy-only")?.State == "missing" && Row(m, "identical-copy")?.State == "ok",
                "identical copied bytes with a different NTFS file ID never silently resolve a missing path");
            check(Row(m, "hard1")?.State == "missing" && Row(m, "hard2")?.State == "ok" && Row(m, "hard3")?.State == "ok",
                "hard links keep independent pathname baselines during unpaired moves");
            check(Row(m, "swap")?.State == "changed" && Row(m, "new-object")?.State == "changed"
                && Row(m, "new-object")?.Expected == Row(m, "swap")?.Expected,
                "both the replacement and the rotated original keep the trusted hash if their bytes change offline");
            check(Row(m, "source-with-conflict")?.State == "missing" && Row(m, "already-registered")?.State == "changed",
                "a move onto a pre-existing baseline cannot overwrite that destination's expectation");
            check(Row(m, "creation-guard")?.State == "missing" && Row(m, "guard-mismatch")?.State == "ok",
                "an NTFS creation-time conflict blocks identity reconciliation");
            check(Row(m, "RETURNED")?.State == "ok" && Row(m, "returned") == null,
                "offline case-only rename updates the spelling of the verified NTFS object");
            await Wait(m, () => m.Data.Rounds().Single(r => r.Id == roundId).Ended > 0);
            var findings = m.Data.RoundFindings(roundId);
            var round = m.Data.Rounds().Single(r => r.Id == roundId);
            check(round.Done == round.Total && findings.Any(x => x.Path == "offline-edit" && x.State == "changed")
                && findings.All(x => x.Path != "root.bin" && x.Path != "edited" && !x.Path.StartsWith("folder\\")),
                "an interrupted verification round follows moved baselines with no stale jobs or duplicate completions");
        }
    }
}

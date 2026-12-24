using System.IO;
using System.Security.Cryptography;
using DiskHashWatch;

internal static class FolderPollingRegression
{
    internal static void DistinctClocks(string workspace, Action<bool, string> check)
    {
        using var db = new Catalog(Path.Combine(workspace, "portable-clocks.sqlite3"));
        const long modified = 1000;
        const long changeTime = 0; // Returned by FILE_BASIC_INFO on some FAT drivers.
        void Inventory(long editedTime)
        {
            db.BeginInventory();
            db.ObserveInventory([
                new("edited", null, FolderStamp: (editedTime, 1)),
                new("unchanged", null, FolderStamp: (modified, 1))
            ], 0);
            db.FinishInventory(true, false, false, 0, compareFolderSnapshot: true);
        }
        string original = Convert.ToHexStringLower(SHA256.HashData([0x41]));
        Inventory(modified);
        while (db.Next(false) is { } job)
            db.Record(job, "ok", "", original, 1, (changeTime, 1, "weak:" + job.Path), verifiedLastWrite: modified);
        Inventory(modified + 1);
        check(db.ReadSummary().Pending == 1 && db.Next(false) is { Path: "edited" },
            "portable polling distinguishes directory last-write time from a zero handle change time");
        var work = db.Next(false)!;
        string observed = Convert.ToHexStringLower(SHA256.HashData([0x42]));
        db.Record(work, "changed", "", observed, 1, (changeTime, 1, "weak:" + work.Path), verifiedLastWrite: modified + 1);
        Inventory(modified + 1);
        check(db.ReadSummary().Pending == 0 && db.Findings().Single() is { Path: "edited" } finding
            && finding.Expected == original && finding.Actual == observed,
            "unchanged portable metadata schedules no extra read after a mismatch; the trusted digest stays intact");
        db.Touch("watcher-first", 0, false);
        db.Record(db.Next(false)!, "ok", "", original, 1, (changeTime, 1, "weak:watcher-first"),
            verifiedLastWrite: modified);
        db.BeginInventory();
        db.ObserveInventory([new("watcher-first", null, FolderStamp: (modified, 1))], 0);
        db.FinishInventory(false, false, false, 0, compareFolderSnapshot: true);
        check(db.ReadSummary().Pending == 0,
            "a portable file already hashed after a notification is skipped by its first metadata scan");
    }

    sealed class OpenGate : IReadGate
    {
        public int Load => 0;
        public ValueTask<bool> Ready(CancellationToken token) => ValueTask.FromResult(true);
        public void Dispose() { }
    }

    public static async Task Run(string parent, string state, Action<bool, string> check)
    {
        string root = Directory.CreateDirectory(Path.Combine(parent, "folder-mode-" + Guid.NewGuid().ToString("N"))).FullName;
        var settings = Settings.Bind(root, new Settings { Review = ReviewMode.Custom, QuietSeconds = 1, IdleSeconds = 1, Weekly = false });
        string edited = Path.Combine(root, "edited.bin");
        string empty = Path.Combine(root, "empty.bin");
        const string baseline = "original";
        await File.WriteAllTextAsync(edited, baseline);
        await File.WriteAllBytesAsync(empty, []);
        await using var engine = new MonitorEngine(settings, state, () => new OpenGate(), startImmediately: false)
        {
            CreateWatcher = _ => throw new IOException("The test provider cannot subscribe to directory changes."),
            FolderInventorySeconds = 1
        };
        engine.Start();
        FileEntry? Entry(string name) => engine.Data.ReadFiles(name, "").SingleOrDefault(e => e.RelativePath == name);
        async Task Wait(Func<bool> test)
        {
            var deadline = Environment.TickCount64 + 20000;
            while (!test())
            {
                if (Environment.TickCount64 >= deadline)
                    throw new TimeoutException($"Folder reconciliation: {engine.Activity} / {engine.Data.ReadSummary()}");
                await Task.Delay(80);
            }
        }
        await Wait(() => Entry("edited.bin") is { State: "ok", Pending: false }
            && Entry("empty.bin") is { State: "ok", Pending: false });
        string? original = Entry("edited.bin")!.Expected;
        var untouched = Entry("empty.bin")!;
        check(!engine.WatchingDirectory && untouched.Expected == Convert.ToHexStringLower(SHA256.HashData(Array.Empty<byte>())),
            "folder polling verifies files including empty files when notifications are unavailable");
        await File.AppendAllTextAsync(edited, " updated");
        await File.WriteAllTextAsync(Path.Combine(root, "new.bin"), "discovered");
        await Wait(() => Entry("edited.bin") is { State: "changed", Pending: false }
            && Entry("new.bin") is { State: "ok", Pending: false });
        check(Entry("edited.bin")!.Expected == original && Entry("empty.bin")!.Seen == untouched.Seen,
            "a directory metadata change queues SHA-256 and preserves untouched verification times and the previous hash");
        File.Delete(Path.Combine(root, "new.bin"));
        await Wait(() => Entry("new.bin")?.State == "missing");
        check(Entry("new.bin")!.Expected != null, "complete folder polling confirms a removal while retaining its digest");
        if (engine.FileSystem is "FAT32" or "exFAT")
        {
            string hidden = Path.Combine(root, "silent.bin");
            await File.WriteAllTextAsync(hidden, "AAAA");
            await Wait(() => Entry("silent.bin") is { State: "ok", Pending: false });
            var stamp = File.GetLastWriteTimeUtc(hidden);
            await File.WriteAllTextAsync(hidden, "BBBB");
            File.SetLastWriteTimeUtc(hidden, stamp);
            engine.Verify();
            await Wait(() => Entry("silent.bin") is { State: "changed", Pending: false });
            check(Entry("silent.bin")!.Expected != Entry("silent.bin")!.Actual,
                "full SHA-256 verification detects equal-size portable edits with restored timestamps");
        }
    }
}

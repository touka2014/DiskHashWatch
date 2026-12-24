using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using DiskHashWatch;
using Microsoft.Data.Sqlite;

internal static class EventRegression
{
    sealed class Idle : IReadGate
    {
        public int Load => 0;
        public ValueTask<bool> Ready(CancellationToken token) => ValueTask.FromResult(true);
        public void Dispose() { }
    }

    static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    static async Task Wait(Func<bool> condition, string description, int seconds = 20)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed.TotalSeconds > seconds)
                throw new TimeoutException("Watcher regression: " + description);
            await Task.Delay(80);
        }
    }

    static FileEntry? Row(MonitorEngine engine, string path) =>
        engine.Data.ReadFiles(Path.GetFileName(path), "").FirstOrDefault(f => f.RelativePath == path);

    static void CheckPartialCoverage(string container, Action<bool, string> check)
    {
        // Feed exact enumeration boundaries into the catalog rather than relying
        // on which test accounts can bypass a directory ACL. Only "visible" was
        // enumerated; "unseen" must keep its state until coverage is confirmed.
        string database = Path.Combine(container, "coverage.sqlite3");
        void Inventory(Catalog db, bool complete)
        {
            db.BeginInventory();
            db.ObserveInventory([new("visible", null)], 0);
            db.FinishInventory(complete, false, true, 0L);
        }
        using (var db = new Catalog(database))
        {
            db.Discover(["visible", "unseen"], 0);
            while (db.Next(false) is { } file) db.Record(file, "ok", "", Digest(file.Path), 1);
            db.BeginWatchGap("incomplete");
            Inventory(db, false);
            var only = db.Next(false)!;
            check(only.Path == "visible" && db.ReadSummary().Pending == 1, "an incomplete sweep leaves unseen paths alone");
            db.Record(only, "ok", "", only.Hash, 1);
        }
        using (var db = new Catalog(database))
        {
            Inventory(db, false);
            check(db.Next(false) == null && db.Meta("watchGap") == "1",
                "incomplete recovery retries do not rehash previously queued archive files");
            Inventory(db, true);
            check(db.Next(false)?.Path == "unseen" && db.Meta("watchGap") == "0",
                "confirmed coverage queues the missing path and closes recovery atomically");
        }
    }

    public static async Task RunAsync(string workspace, Action<bool, string> check)
    {
        var container = Directory.CreateDirectory(Path.Combine(workspace, "events")).FullName;
        CheckPartialCoverage(container, check);
        string root = Directory.CreateDirectory(Path.Combine(container, "files")).FullName;
        string home = Path.Combine(container, "state");
        string At(string name) => Path.Combine(root, name);
        var settings = Settings.Bind(root, new Settings { Review = ReviewMode.Custom, Weekly = false, QuietSeconds = 1, IdleSeconds = 1 });
        var diskGate = () => new Idle();
        const string original = "trusted bytes", replacement = "altered bytes";
        foreach (string name in new[] { "saved", "without-backup", "split", "lost", "unchanged", "removed" })
            File.WriteAllText(At(name), original);
        Directory.CreateDirectory(At(@"old\nested"));
        File.WriteAllText(At(@"old\nested\report"), original);
        await using (var engine = new MonitorEngine(settings, home, diskGate))
        {
            await Wait(() => engine.Data.ReadSummary().Files == 7, "initial inventory");
            foreach (var (name, backup) in new[] { ("saved", true), ("without-backup", false) })
            {
                string temp = At("editor.tmp");
                File.WriteAllText(temp, replacement);
                File.Replace(temp, At(name), backup ? At(name + ".bak") : null);
                await Wait(() => Row(engine, name)?.Actual == Digest(replacement), "atomic save of " + name);
                check(Row(engine, name) is { State: "changed" } row && row.Expected == Digest(original)
                    && !engine.Data.Findings().Any(f => f.Path.StartsWith("~RF", StringComparison.OrdinalIgnoreCase)),
                    "atomic save preserves original checksum" + (backup ? " with backup" : " without backup"));
            }
            File.Move(At("split"), At("split.bak"));
            await Wait(() => Row(engine, "split.bak") is { State: "ok" } && Row(engine, "split") == null,
                "ordinary rename settled in its own event batch");
            File.WriteAllText(At("temp-replacement"), replacement);
            File.Move(At("temp-replacement"), At("split"));
            await Wait(() => Row(engine, "split")?.State == "changed", "old name restored across batches");
            check(Row(engine, "split")?.Expected == Digest(original), "replacement split over two watcher batches");

            engine.Pause(true);
            await Wait(() => engine.Activity.Stage == "已暂停", "pause before file rotation");
            File.Move(At("saved.bak"), At("rotated-copy"));
            File.WriteAllText(At("saved.bak"), replacement);
            File.WriteAllText(At("rotated-copy"), replacement);
            engine.Pause(false);
            await Wait(() => Row(engine, "rotated-copy")?.State == "changed" &&
                Row(engine, "saved.bak")?.State == "changed", "rotated file and reused name");
            check(Row(engine, "rotated-copy")?.Expected == Digest(original) && Row(engine, "saved.bak")?.Expected == Digest(original),
                "a reused source filename and its rotated copy both retain the trusted checksum");
            engine.Pause(true);
            await Wait(() => engine.Activity.Stage == "已暂停", "pause before directory rotation");
            Directory.Move(At("old"), At("renamed"));
            Directory.CreateDirectory(At("old"));
            File.WriteAllText(At(@"renamed\nested\report"), replacement);
            engine.Pause(false);
            await Wait(() => Row(engine, @"renamed\nested\report")?.State == "changed", "renamed subtree edit");
            check(Row(engine, @"old\nested\report") == null &&
                Row(engine, @"renamed\nested\report")?.Expected == Digest(original), "rotating and recreating a directory carries nested baselines");
            Directory.Move(At("renamed"), Path.Combine(container, "outside"));
            await Wait(() => Row(engine, @"renamed\nested\report")?.State == "missing", "directory move out");
            check(true, "moving a whole directory out queues its files");

            const string manifestPath = @"Album\Track.DAT";
            string manifest = Path.Combine(container, "trusted.sha256");
            File.WriteAllText(manifest, Digest(original) + "  Album/Track.DAT\n");
            engine.Data.ImportReference(manifest, root);
            Directory.CreateDirectory(At("album"));
            File.WriteAllText(At(@"album\track.dat"), original);
            await Wait(() => Row(engine, manifestPath)?.State == "ok", "preimported mixed spelling");
            Directory.Move(At("album"), At("collection"));
            File.WriteAllText(At(@"collection\track.dat"), replacement);
            await Wait(() => engine.Data.Findings().Any(f => f.Path.Equals(@"collection\track.dat",
                StringComparison.OrdinalIgnoreCase) && f.Expected == Digest(original) && f.State == "changed"),
                "mixed-spelling directory move");
            Directory.Move(At("collection"), Path.Combine(container, "removed-collection"));
            await Wait(() => engine.Data.Findings().Any(f => f.Path.Equals(@"collection\track.dat",
                StringComparison.OrdinalIgnoreCase) && f.State == "missing"), "mixed-spelling directory removal");
            check(Row(engine, manifestPath) == null, "a preimported case variant follows folder moves and removals");

            // Suppress actual Windows notifications while changing files, then
            // deliver the very error raised by ReadDirectoryChangesW on overflow.
            var watcher = (FileSystemWatcher)typeof(MonitorEngine).GetField("watcher",
                BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine)!;
            watcher.EnableRaisingEvents = false;
            File.WriteAllText(At("lost"), replacement);
            File.Delete(At("removed"));
            typeof(FileSystemWatcher).GetMethod("OnError", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(watcher, [new ErrorEventArgs(new InternalBufferOverflowException())]);
            await Wait(() => Row(engine, "lost")?.State == "changed" && Row(engine, "removed")?.State == "missing",
                "reconcile lost modification and deletion");
            check(true, "lost notifications force revalidation of known files and missing paths");
            check(engine.WatchingDirectory, "directory notifications resume after a recoverable buffer overflow");

            // Force a write timeout on the monitor connection, then release
            // the competing writer. The same batch must eventually commit.
            var connection = (SqliteConnection)typeof(Catalog).GetField("db",
                BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(engine.Data)!;
            connection.DefaultTimeout = 1;
            using (var writer = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = settings.Database(home),
                Pooling = false
            }.ToString()))
            {
                writer.Open();
                using var locked = writer.BeginTransaction();
                File.WriteAllText(At("unchanged"), replacement);
                await Wait(() => engine.Activity is { Stage: "等待恢复", Note: CatalogFault.Busy },
                    "SQLite writer contention", 25);
                locked.Rollback();
            }
            await Wait(() => Row(engine, "unchanged")?.Actual == Digest(replacement), "replaying writer-contended batch");
            check(Row(engine, "unchanged")?.State == "changed", "events survive a SQLite write timeout");
        }

        long seen;
        await using (var monitor = new MonitorEngine(settings, home, diskGate))
        {
            await Wait(() => monitor.Activity.Stage == "监听中", "inventory after reconnect");
            seen = Row(monitor, "saved")!.Seen;
        }
        var mtime = File.GetLastWriteTimeUtc(At("lost"));
        File.WriteAllText(At("lost"), original);
        File.SetLastWriteTimeUtc(At("lost"), mtime);
        await using (var monitor = new MonitorEngine(settings, home, diskGate))
        {
            await Wait(() => Row(monitor, "lost")?.State == "ok", "offline change with restored last-write time");
            check(Row(monitor, "saved")!.Seen == seen, "restart detects offline edits while avoiding rereads of unchanged files");
            monitor.Pause(true);
            await Wait(() => monitor.Activity.Stage == "已暂停", "pause before interrupted recovery");
            // Exercise the notification-only fallback even on an elevated NTFS test machine.
            typeof(MonitorEngine).GetField("journal", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(monitor, null);
            var watcher = (FileSystemWatcher)typeof(MonitorEngine).GetField("watcher",
                BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(monitor)!;
            typeof(FileSystemWatcher).GetMethod("OnError", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(watcher, [new ErrorEventArgs(new InternalBufferOverflowException())]);
            await Wait(() => monitor.InventoryNotice == "监听通知中断，正在重新核对监控范围", "persist recovery marker");
            await Task.Delay(1100);
        }
        await using (var monitor = new MonitorEngine(settings, home, diskGate))
        {
            monitor.Pause(false);
            await Wait(() => Row(monitor, "saved")?.Seen > seen, "mandatory reread after interrupted watcher recovery");
            check(true, "restart resumes an interrupted overflow recovery even for unchanged timestamps");
            File.Move(At("saved"), At("saved.offline-backup"));
            File.Move(At("lost"), At("lost.offline-backup"));
            await Wait(() => Row(monitor, "saved.offline-backup")?.Expected == Digest(original)
                && Row(monitor, "lost.offline-backup")?.Expected == Digest(original)
                && Row(monitor, "saved") == null && Row(monitor, "lost") == null, "retired names before shutdown");
            monitor.Pause(true);
            await Wait(() => monitor.Activity.Stage == "已暂停", "hold startup sweep to exercise early event cleanup");
        }
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = settings.Database(home),
            Pooling = false
        }.ToString()))
        {
            connection.Open();
            connection.CreateFunction<string, string>("dhw_fold", value => value.ToUpperInvariant(), isDeterministic: true);
            using var age = connection.CreateCommand();
            age.CommandText = "UPDATE renameOrigins SET until=0 WHERE path IN ('saved','lost')";
            if (age.ExecuteNonQuery() != 2) throw new InvalidOperationException("Missing test rename history");
        }
        File.WriteAllText(At("SAVED"), "changed with different casing while offline");
        File.WriteAllText(At("lost"), "changed while offline");
        await using (var monitor = new MonitorEngine(settings, home, diskGate))
        {
            await Wait(() => monitor.Activity.Stage == "已暂停", "new watcher before coverage");
            File.WriteAllText(At("arrival"), "unrelated event");
            await Wait(() => Row(monitor, "arrival") != null, "process unrelated event before startup enumeration");
            monitor.Pause(false);
            await Wait(() => Row(monitor, "SAVED")?.State == "changed" && Row(monitor, "lost")?.State == "changed",
                "old and case-variant names reappeared while offline");
            check(Row(monitor, "SAVED")!.Expected == Digest(original) && Row(monitor, "lost")!.Expected == Digest(original),
                "retained rename baselines survive long offline replacements and early event cleanup");
        }
    }
}

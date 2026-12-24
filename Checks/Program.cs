using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DiskHashWatch;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    static readonly string workspace = Path.Combine(
        Path.GetTempPath(),
        "DiskHashWatch-check-" + Guid.NewGuid().ToString("N")
    );
    static int passed;

    static void Check(bool ok, string name)
    {
        if (!ok)
            throw new Exception(name);
        Console.WriteLine("PASS " + name);
        passed++;
    }

    internal static async Task Wait(Func<bool> condition, MonitorEngine engine, int seconds = 18)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed.TotalSeconds > seconds)
                throw new Exception($"Timeout: {engine.Activity} / {engine.Data.ReadSummary()}");
            await Task.Delay(80);
        }
    }

    internal sealed class SwitchGate : IReadGate
    {
        public volatile bool Allow;
        public int Load => Allow ? 0 : 100;

        public ValueTask<bool> Ready(CancellationToken token) => ValueTask.FromResult(Allow);

        public void Dispose() { }
    }

    static string Sha(string s) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    public static async Task<int> Main(string[] args)
    {
        if (args is ["--folder-fallback", var folderParent])
        {
            await FolderPollingRegression.Run(folderParent, workspace, Check);
            return 0;
        }
        if (args is ["--directory-inventory", var inventoryParent])
        {
            DirectoryInventoryRegression.Run(inventoryParent, Check);
            return 0;
        }
        if (args is ["--round-interrupt", var catalog, var phase])
        {
            await InterruptRound(catalog, phase);
            return 0;
        }
        if (args is ["--crash-fixture", var filename])
        {
            using var fixture = new Catalog(filename);
            fixture.Discover(["a", "b"], 0);
            for (int i = 0; i < 2; i++)
            {
                var item = fixture.Next(false)!;
                fixture.Record(item, "ok", "", Sha(item.Path), 1);
            }
            fixture.StartRound();
            var first = fixture.Next(true)!;
            fixture.Record(first, "ok", "", first.Hash, 1);
            Console.WriteLine("COMMITTED");
            Console.Out.Flush();
            await Task.Delay(Timeout.Infinite);
            return 0;
        }
        var screenshot = args.FirstOrDefault(value =>
            !value.StartsWith("--", StringComparison.Ordinal)
        );
        Directory.CreateDirectory(workspace);
        try
        {
            if (args is ["--volume-metadata"]) { await VolumeMetadataChecks(); return 0; }
            if (args is ["--integrity"]) { await IntegrityPolicy(); return 0; }
            if (args is ["--review"]) { await ReviewChecks(); return 0; }
            if (args is ["--move-ranking"]) { MovePriority(); return 0; }
            if (args is ["--endurance"]) { await Endurance(); return 0; }
            if (args is ["--catalog-guards"]) { await CatalogGuards(); return 0; }
            if (args is ["--catalog-paths"]) { await CatalogPaths(); return 0; }
            if (args is ["--audit-removal"]) { await RemovalAudit(); return 0; }
            if (args is ["--busy-inventory"]) { await BusyInventory(); return 0; }
            if (args is ["--crash-recovery"])
            {
                await CrashRecovery(workspace);
                return 0;
            }
            if (args is ["--root-catalog"])
            {
                await RootCatalogChecks.RunAsync(workspace, Check);
                return 0;
            }
            if (args is ["--windows-roots"])
            {
                await WindowsRoots();
                return 0;
            }
            if (args is ["--portable-clocks"])
            {
                FolderPollingRegression.DistinctClocks(workspace, Check);
                return 0;
            }
            if (args is ["--root-replacement"])
            {
                await RootReplacement();
                return 0;
            }
            if (args is ["--root-restart"])
            {
                await RootRestartReplacement();
                return 0;
            }
            if (args is ["--journal-fixture", var journalRoot])
            {
                IncrementalJournalRegression.Synthetic(workspace, Check);
                await IncrementalJournalRegression.Live(journalRoot, workspace, Check);
                return 0;
            }
            if (args.Contains("--visual-only"))
            {
                if (screenshot == null)
                    throw new ArgumentException(
                        "Pass an overview PNG output path with --visual-only."
                    );
                await VisualChecks.RunAsync(workspace, screenshot, Check);
                Console.WriteLine($"{passed} visual checks passed.");
                return 0;
            }
            if (args.Any(value => value.StartsWith("--", StringComparison.Ordinal) && value != "--scale"))
                throw new ArgumentException("Unrecognized check option.");
            var root = Directory.CreateDirectory(Path.Combine(workspace, "盘 ①")).FullName;
            var home = Directory.CreateDirectory(Path.Combine(workspace, "state")).FullName;
            var settings = Settings.Bind(
                root,
                new Settings
                {
                    Review = ReviewMode.Custom, // Legacy explicit missing-file alerts.
                    QuietSeconds = 1,
                    IdleSeconds = 1,
                    Weekly = false,
                }
            );
            var physical = Native.DiskNumber(root);
            using (var h = Native.OpenCounter(physical))
            {
                var a = Native.Counter(h);
                await Task.Delay(300);
                var b = Native.Counter(h);
                Check(
                    b.Time > a.Time && b.Idle >= a.Idle,
                    "physical disk busy-time counter and identity"
                );
            }
            using (var pdh = new DiskGate(settings, true))
            {
                _ = await pdh.Ready(default);
                Check(pdh.Load is >= 0 and <= 100, "PDH physical-instance fallback");
            }
            var local = DateTime.Today.AddDays(3).AddHours(11);
            var sch = settings with { Weekday = local.DayOfWeek, MinuteOfDay = 12 * 60 };
            Check(
                sch.LatestSlot(local) == local.Date.AddDays(-7).AddHours(12)
                    && sch.LatestSlot(local.AddHours(1)) == local.Date.AddHours(12),
                "weekly boundary and missed schedule"
            );
            await ReviewChecks();
            MovePriority();
            await RemovalAudit();
            await CatalogPaths();
            await CatalogGuards();
            await Endurance();
            await BusyInventory();
            await Storage(settings, home);
            JournalRegression.Run(Check);
            await VolumeMetadataChecks();
            await WindowsRoots();
            IncrementalJournalRegression.Synthetic(workspace, Check);
            DirectoryInventoryRegression.Run(workspace, Check);
            FolderPollingRegression.DistinctClocks(workspace, Check);
            await FolderPollingRegression.Run(workspace, home, Check);
            CatalogRegression.Run(workspace, Check);
            await ResolutionRegression.RunAsync(workspace, Check);
            await ReadRegression.Run(workspace, Check);
            await DiagnosticsRegression.RunAsync(workspace, Check);
            DiagnosticsFolderRegression.Run(workspace, Check);
            await Integration(settings, home);
            await EventRegression.RunAsync(workspace, Check);
            await IdentityRegression.RunAsync(workspace, Check);
            await RootCatalogChecks.RunAsync(workspace, Check);
            await RootReplacement();
            await RootRestartReplacement();
            await MissedSchedule(settings, home);
            await CrashRecovery(home);
            if (args.Contains("--scale"))
                Scale(home);
            if (screenshot != null)
                await VisualChecks.RunAsync(workspace, screenshot, Check);
            Console.WriteLine($"{passed} checks passed.");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            if (e is SqliteException sql)
                Console.Error.WriteLine($"SQLite extended error code: {sql.SqliteExtendedErrorCode}");
            return 1;
        }
        finally
        {
            var parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
            if (
                Path.GetDirectoryName(workspace)!.Equals(parent, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(workspace).StartsWith("DiskHashWatch-check-")
            )
                Directory.Delete(workspace, true);
        }
    }

    static Task Storage(Settings s, string home)
    {
        using var c = new Catalog(Path.Combine(home, "unit.sqlite3"));
        var now = Paths.Now;
        c.Discover(["x", "y"], 0);
        var x = c.Next(false)!;
        c.Record(x, "ok", "", Sha(x.Path), 8);
        var y = c.Next(false)!;
        c.Record(y, "ok", "", Sha(y.Path), 3);
        Check(c.ReadSummary().Bytes == 11 && c.ReadSummary().Files == 2, "baseline totals");
        c.Touch(x.Path, 0, false);
        var stale = c.Next(false)!;
        c.Touch(x.Path, 0, false);
        c.Record(stale, "changed", "stale", Sha("bad"), 9);
        Check(
            c.ReadSummary().Faults == 0 && c.ReadSummary().Pending == 1,
            "concurrent baseline update rejected"
        );
        c.StartRound();
        var job = c.Next(true)!;
        c.Record(job, "changed", "bitflip", Sha("corruption"), 8);
        var other = c.Next(true)!;
        c.Record(other, "ok", "", other.Hash, 3);
        Check(
            c.Rounds()[0] is { Done: 2, Faults: 1 } && c.Findings()[0].Expected == Sha(job.Path),
            "round accounting and immutable baseline"
        );
        var report = Path.Combine(home, "report.jsonl");
        c.Export(report, c.Rounds()[0].Id);
        Check(
            File.ReadAllLines(report).Length == 2 && File.ReadAllText(report).Contains("bitflip"),
            "historical per-file report"
        );
        c.Approve(c.Findings().Single());
        var appr = c.Next(false)!;
        c.Record(appr, "changed", "changed again", Sha("third"), 8);
        Check(c.Findings()[0].Expected == Sha(job.Path), "approval bound to displayed digest");
        c.Approve(c.Findings().Single());
        appr = c.Next(false)!;
        c.Record(appr, "changed", "", Sha("third"), 8);
        Check(c.ReadSummary().Faults == 0, "explicit accepted version reverified");
        var past = c.RoundFindings(c.Rounds()[0].Id).Single();
        Check(
            past.Path == job.Path
                && past.Expected == Sha(job.Path)
                && past.Actual == Sha("corruption"),
            "recorded round detail retains both historical hashes after a later approval"
        );
        var mf = Path.Combine(home, "trusted.sha256");
        File.WriteAllText(mf, Sha("p") + "  子/源.txt\n");
        Check(
            c.ImportReference(mf, s.Root) == 1 && c.ImportReference(mf, s.Root) == 0,
            "trusted relative-path manifest is idempotent"
        );
        var seeded = c.Next(false)!;
        c.Record(seeded, "changed", "mismatch", Sha("q"), 1);
        Check(c.Findings()[0].Expected == Sha("p"), "initial wrong copy detected");
        File.WriteAllText(mf, Sha("a") + "  before-rollback\n" + Sha("x") + "  ../outside\n");
        bool rolled = false;
        try
        {
            c.ImportReference(mf, s.Root);
        }
        catch (InvalidDataException)
        {
            rolled = true;
        }
        Check(rolled && !c.Known("before-rollback"), "invalid manifest rolls back atomically");
        var bench = Stopwatch.StartNew();
        c.Discover(Enumerable.Range(0, 10000).Select(i => $"bench\\{i:000000}"), now + 100);
        Console.WriteLine(
            $"INFO inserted 10,000 inventory paths in {bench.ElapsedMilliseconds} ms"
        );
        int pageSize = Catalog.ViewPageSize;
        var page = c.ReadFiles(@"BeNcH\", "");
        var following = c.ReadFiles(@"BeNcH\", page[pageSize - 1].RelativePath);
        Check(
            page.Count == pageSize + 1
                && following.Count == pageSize + 1
                && page[pageSize].RelativePath == following[0].RelativePath
                && !page.Take(pageSize)
                    .Select(f => f.RelativePath)
                    .Intersect(following.Select(f => f.RelativePath))
                    .Any(),
            "file inventory pagination preserves every row across a cursor boundary"
        );
        var lastPage = c.ReadFiles(@"BENCH\", @"bench\009998");
        Check(
            lastPage.Count == 1 && lastPage[0].Name == "009999",
            "inventory search preserves its filter on the last page"
        );
        return Task.CompletedTask;
    }

    static async Task Integration(Settings s, string home)
    {
        var gate = new SwitchGate();
        MonitorEngine? e = null;
        var first = Path.Combine(s.Root, "原件.txt");
        File.WriteAllText(first, "123");
        try
        {
            e = new MonitorEngine(s, home, () => gate);
            await Wait(() => e.Activity.Stage == "等待磁盘空闲", e);
            await Task.Delay(1300);
            Check(e.Data.ReadSummary() is { Files: 0, Pending: 0 }, "busy drive defers inventory and new file hashing");
            gate.Allow = true;
            await Wait(() => e.Data.ReadSummary().Files == 1, e);
            var second = Path.Combine(s.Root, "视频.txt");
            File.WriteAllText(second, "abc");
            var empty = Path.Combine(s.Root, "empty");
            File.WriteAllBytes(empty, []);
            await Wait(() => e.Data.ReadSummary().Files == 3, e);
            Check(true, "watcher registers new and zero-length files");
            e.Pause(true);
            await Wait(() => e.Activity.Stage == "已暂停", e);
            var originalTime = File.GetLastWriteTimeUtc(first);
            File.WriteAllText(first, "124");
            File.SetLastWriteTimeUtc(first, originalTime);
            File.Move(second, Path.Combine(s.Root, "改名.txt"));
            e.Verify();
            await Wait(() => e.Data.Rounds().Count == 1, e);
            Check(e.Data.Rounds()[0].Ended == 0, "pause keeps durable round pending");
            e.Pause(false);
            await Wait(() => e.Data.Rounds()[0].Ended > 0, e);
            var findings = e.Data.Findings();
            Check(
                findings.Any(f =>
                    f.Path == "原件.txt" && f.Expected == Sha("123") && f.Actual == Sha("124")
                ),
                "same size and timestamp corruption detected"
            );
            Check(
                e.Data.Known("改名.txt") && !e.Data.Known("视频.txt"),
                "observed rename preserves recorded path and baseline"
            );
            File.Delete(empty);
            await Wait(() => e.Data.Findings().Any(f => f.State == "missing"), e);
            Check(true, "file deletion reported");
            var lockPath = Path.Combine(s.Root, "写入中.bin");
            using (
                var held = new FileStream(
                    lockPath,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.ReadWrite
                )
            )
            {
                held.WriteByte(0x51);
                held.Flush();
                await Wait(
                    () =>
                        e.Data.Findings().Any(f => f.Path == "写入中.bin" && f.State == "unstable"),
                    e
                );
                Check(true, "open writer cannot establish a baseline");
                held.WriteByte(0x52);
            }
            File.SetLastWriteTimeUtc(lockPath, DateTime.UtcNow);
            await Wait(() => e.Data.ReadSummary().Files == 4, e);
            e.Pause(true);
            await Wait(() => e.Activity.Stage == "已暂停", e);
            e.Verify();
            await Wait(() => e.Data.Rounds().Count == 2, e);
            await e.DisposeAsync();
            e = null;
            Directory.CreateDirectory(Path.Combine(s.Root, "离线新增"));
            File.WriteAllText(Path.Combine(s.Root, "离线新增", "a"), "new");
            e = new MonitorEngine(s, home, () => gate);
            Check(e.Paused, "pause state survives restart");
            e.Pause(false);
            await Wait(() => e.Data.Rounds()[0].Ended > 0 && e.Data.ReadSummary().Files == 5, e);
            Check(true, "interrupted round resumes and downtime additions reconciled");
            string oldRoot = s.Root + ".offline";
            Directory.Move(s.Root, oldRoot);
            await Wait(() => e.Activity.Stage == "等待恢复", e);
            Check(
                e.Data.Findings().Count == 2,
                "offline directory does not mark whole collection missing"
            );
            Directory.Move(oldRoot, s.Root);
            await Wait(() => e.Activity.Stage == "监听中", e);
            var f = e.Data.Findings().Single(item => item.State == "changed");
            e.Accept(f);
            await Wait(() => e.Data.ReadSummary().Faults == 1, e);
            var output = Path.Combine(home, "all.sha256");
            e.Data.Export(output);
            Check(
                File.ReadAllText(output).Contains(Sha("124")),
                "reconnect, accepted version and manifest export"
            );
        }
        finally
        {
            if (e != null)
                await e.DisposeAsync();
        }
    }

    static async Task MissedSchedule(Settings original, string home)
    {
        var root = Directory.CreateDirectory(Path.Combine(workspace, "补跑")).FullName;
        var slot = DateTime.Now.AddMinutes(-2);
        var s = Settings.Bind(
            root,
            original with
            {
                Weekly = true,
                Weekday = slot.DayOfWeek,
                MinuteOfDay = slot.Hour * 60 + slot.Minute,
                ScheduleFrom = new DateTimeOffset(slot.AddDays(-1)).ToUnixTimeSeconds(),
            }
        );
        var bytes = new byte[12 * 1024 * 1024 + 7];
        Random.Shared.NextBytes(bytes);
        var name = "归档.bin";
        var file = Path.Combine(root, name);
        await File.WriteAllBytesAsync(file, bytes);
        var originalHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var expected = Path.Combine(home, "archive.sha256");
        File.WriteAllText(expected, originalHash + "  " + name + "\n");
        using (var db = new Catalog(s.Database(home)))
            db.ImportReference(expected, root);
        var stamp = File.GetLastWriteTimeUtc(file);
        using (var f = File.OpenWrite(file))
        {
            f.Position = bytes.Length / 2;
            f.WriteByte((byte)(bytes[bytes.Length / 2] ^ 1));
        }
        File.SetLastWriteTimeUtc(file, stamp);
        var gate = new SwitchGate { Allow = true };
        await using (var e = new MonitorEngine(s, home, () => gate))
        {
            await Wait(() => e.Data.Rounds().FirstOrDefault()?.Ended > 0, e);
            Check(
                e.Data.Rounds()[0] is { Total: 1, Faults: 1 }
                    && e.Data.Findings()[0].Expected == originalHash,
                "missed weekly scan catches offline single-bit change in middle of 12 MiB at same mtime"
            );
        }
        await using (var e = new MonitorEngine(s, home, () => gate))
        {
            await Wait(() => e.Activity.Stage == "监听中", e);
            Check(e.Data.Rounds().Count == 1, "calendar slot deduplicated after restart");
        }
        await using (
            var e = new MonitorEngine(s with { Volume = @"\\?\Volume{ba3943b1-118e-40b6-8a82-4403b59af007}\" }, home, () =>
                gate
            )
        )
        {
            await Wait(() => e.Activity.Stage == "等待恢复", e);
            Check(e.Data.ReadSummary().Files == 0, "wrong volume remains offline");
        }
    }

    static async Task CrashRecovery(string home)
    {
        string dbFile = Path.Combine(home, "abrupt.sqlite3");
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add("--crash-fixture");
        start.ArgumentList.Add(dbFile);
        using (var child = Process.Start(start)!)
        {
            try
            {
                if (
                    await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15))
                    != "COMMITTED"
                )
                    throw new Exception("Crash fixture failed");
            }
            finally
            {
                if (!child.HasExited)
                    child.Kill();
                await child.WaitForExitAsync();
            }
        }
        // Keep the original crash replay independent of the injected sharing conflict.
        string copy = Path.Combine(home, "locked-recovery.sqlite3");
        File.Copy(dbFile, copy);
        File.Copy(dbFile + "-wal", copy + "-wal");
        VerifyRecoveredRound(dbFile);
        using var wal = new FileStream(copy + "-wal", FileMode.Open, FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);
        wal.Lock(0, 32);
        bool observed = false;
        int openingThread = Environment.CurrentManagedThreadId;
        void ReleaseWalOnReadError(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            // Release on the first managed read failure, independent of native retry
            // timing and runner load. The catalog must finish opening on its own.
            if (!observed && Environment.CurrentManagedThreadId == openingThread
                && e.Exception is SqliteException { SqliteExtendedErrorCode: 266 }) // SQLITE_IOERR_READ
            {
                observed = true;
                wal.Unlock(0, 32);
            }
        }
        AppDomain.CurrentDomain.FirstChanceException += ReleaseWalOnReadError;
        try
        {
            VerifyRecoveredRound(copy);
            Check(observed, "WAL recovery succeeded after a real Windows byte-range lock interrupted the read");
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= ReleaseWalOnReadError;
        }
    }

    static void VerifyRecoveredRound(string dbFile)
    {
        using var db = new Catalog(dbFile);
        var r = db.Rounds()[0];
        Check(
            r is { Done: 1, Total: 2, Ended: 0 } && db.ReadSummary().Files == 2
                && db.ReadFiles("", "").OrderBy(f => f.RelativePath).Select(f => (f.RelativePath, f.Expected))
                    .SequenceEqual([("a", Sha("a")), ("b", Sha("b"))]),
            "abrupt process termination preserves committed work"
        );
        var next = db.Next(true)!;
        db.Record(next, "ok", "", next.Hash, 1);
        Check(
            db.Rounds()[0].Ended > 0 && db.Next(true) == null,
            "reopened round resumes without counting a file twice"
        );
    }

    static void Scale(string home)
    {
        int total = 550381;
        using var db = new Catalog(Path.Combine(home, "scale.sqlite3"));
        var watch = Stopwatch.StartNew();
        string digest = Sha("scale");
        string manifest = Path.Combine(home, "scale.sha256");
        using (var f = new StreamWriter(manifest))
            for (int i = 0; i < total; i++)
                f.WriteLine($"{digest}  archive/{i / 1000:D4}/{i:D7}.bin");
        db.ImportReference(manifest, home);
        var elapsed = watch.Elapsed;
        watch.Restart();
        db.StartRound();
        var s = db.ReadSummary();
        Check(
            s.Files == total && s.Pending == total && s.Latest?.Total == total,
            "550,381-record catalog and durable round snapshot"
        );
        Console.WriteLine(
            $"INFO reference import {elapsed.TotalSeconds:F2}s; weekly snapshot + summary {watch.Elapsed.TotalSeconds:F2}s; synthetic records only"
        );
        long initial = GC.GetTotalAllocatedBytes();
        watch.Restart();
        var page = db.ReadFiles("", "");
        var pageMs = watch.ElapsedMilliseconds;
        watch.Restart();
        var search = db.ReadFiles("0550380.bin", "");
        var searchMs = watch.ElapsedMilliseconds;
        watch.Restart();
        var findings = db.ReviewItems("", "all", new Settings { Review = ReviewMode.Smart });
        var issueMs = watch.ElapsedMilliseconds;
        Check(page.Count == Catalog.ViewPageSize + 1 && search.Count == 1 && findings.Count == 0,
            "large catalog paging, last-file search and issue filtering");
        Console.WriteLine($"INFO first page {pageMs} ms, search {searchMs} ms, issues {issueMs} ms, allocated {GC.GetTotalAllocatedBytes() - initial} bytes");
    }
}

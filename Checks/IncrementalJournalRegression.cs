using System.Diagnostics;
using System.IO;
using System.Text;
using DiskHashWatch;
using Microsoft.Data.Sqlite;

internal static class IncrementalJournalRegression
{
    static byte[] Page(ushort version)
    {
        int width = version == 2 ? 8 : 16, n = 8 + width * 2;
        byte[] name = Encoding.Unicode.GetBytes("影.bin");
        var row = new byte[(n + 36 + name.Length + 7) & ~7];
        BitConverter.TryWriteBytes(row, row.Length);
        BitConverter.TryWriteBytes(row.AsSpan(4), version);
        row[8 + width - 1] = 0xA1;
        row[8 + width * 2 - 1] = 0xB2;
        BitConverter.TryWriteBytes(row.AsSpan(n), 10L);
        BitConverter.TryWriteBytes(row.AsSpan(n + 8), DateTimeOffset.FromUnixTimeSeconds(1700000000).ToFileTime());
        BitConverter.TryWriteBytes(row.AsSpan(n + 16), 1u);
        BitConverter.TryWriteBytes(row.AsSpan(n + 32), (ushort)name.Length);
        BitConverter.TryWriteBytes(row.AsSpan(n + 34), (ushort)(n + 36));
        name.CopyTo(row, n + 36);
        return [.. BitConverter.GetBytes(20L), .. row];
    }

    public static void Synthetic(string workspace, Action<bool, string> check)
    {
        foreach (ushort v in new ushort[] { 2, 3 })
        {
            var (next, entries) = UsnFeed.Parse(Page(v), 10, 18);
            var e = entries.Single();
            check(next == 18 && e.Time == 1700000000 && e.Name == "影.bin" && e.Parent.Length == 32 &&
                e.Id[(v == 2 ? 14 : 30)..].StartsWith("A1") && e.Parent[(v == 2 ? 14 : 30)..].StartsWith("B2"),
                $"USN V{v} retains all file and parent ID bytes and respects replay boundary");
        }
        var bad = Page(3);
        bad[8 + 4] = 4;
        bool rejected = false;
        try { UsnFeed.Parse(bad, 10, 20); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected && !Catalog.ResumePosition(Catalog.Position(2, 8), new(2, 10, 20), out _)
            && !Catalog.ResumePosition(Catalog.Position(1, 18), new(2, 10, 20), out _),
            "unsupported record, truncated history and changed journal ID cannot advance a checkpoint");

        string dbpath = Path.Combine(workspace, "journal-atomic.sqlite3");
        using var db = new Catalog(dbpath);
        db.AnchorJournal(new(1, 0, 10), false, "", "original");
        File.WriteAllText(Path.Combine(workspace, "影.bin"), "a");
        var record = UsnFeed.Parse(Page(3), 10, 20).Records.Single();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = dbpath, Pooling = false }.ToString());
        connection.Open();
        using var inject = connection.CreateCommand();
        inject.CommandText = """
            CREATE TRIGGER checkpoint_fault BEFORE INSERT ON meta WHEN NEW.k='usn.cursor'
            BEGIN SELECT RAISE(ABORT,'fixture'); END;
            """;
        inject.ExecuteNonQuery();
        bool failed = false;
        void Apply() => db.ApplyJournal(1, 10, 20, [record], "0000000000000000", _ => "", workspace, 0, default);
        try { Apply(); }
        catch (SqliteException) { failed = true; }
        check(failed && db.Next(false) == null && db.Meta(Catalog.JournalCursor) == Catalog.Position(1, 10),
            "crash boundary rolls back queued work and checkpoint together");
        inject.CommandText = "DROP TRIGGER checkpoint_fault";
        inject.ExecuteNonQuery();
        Apply();
        check(db.Next(false)?.Path == "影.bin" && db.Meta(Catalog.JournalCursor) == Catalog.Position(1, 20),
            "retry persists queued work and journal cursor together");
        var observed = db.Meta(Catalog.JournalScan)!;
        db.ApplyJournal(1, 20, 30, [record], "0000000000000000", _ => null, workspace, 0, default);
        db.JournalInventoryComplete(observed, Paths.Now);
        check(db.Meta(Catalog.JournalScan) == Catalog.Position(1, 30),
            "unresolved parent persists coverage request across an older inventory completion");
        File.WriteAllText(Path.Combine(workspace, "RESTORED"), "current");
        db.ApplyJournal(1, 30, 40, [record with { Name = "restored", Reason = 0x1000 },
            record with { Name = "RESTORED", Reason = 0x100 }], "0000000000000000", _ => "", workspace, 0, default);
        check(db.ReadFiles("restored", "").Select(f => f.RelativePath).SequenceEqual(["RESTORED"]),
            "historical rename spelling cannot replace a differently cased live entry");
        // Model a volume monitor with a source inside the fixture. Neither entry in
        // the synthetic Recycle Bin requires access to the system directory.
        string volume = Path.GetPathRoot(workspace)!;
        string folder = Path.GetRelativePath(volume, workspace);
        string leaf = Path.Combine(folder, "retired.txt");
        while (db.Next(false) is { Hash: null } job) db.DropUnregistered(job);
        db.Discover([leaf], 0);
        string identity = "0000000000000000" + record.Id;
        db.Record(db.Next(false)!, "ok", "", new string('a', 64), 1, (1, 1, identity), (1, 1));
        db.ApplyJournal(1, 40, 50,
            [record with { Name = "retired.txt", Reason = 0x1000, Usn = 40 },
             record with { Name = "$Rtest", Reason = 0x2000, Usn = 41, Parent = "bin" }],
            "0000000000000000", e => e.Parent == "bin" ? @"$RECYCLE.BIN\S-1-5-21" : folder, volume, 0, default);
        db.Record(db.Next(false)!, "missing", "", null, 0);
        check(db.ReviewItems("", "recycled", new Settings { Review = ReviewMode.Smart }).SingleOrDefault()
            is { ReviewRecycle: true, Observed: 1700000000 } && db.ReadSummary().Faults == 1,
            "a paired offline recycle rename is retained for review without suppressing the alert");
        db.AnchorJournal(new(2, 30, 40), true, "lost", "replacement");
        check(db.Meta("watchGap") == "1" && db.Meta(Catalog.JournalScope) == "replacement",
            "new epoch, watched root identity and recovery obligation commit together");
    }

    sealed class Gate : IReadGate
    {
        public int Load => 0;
        public ValueTask<bool> Ready(CancellationToken token) => ValueTask.FromResult(true);
        public void Dispose() { }
    }

    public static async Task Live(string parent, string home, Action<bool, string> check)
    {
        var baseDir = new DirectoryInfo(parent);
        string name = "DHW-journal-" + Guid.NewGuid().ToString("N");
        var fixture = baseDir.CreateSubdirectory(name);
        try { await CheckLive(fixture.FullName, home, check); }
        finally
        {
            if (fixture.Name == name && fixture.Parent?.FullName == baseDir.FullName)
                fixture.Delete(true);
        }
    }

    static async Task CheckLive(string fixture, string home, Action<bool, string> check)
    {
        string root = Directory.CreateDirectory(Path.Combine(fixture, "watched")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(root, "nested")).FullName;
        var settings = Settings.Bind(root, new() { Review = ReviewMode.Strict, QuietSeconds = 1, Weekly = false });
        string at(string name) => Path.Combine(nested, name);
        async Task Wait(MonitorEngine engine, Func<bool> condition)
        {
            var elapsed = Stopwatch.StartNew();
            while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(45)) await Task.Delay(100);
            if (!condition()) throw new Exception($"journal fixture timeout: {engine.Activity} {engine.Data.ReadSummary()}");
        }
        FileEntry? Row(MonitorEngine m, string name) => m.Data.ReadFiles(name, "")
            .FirstOrDefault(x => x.RelativePath == Path.Combine("nested", name));
        using (var feed = new UsnFeed(root, settings.Volume))
        {
            var before = feed.Query();
            File.WriteAllText(at("one"), "original");
            var after = feed.Query();
            long cursor = before.Next;
            bool resolved = false;
            while (cursor < after.Next)
            {
                var page = feed.Read(before.Id, cursor, after.Next);
                cursor = page.Next;
                resolved |= page.Records.Any(e => e.Name == "one" && feed.RelativeParent(e) == "nested");
            }
            check(resolved, "native journal resolves a nested parent by native ID on " + new DriveInfo(root).DriveFormat);
        }
        File.WriteAllText(at("gone"), "gone");
        File.WriteAllText(at("untouched"), "quiet");
        string? baseline;
        long last;
        await using (var m = new MonitorEngine(settings, home, () => new Gate()))
        {
            await Wait(m, () => m.JournalActive && Row(m, "one")?.State == "ok" && Row(m, "untouched")?.State == "ok"
                && Row(m, "gone")?.State == "ok" && m.Activity.Stage == "监听中");
            baseline = Row(m, "one")!.Expected;
            last = Row(m, "untouched")!.Seen;
        }
        await Task.Delay(1100);
        File.Move(at("one"), at("renamed"));
        File.AppendAllText(at("renamed"), "-modified");
        File.Delete(at("gone"));
        File.WriteAllText(at("fresh"), "new");
        await using (var m = new MonitorEngine(settings, home, () => new Gate()))
        {
            await Wait(m, () => m.JournalActive && Row(m, "renamed")?.State == "changed" && Row(m, "fresh")?.State == "ok"
                && Row(m, "gone")?.State == "missing");
            check(Row(m, "one") == null && Row(m, "renamed")?.Expected == baseline && Row(m, "untouched")?.Seen == last,
                "offline journal replay preserves moved baseline, finds writes/creates/deletes, skips unchanged content");
            check(m.Data.ReviewItems("", "activity", settings).Single() is { Evidence: "delete", Observed: > 0 },
                "offline deletion keeps its native journal reason and timestamp");
        }
        string replacement = Directory.CreateDirectory(Path.Combine(fixture, "other")).FullName;
        Directory.CreateDirectory(Path.Combine(replacement, "nested"));
        File.WriteAllText(Path.Combine(replacement, "nested", "from-other-root"), "other");
        Directory.Move(root, Path.Combine(fixture, "retired"));
        Directory.Move(replacement, root);
        await using (var m = new MonitorEngine(settings, home, () => new Gate()))
        {
            await Wait(m, () => Row(m, "untouched")?.State == "missing" && Row(m, "from-other-root")?.State == "ok");
            check(true, "offline replacement of the entire watched root forces reconciliation");
        }
    }
}

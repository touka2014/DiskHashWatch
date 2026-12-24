using System.IO;
using DiskHashWatch;

internal static partial class Program
{
    static bool Stale(Action operation)
    {
        try { operation(); return false; }
        catch (IOException) { return true; }
    }

    static async Task ReviewChecks()
    {
        await IntegrityPolicy();
        await ChangeReviewChecks();
        await QuietChangeChecks();
        PathChangeBoundaries();
        await ExistingPathChanges();
        var (s, home) = Sample("review");
        var copy = Path.Combine(home, "legacy");
        Directory.CreateDirectory(copy);
        File.WriteAllText(Path.Combine(copy, "settings.json"), "{}");
        Check(Settings.Load(copy).Review == ReviewMode.Strict && Settings.Load(Path.Combine(copy,"fresh")).Review == ReviewMode.Standard,
            "existing profiles retain strict handling and new profiles default to standard review");
        using (var db = new Catalog(s.Database(home), s.Root, 1, s.Volume))
        {
            var paths = Enumerable.Range(0, 525).Select(i => $@"group\part{i%3}\{i}").ToArray();
            db.Discover(paths, 0);
            while (db.Next(false) is { } w) db.Record(w, "ok", "", Sha(w.Path), 5);
            db.StartRound();
            while (db.Next(true) is { } w) db.Record(w, "missing", "上级目录已移动或删除", null, 0);
            db.StartRound();
            var group = db.ReviewItems("", "all", s with { Review = ReviewMode.Smart }).Single();
            var rows = group.Members!;
            Check(rows.Count == 525 && group.Path == "group" && db.ReviewItems("", "missing", s).Count == 525,
                "group review includes every matching path beyond the first 500, with strict detail available");
            var last = rows.Last();
            string file = Path.Combine(s.Root, last.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "returned");
            Check(Stale(() => db.ConfirmRemovals(rows, s.Volume)) && db.ReadSummary() is { Faults: 525, Latest.Deferred: 0 },
                "a returning member rolls back the entire removal and all job changes");
            File.Delete(file);
            Check(Stale(() => db.ConfirmRemovals(rows, "wrong")) && db.ReadSummary().Files == 525,
                "a different volume cannot confirm any removal");
            db.ConfirmRemovals(rows, s.Volume);
            var removed = db.ReviewItems("", "removed", s);
            Check(db.ReadSummary() is { Faults: 0, Files: 0, Latest: { Done: 0, Deferred: 525, Ended: > 0 } }
                && removed.Count == 525 && removed.All(x => x.Expected == Sha(x.Path)), "bulk confirmation preserves each digest and defers each outstanding job once");
            Check(Stale(() => db.ConfirmRemovals(rows, s.Volume)), "confirmation cannot be replayed from a stale preview");
            db.UndoRemovals([removed[0]]);
            var retry = db.Next(false)!;
            Check(retry.Hash == Sha(retry.Path) && retry.Path == removed[0].Path, "undo restores a check with the original baseline");
            db.Record(retry, "ok", "", retry.Hash, 5);
            var entry = db.ReadFiles(retry.Path, "").Single(x => x.State == "ok");
            db.SetExcluded(entry, true);
            db.Touch(entry.RelativePath, 0, false);
            db.StartRound();
            Check(db.Next(true) == null && db.ReadSummary().Latest?.Total == 0, "explicit exclusions skip notifications and scheduled verification");
            var paused = db.ReadFiles(retry.Path, "").Single(x => x.State == "excluded");
            db.SetExcluded(paused, false);
            Check(db.Next(false)?.Hash == entry.Expected, "resuming a file requeues its original digest");
        }
        const string sample = """
            <Event xmlns="urn:fixture"><EventData>
            <Data Name="ObjectName">sample.txt</Data><Data Name="ObjectType">File</Data>
            <Data Name="AccessMask">0x10001</Data><Data Name="ProcessName">sample.exe</Data>
            </EventData></Event>
            """;
        Check(DiskHashWatch.RemovalAudit.Match(sample, "sample.txt") == "sample.exe"
            && DiskHashWatch.RemovalAudit.Match(sample, "other.txt") == null
            && DiskHashWatch.RemovalAudit.Match(sample.Replace("0x10001", "0x1"), "sample.txt") == null,
            "existing log lookup requires the exact path and DELETE access");
        var (fresh, isolated) = Sample("late-result");
        using (var db = new Catalog(fresh.Database(isolated), fresh.Root))
        {
            db.Discover(["late"], 0);
            var delayed = db.Next(false)!;
            db.Record(delayed, "ok", "", Sha("trusted"), 7);
            db.Record(delayed, "ok", "", Sha("replacement"), 11);
            Check(db.ReadFiles("late", "").Single().Expected == Sha("trusted"),
                "a delayed first read cannot replace a baseline with the same generation");
            db.Touch("late", 0, true);
            db.Record(db.Next(false)!, "changed", "", Sha("replacement"), 11);
            var stale = db.Findings().Single();
            db.Touch("late", 0, true);
            db.Record(db.Next(false)!, "changed", "", Sha("replacement"), 11);
            db.Approve(stale);
            Check(db.Next(false) == null && db.Findings().Single().Expected == Sha("trusted"),
                "a superseded mismatch preview cannot approve a newer generation even with the same bytes");
        }
        RestartReview();
        GroupReview();
        await RuleChecks();
        await EvidenceChecks();
    }

    static async Task QuietChangeChecks()
    {
        var (options, home) = Sample("quiet-deletes");
        options = options with { Review = ReviewMode.Strict };
        var smart = options with { Review = ReviewMode.Smart };
        string path = Path.Combine(smart.Root, "intentional.txt");
        File.WriteAllText(path, "original");
        var gate = new SwitchGate { Allow = true };
        await using (var engine = new MonitorEngine(smart, home, () => gate))
        {
            var catalog = engine.Data;
            await Wait(() => catalog.ReadSummary().Files == 1 && engine.Activity.Stage == "监听中", engine);
            File.Delete(path);
            await Wait(() => catalog.ReadFiles("", "").SingleOrDefault()?.State == "missing", engine);
            Check(catalog.ReadSummary().Faults == 0 && catalog.ReadAlerts().Faults == 0
                && catalog.ReviewItems("", "all", smart).Count == 0,
                "a recorded removal leaves no smart-mode alert, badge or manual confirmation task");
            Check(catalog.ReviewItems("", "activity", smart).Single().Expected == Sha("original"),
                "recorded changes retain the original digest in a separate view");
            using var view = new Catalog(smart.Database(home), separateChanges: true);
            view.StartRound();
            Check(view.ReadSummary().Latest is { Total: 0, Faults: 0, Ended: > 0 },
                "weekly checks do not repeatedly report an observed absence");
        }
        await using (var strict = new MonitorEngine(options, home, () => gate))
        {
            Check(strict.Data.ReadAlerts().Faults == 0 && strict.Data.ReviewItems("", "all", options).Count == 0
                && strict.Data.ReviewItems("", "activity", options).Single().Expected == Sha("original"),
                "strict mode brings the same missing path back without changing a baseline");
        }
        await using (var restarted = new MonitorEngine(smart, home, () => gate))
        {
            Check(restarted.Data.ReadAlerts().Faults == 0, "a restart does not reannounce a recorded removal");
            File.WriteAllText(path, "unexpected");
            await Wait(() => restarted.Data.ReadSummary().Faults == 1, restarted);
            Check(restarted.Data.ReviewItems("", "activity", smart).Count == 0 &&
                restarted.Data.Findings().Single() is { State: "changed" } returned &&
                returned.Expected == Sha("original") && returned.Actual == Sha("unexpected"),
                "different bytes at a returning path raise an integrity alert against its saved digest");
        }
    }

    static void RestartReview()
    {
        var (s, home) = Sample("review-restarts");
        string path = s.Database(home);
        using (var db = new Catalog(path, s.Root, 1, s.Volume))
        {
            db.Discover(["archive", "paused", "active", "edit"], 0);
            while (db.Next(false) is { } w) db.Record(w, "ok", "", Sha(w.Path), 1);
            db.SetExcluded(db.ReadFiles("paused", "").Single(), true);
            db.Touch("archive", 0, true);
            db.Record(db.Next(false)!, "missing", "", null, 0);
            db.ConfirmRemoval(db.Findings().Single(), s.Volume);
            db.Touch("edit", 0, true);
            db.Record(db.Next(false)!, "changed", "", Sha("approved"), 1);
            db.Approve(db.Findings().Single());
            db.SetMeta("paused", "1");
        }
        for (int cycle = 0; cycle < 12; cycle++)
        {
            using (var db = new Catalog(path, s.Root, 1, s.Volume))
            {
                db.StartRound();
                var first = db.Next(true)!;
                db.Record(first, "ok", "", first.Hash, 1);
            }
            using var resumed = new Catalog(path, s.Root, 1, s.Volume);
            var next = resumed.Next(true)!;
            if (cycle == 0 && next.Approved != Sha("approved")) throw new Exception("Lost pending approval");
            resumed.Record(next, cycle == 0 ? "changed" : "ok", "", Sha("approved"), 1);
            if (resumed.ReadSummary() is not { Files: 3, Faults: 0, Latest: { Done: 2, Total: 2, Ended: > 0 } }
                || resumed.Meta("paused") != "1" || resumed.ReadFiles("edit", "").Single().Expected != Sha("approved")
                || resumed.ReviewItems("", "removed", s).Single().Expected != Sha("archive")
                || resumed.ReviewItems("", "excluded", s).Single().Expected != Sha("paused"))
                throw new Exception("Review state changed after restart");
        }
        Check(true, "twelve interrupted rounds preserve approvals, paused checks, removals and outstanding work");
    }

    static void GroupReview()
    {
        var (s, home) = Sample("group-scope");
        using var db = new Catalog(s.Database(home), s.Root, 1, s.Volume);
        string[] entries = [@"parent\folder\one", @"parent\folder\two", @"parent\older\prior"];
        db.Discover(entries, 0);
        while (db.Next(false) is { } file) db.Record(file, "ok", "", Sha(file.Path), 1);
        foreach (var entry in entries)
            db.ObserveRemoval(entry, "watch", entry == entries[2] ? Paths.Now - 86400 : Paths.Now);
        db.StartRound();
        while (db.Next(true) is { } file) db.Record(file, "missing", "", null, 0);
        var rows = db.ReviewItems("", "missing", s with { Review = ReviewMode.Custom, GroupMissing = true });
        Check(rows.Count == 2 && rows.Any(x => x.Path == @"parent\folder" && x.Members?.Count == 2),
            "distinct deletion times stay separate under the closest common folder");
    }

    static async Task EvidenceChecks()
    {
        var (s, home) = Sample("evidence");
        s = s with { Review = ReviewMode.Custom, QuietPathChanges = false, ReviewRecycleBin = false };
        var mode = s with { Review = ReviewMode.Smart };
        string file = Path.Combine(s.Root, "deleted");
        File.WriteAllText(file, "before");
        await using (var engine = new MonitorEngine(s, home, () => new SwitchGate { Allow = true }))
        {
            await Wait(() => engine.Data.ReadSummary().Files == 1, engine);
            File.Delete(file);
            await Wait(() => engine.Data.ReadSummary().Faults == 1, engine);
        }
        using var db = new Catalog(s.Database(home), s.Root, 1, s.Volume);
        var missing = db.ReviewItems("", "activity", mode).Single();
        Check(missing.Evidence is "watch" or "delete" && missing.Observed > 0 && !missing.ReviewRecycle,
            "ordinary deletion evidence survives restart without inferring who deleted it");
        db.RememberRecycled("deleted");
        Check(db.ReviewItems("", "activity-recycled", mode).Single().ReviewRecycle &&
            !db.ReviewItems("", "missing", s).Single().ReviewRecycle && db.ReadSummary().Faults == 1,
            "legacy custom mode can preserve explicit recycle alerts");
        db.Touch("deleted", 0, false);
        db.Record(db.Next(false)!, "changed", "", Sha("new"), 3, (1, 3, "weak:deleted"));
        Check(db.ReviewItems("", "changed", mode).Single() is { Evidence: null, Expected: not null }
            && db.ReviewItems("", "activity-recycled", mode).Count == 0, "return retires old deletion evidence and preserves the mismatch");
    }

    static async Task RuleChecks()
    {
        var (s, home) = Sample("exclusions");
        var rules = ExclusionRules.Validate(["*.tmp", "cache/", "one.txt"]);
        Check(!ExclusionRules.Matches(@"cache-old\file", rules) && !ExclusionRules.Matches(@"other\one.txt", rules)
            && ExclusionRules.Matches(@"cache\file", rules) && ExclusionRules.Matches(@"other\test.TMP", rules),
            "extension, subtree and exact exclusions have bounded matching");
        foreach (string invalid in new[] { @"..\escape", @"\\host\share", "*", "a:b" })
        {
            bool refused = false;
            try { ExclusionRules.Validate([invalid]); } catch (InvalidDataException) { refused = true; }
            Check(refused, "unsafe or ambiguous exclusion rule refused");
        }
        var options = s with { NewFileExclusions = rules, Review = ReviewMode.Smart };
        options.Save(home);
        using (var db = new Catalog(s.Database(home), s.Root))
        {
            db.Discover(["prior.tmp"], 0);
            db.Record(db.Next(false)!, "ok", "", Sha("trusted"), 7);
        }
        Directory.CreateDirectory(Path.Combine(s.Root, "cache"));
        foreach (string name in new[] { "prior.tmp", "keep.txt", "new.tmp", @"cache\new", "one.txt" })
            File.WriteAllText(Path.Combine(s.Root, name), "test");
        var gate = new SwitchGate { Allow = true };
        await using (var m = new MonitorEngine(Settings.Load(home), home, () => gate))
        {
            await Wait(() => m.Activity.Stage == "监听中" && m.Data.ReadSummary() is { Pending: 0, Faults: 1 }, m);
            Check(m.Data.ReadSummary().Files == 2 && m.Data.Findings().Single().Expected == Sha("trusted"),
                "exclusions never silence an existing mismatched baseline");
            File.Move(Path.Combine(s.Root, "keep.txt"), Path.Combine(s.Root, "moved.tmp"));
            await Wait(() => m.Data.ReadFiles("moved.tmp","").SingleOrDefault() is { Pending: false, State: "ok" }, m);
            Check(m.Data.ReadFiles("moved.tmp","").Single().Expected == Sha("test"), "a renamed baseline survives a matching exclusion");
        }
        await using var resumed = new MonitorEngine(s, home, () => gate);
        await Wait(() => resumed.Data.ReadSummary().Files == 5, resumed);
        Check(true, "removing the rule discovers previously skipped files even with a continuous journal");
    }
}

using System.IO;
using DiskHashWatch;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    static void PathChangeBoundaries()
    {
        var (s, home) = Sample("issue-isolation");
        var smart = s with { Review = ReviewMode.Smart };
        using var db = new Catalog(s.Database(home), s.Root, 1, s.Volume, separateChanges: true);
        string[] names = ["content", "deleted", "no-event", "read-failure", "gap", "recycled", "changed-first"];
        db.Discover(names, 0);
        while (db.Next(false) is { } job) db.Record(job, "ok", "", Sha(job.Path), 1);
        void Result(string name, string state, string? digest = null)
        {
            db.Touch(name, 0, true);
            Work file = db.Next(false)!;
            if (file.Path != name) throw new Exception("Unexpected job");
            db.Record(file, state, "", digest, 1);
        }

        Result("content", "changed", Sha("other"));
        var alert = db.ReadAlerts();
        db.StartRound();
        db.ObserveRemoval("deleted", "delete", Paths.Now);
        Result("deleted", "missing");
        Check(db.ReadAlerts() == alert && db.ReadSummary() is { Faults: 1, PathChanges: 1, Latest.Deferred: 1 },
            "a deletion mid-round is deferred and cannot reannounce an unrelated mismatch");
        db.ObserveRemoval("recycled", "recycled", Paths.Now);
        db.RememberRecycled("recycled");
        Result("recycled", "missing");
        Check(db.ReadAlerts() == alert && db.ReviewItems("", "activity", smart).Count == 2
            && db.ReadFiles("deleted", "").Single().IsPathChange,
            "ordinary deletes and recycle moves stay available without notifications");
        Check(db.ReviewItems("", "recycled", smart).Count == 0 &&
            db.ReviewItems("", "activity-recycled", smart).SingleOrDefault()?.Path == "recycled",
            "activity filters do not leak routine removals into the issue view");
        Result("no-event", "missing");
        db.ObserveRemoval("read-failure", "watch", Paths.Now);
        Result("read-failure", "error");
        db.SetMeta("watchGap", "1");
        db.ObserveRemoval("gap", "watch", Paths.Now);
        Result("gap", "missing");
        db.SetMeta("watchGap", "0");
        Result("changed-first", "changed", Sha("unexpected"));
        db.ObserveRemoval("changed-first", "watch", Paths.Now);
        Result("changed-first", "missing");
        Result("content", "changed", Sha("other"));
        Check(db.ReadSummary() is { Faults: 5, PathChanges: 2, Latest: { Total: 7, Done: 5, Deferred: 2, Faults: 5, Ended: > 0 } }
            && db.ReadAlerts().Faults == 5 && db.ReviewItems("", "all", smart).Count == 5
            && db.ReviewItems("", "missing", smart).Count == 3 && db.Findings().Count == 5,
            "read errors, gaps, missing evidence and pre-existing mismatches keep actionable alerts");
        string report = Path.Combine(home, "issues.jsonl");
        string manifest = Path.Combine(home, "all.sha256");
        db.Export(report, issues: true);
        db.Export(manifest);
        Check(File.ReadLines(report).Count() == 5 && !File.ReadAllText(report).Contains("\"deleted\"")
            && File.ReadLines(manifest).ToHashSet().SetEquals(names.Select(x => Sha(x) + "  " + x)),
            "the issue report omits routine changes and the manifest retains every digest");
        Result("deleted", "ok", Sha("deleted"));
        Result("deleted", "missing");
        Check(db.ReadAlerts().Faults == 6 && db.ReadSummary().PathChanges == 1,
            "a later unexplained absence cannot reuse expired deletion evidence");
        var custom = smart with { Review = ReviewMode.Custom, QuietPathChanges = true };
        custom.Save(home);
        Check(Settings.Load(home).SeparateFileChanges() && db.ReviewItems("", "all", custom).Count == 6
            && db.ReviewItems("", "all", custom with { QuietPathChanges = false }).Count == 7,
            "custom alert policy survives settings reload and can restore every alert");
    }

    static async Task ExistingPathChanges()
    {
        var (s, home) = Sample("path-upgrade");
        var smart = s with { Review = ReviewMode.Smart };
        smart.Save(home);
        string path = s.Database(home);
        using (var db = new Catalog(path, s.Root, 1, s.Volume))
        {
            db.Discover(["recent", "weak", "offline"], 0);
            while (db.Next(false) is { } file)
            {
                string id = Sha(file.Path)[..48];
                db.Record(file, "ok", "", Sha(file.Path), 1, (1, 1, id), (42, 1u));
            }
            foreach (var file in new[] { "recent", "weak", "offline" })
            {
                if (file != "offline") db.ObserveRemoval(file, "watch", Paths.Now);
                if (file == "recent") db.ObserveRemoval(file, "rename", Paths.Now, false, Sha(file)[..48]);
                db.Touch(file, 0, true);
                db.Record(db.Next(false)!, "missing", "", null, 0);
            }
        }
        // Simulate the state before path-change classification existed.
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var reset = connection.CreateCommand();
            reset.CommandText = "DELETE FROM pathChanges; DELETE FROM meta WHERE k='pathChanges.initialized'";
            reset.ExecuteNonQuery();
        }
        var before = await Inspect(home);
        for (int i = 0; i < 2; i++)
        {
            using var db = new Catalog(path, s.Root, 1, s.Volume, separateChanges: true);
            Check(db.ReadSummary() is { Files: 3, Faults: 2, PathChanges: 1 } &&
                db.ReviewItems("", "activity", smart).Single() is { Path: "recent", IsPathChange: true }
                && db.ReadAlerts().Faults == 2, "upgrade separates only corroborated historical changes and is repeatable");
        }
        var after = await Inspect(home);
        Check(before.GetRawText() == after.GetRawText(),
            "the entire existing updater audit remains identical after historical reclassification");
    }
}

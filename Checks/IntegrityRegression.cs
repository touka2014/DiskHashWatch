using System.IO;
using DiskHashWatch;

internal static partial class Program
{
    static async Task LiveIntegrity()
    {
        var (options, home) = Sample("live-integrity");
        var path = Path.Combine(options.Root, "book.txt");
        File.WriteAllText(path, "data");
        await using var engine = new MonitorEngine(options, home, () => new SwitchGate { Allow = true });
        var db = engine.Data;
        await Wait(() => db.ReadSummary().Files == 1 && engine.Activity.Stage == "监听中", engine);
        File.Delete(path);
        await Wait(() => db.ReadFiles("", "").Count == 0, engine);
        Check(db.ReadAlerts().Faults == 0 && db.ReadSummary() is { PathChanges: 0, Files: 1 },
            "a live deletion stays silent without retiring the baseline");
        File.WriteAllText(path, "edit");
        await Wait(() => db.ReadSummary().Faults == 1, engine);
        var f = db.Findings().Single();
        Check(f.Expected == Sha("data") && f.Actual == Sha("edit") && f.Detail.Contains("两次"),
            "a new unexplained mismatch is confirmed by a second stable read and keeps both hashes");
    }

    static async Task IntegrityPolicy()
    {
        await LiveIntegrity();
        var (s, home) = Sample("integrity-policy");
        Check(Settings.Load(Path.Combine(home, "fresh")).Review == ReviewMode.Standard, "new installations open in standard mode");
        (s with { Review = ReviewMode.Smart }).Save(home);
        var standard = Settings.Load(home);
        Check(standard.Review == ReviewMode.Standard, "legacy smart settings migrate without enabling path notifications");
        var strict = s with { Review = ReviewMode.Strict };
        var report = Path.Combine(home, "report.jsonl");
        var manifest = Path.Combine(home, "trusted.sha256");
        long round;
        await using (var engine = new MonitorEngine(standard, home, startImmediately: false))
        {
            var db = engine.Data;
            db.Discover(["gone", "renamed", "changed", "locked", "audit.jsonl", "app.exe"], 0);
            while (db.Next(false) is { } w) db.Record(w, "ok", "", Sha("old"), 3);
            db.Export(manifest);
            round = db.StartRound();
            db.ObserveRemoval("renamed", "rename", Paths.Now);
            while (db.Next(true) is { } job)
            {
                if (job.Path is "audit.jsonl" or "app.exe")
                {
                    var file = Path.Combine(s.Root, job.Path);
                    File.WriteAllText(file, "old+");
                    var sample = new ContentSample(job);
                    var (digest, bytes) = await ContentReader.Hash(file, s.Volume, _ => ValueTask.CompletedTask,
                        (_, _) => { }, default, sample: sample);
                    db.Record(job, "changed", "", digest, bytes, sample: sample);
                }
                else if (job.Path == "changed") db.Record(job, "changed", "", Sha("bad"), 3);
                else db.Record(job, job.Path == "locked" ? "error" : "missing", "", null, 0);
            }
            Check(db.ReadSummary() is { PathChanges: 0, Faults: 2, Latest: { Deferred: 3, Done: 3, Total: 6 } }
                && db.ReadAlerts().Faults == 2, "no path alerts, unreadable files are unverified and only a known log append is quiet");
            Check(db.ReviewItems("", "activity", standard).Count == 0
                && db.ReviewItems("", "all", standard).Count == 4 && db.ReadFiles("", "").Count == 4,
                "report retains content evidence and retry errors without exposing missing paths");
            Check(db.ReadFiles("audit.jsonl", "").Single().Kind == CoreText.Display("内容追加")
                && db.ReadFiles("app.exe", "").Single().Kind == Catalog.Label("changed"),
                "file records and reports agree on log appends and other changes");
            db.Export(report, issues: true);
            Check(File.ReadLines(report).Count() == 4 && db.RoundFindings(round).Count == 4,
                "ordinary issue export and history suppress routine paths");
            db.Export(report, round);
            Check(File.ReadLines(report).Count() == 5 && !File.ReadAllText(report).Contains("renamed"),
                "round export retains coverage without leaking hidden path events");
            var before = db.ReadAlerts();
            db.Touch("changed", 0, true);
            db.Record(db.Next(false)!, "missing", "", null, 0);
            Check(db.ReadAlerts() == before && db.ReviewItems("", "all", standard)
                .Any(x => x.Path == "changed" && x.Actual == Sha("bad") && !x.CanApprove),
                "a path disappearance cannot clear or approve an unresolved mismatch");
        }
        await using (var engine = new MonitorEngine(strict, home, startImmediately: false))
        {
            var db = engine.Data;
            Check(db.ReadAlerts().Faults == 2 && db.ReadSummary().PathChanges == 3 &&
                db.ReviewItems("", "activity", strict).Count == 3 && db.RoundFindings(round).Count == 6,
                "strict mode exposes both unexplained and observed path changes independently of content risk");
            db.StartRound();
            Check(db.ReadSummary().Latest?.Total == 3, "strict mode does not repeat absent jobs");
            db.Export(report);
            Check(File.ReadAllText(report) == File.ReadAllText(manifest), "every original digest survives mode switching");
            db.Touch("gone", 0, true);
            var w = db.Next(false)!;
            Check(w.Path == "gone" && w.Hash == Sha("old"), "a returning file still uses its original baseline");
            db.Record(w, "changed", "", Sha("new"), 3);
            var alert = db.ReadAlerts();
            db.Touch("gone", 0, true);
            db.Record(db.Next(false)!, "changed", "", Sha("new"), 3);
            Check(alert.Faults == 3 && db.ReadAlerts() == alert, "same mismatch remains visible without repeated notification");
        }
    }
}

using System.IO;
using DiskHashWatch;

internal static partial class Program
{
    static async Task ChangeReviewChecks()
    {
        await UpgradeWithoutEvidence();
        var (s, home) = Sample("changes");
        using var db = new Catalog(s.Database(home), s.Root, 1, s.Volume);
        var original = new Dictionary<string, string>
        {
            ["audit.jsonl"] = new string('a', 1048577),
            ["items.json"] = """{"a":1,"b":2}""",
            ["list.json"] = """["a","b","c"]""",
            ["script.ps1"] = "before",
            ["ambiguous.json"] = """{"a":1,"a":2}"""
        };
        var revised = new Dictionary<string, string>
        {
            ["audit.jsonl"] = original["audit.jsonl"] + "\nnext",
            ["items.json"] = """{"b":3,"c":4,"d":5}""",
            ["list.json"] = """["b","a"]""",
            ["script.ps1"] = "after and larger",
            ["ambiguous.json"] = """{"a":1}"""
        };
        async Task Read(Work work, string text)
        {
            var file = Path.Combine(s.Root, work.Path);
            File.WriteAllText(file, text);
            var sample = new ContentSample(work);
            var (hash, bytes) = await ContentReader.Hash(file, s.Volume, _ => ValueTask.CompletedTask,
                (_, _) => { }, default, sample: sample);
            if (hash != Sha(text)) throw new Exception("Evidence affected the file digest.");
            db.Record(work, work.Hash == null || work.Hash == hash ? "ok" : "changed", "", hash, bytes, sample: sample);
        }
        db.Discover(original.Keys.ToArray(), 0);
        while (db.Next(false) is { } w) await Read(w, original[w.Path]);
        db.AnchorJournal(new(1, 0, 10), false, "", "original");
        db.ApplyJournal(1, 10, 20, [new("id", "parent", "script.ps1", 5, 0, 2, 10, Paths.Now)],
            "serial", _ => "", s.Root, 0, default);
        async Task Round(Dictionary<string, string> values)
        {
            db.StartRound();
            while (db.Next(true) is { } w) await Read(w, values[w.Path]);
        }
        await Round(revised);
        await Round(revised);
        Finding[] Rows() => db.ReviewItems("", "changed", s).ToArray();
        var rows = Rows();
        var facts = db.Analyze(rows);
        Check(facts.Count == 5 && facts.Values.All(x => x.SameRounds == 2)
            && facts["audit.jsonl"] is { Appended: 5 }
            && facts["script.ps1"] is { Appended: 0, WriteReason: 5, WriteTime: > 0 },
            "only a matching full prefix proves an append and USN records distinguish rewrites from growth");
        Check(facts["items.json"] is { Added: 2, Removed: 1 } && facts["list.json"] is { Added: 0, Removed: 1 }
            && facts["ambiguous.json"].Added == null, "compare JSON keys and list entries without guessing on duplicate keys");
        await Round(original);
        await Round(revised);
        rows = Rows();
        Check(db.Analyze(rows).Values.All(x => x.SameRounds == 1 && x.WriteReason == 0),
            "successful rounds break streaks and clear earlier write evidence");
        Check(!db.ApproveBatch([]) && !db.ApproveBatch([rows[0], rows[0]])
            && !db.ApproveBatch([rows[0], rows[1] with { State = "missing" }]),
            "empty, duplicate and mixed selections cannot approve anything");
        db.Touch(rows[^1].Path, 0, false);
        Check(!db.ApproveBatch(rows) && Rows().Count(x => x.CanApprove) == 4,
            "one stale row rolls back all earlier approvals and pending items cannot be selected");
        var retry = db.Next(false)!;
        await Read(retry, revised[retry.Path]);
        rows = Rows();
        Check(db.ApproveBatch(rows[..4]) && !db.ApproveBatch(rows[..4])
            && Rows().Count(x => x.ApprovalPending) == 4 && Rows().All(x => x.Expected == Sha(original[x.Path])),
            "approval queues precisely the checked versions once and writes no baseline");
        while (db.Next(false) is { } work)
            await Read(work, work.Path == rows[0].Path ? "changed again" : revised[work.Path]);
        Check(Rows().Length == 2 && Rows().All(x => x.CanApprove && x.Expected == Sha(original[x.Path]))
            && Rows().Any(x => x.Actual == Sha("changed again")) && Rows().Any(x => x.Path == rows[^1].Path),
            "only matching rereads update the baseline, skipped and changed-again files remain issues");
        Check(JsonProfile.Read("[\"x\",\"x\"]"u8.ToArray()) == null && JsonProfile.Read("[{\"k\":1}]"u8.ToArray()) == null,
            "ambiguous arrays cannot claim structural additions or removals");
        db.Discover(["invalid.json"], 0);
        await Read(db.Next(false)!, "not JSON");
        db.Touch("invalid.json", 0, true);
        await Read(db.Next(false)!, "not JSON either");
        Check(db.Analyze(Rows())["invalid.json"] is { Added: null, Appended: 7 },
            "unparseable JSON cannot break verification or discard independently proven appends");
    }

    static async Task UpgradeWithoutEvidence()
    {
        var (s, home) = Sample("before-analysis");
        string path = s.Database(home);
        using (var old = new Catalog(path, s.Root, 1, s.Volume))
        {
            old.Discover(["previous.json", "pending.txt"], 0);
            while (old.Next(false) is { } w) old.Record(w, "ok", "", Sha(w.Path), w.Path.Length);
            old.StartRound();
            while (old.Next(true) is { } w) old.Record(w, "changed", "", Sha("replacement"), 11);
            old.Approve(old.Findings("pending").Single());
            old.SetMeta("paused", "1");
        }
        // Simulate the pre-analysis schema in the isolated check database only.
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + path + ";Pooling=false"))
        {
            c.Open();
            using var q = c.CreateCommand();
            q.CommandText = """
                DROP TRIGGER discard_analysis; DROP TRIGGER reset_analysis;
                DROP TABLE jsonProfiles; DROP TABLE contentChanges; DROP TABLE writeSignals;
                """;
            q.ExecuteNonQuery();
        }
        var before = await Inspect(home);
        using var upgraded = new Catalog(path, s.Root, 1, s.Volume);
        var rows = upgraded.ReviewItems("", "changed", s);
        var facts = upgraded.Analyze(rows);
        Check(facts.Count == 1 && facts["previous.json"] is { Added: null, Appended: 0, SameRounds: 1 }
            && rows.Single(x => x.ApprovalPending).Path == "pending.txt",
            "legacy catalogs keep pending approvals and do not infer evidence from unavailable history");
        Check(before.GetRawText() == (await Inspect(home)).GetRawText(),
            "adding analysis tables and opening a preview preserves the complete updater audit snapshot");
    }
}

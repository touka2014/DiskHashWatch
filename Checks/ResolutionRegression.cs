using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using DiskHashWatch;
using Microsoft.Data.Sqlite;

internal static class ResolutionRegression
{
    sealed class OpenGate : IReadGate
    {
        public int Load => 0;
        public ValueTask<bool> Ready(CancellationToken token) => ValueTask.FromResult(true);
        public void Dispose() { }
    }

    static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    static async Task Until(Func<bool> test, string description)
    {
        var clock = Stopwatch.StartNew();
        while (!test())
        {
            if (clock.Elapsed.TotalSeconds > 18) throw new TimeoutException(description);
            await Task.Delay(80);
        }
    }

    static bool Fails(Action change)
    {
        try { change(); return false; }
        catch (IOException) { return true; }
    }

    public static async Task RunAsync(string workspace, Action<bool, string> check)
    {
        string area = Directory.CreateDirectory(Path.Combine(workspace, "removal-resolution")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(area, "files")).FullName;
        string home = Path.Combine(area, "state"), known = Hash("original");
        var settings = Settings.Bind(root, new Settings { Review = ReviewMode.Custom, Weekly = false, QuietSeconds = 1, IdleSeconds = 1 });
        string At(string name) => Path.Combine(root, name);
        using (var db = new Catalog(Path.Combine(area, "mid-round.sqlite"), root))
        {
            db.Discover(["stay", "absent"], 0);
            while (db.Next(false) is { } first) db.Record(first, "ok", "", known, 8);
            db.Touch("absent", 0, true);
            db.Record(db.Next(false)!, "missing", "", null, 0);
            db.StartRound();
            db.ConfirmRemoval(db.Findings().Single(), settings.Volume);
            db.Record(db.Next(true)!, "ok", "", known, 8);
            check(db.ReadSummary().Latest is { Total: 2, Done: 1, Deferred: 1, Faults: 0, Ended: > 0 },
                "a mid-round removal and a verified file close the mixed round immediately with accurate coverage");
            db.Touch("absent", 0, false);
            db.Record(db.Next(false)!, "missing", "", null, 0);
            check(db.ReadFiles("absent", "").Single().State == "removed" && db.Findings().Count == 0,
                "an acknowledged path that vanishes again before the deferred read stays acknowledged");
        }
        // These are independent copies, with no paired rename or USN evidence.
        foreach (var name in new[] { "retire", "old", "chosen", "other", "stale", "tampered", "source2", "journal-target" })
            File.WriteAllText(At(name), "original");
        File.WriteAllText(At("different"), "other");
        const string key = "retire";
        await using (var engine = new MonitorEngine(settings, home, () => new OpenGate()))
        {
            var catalog = engine.Data;
            await Until(() => catalog.ReadSummary() is { Files: 9, Pending: 0 }, "resolution fixture setup");
            foreach (var name in new[] { key, "old", "other", "stale", "source2" }) File.Delete(At(name));
            await Until(() => catalog.ReadSummary() is { Faults: 5, Pending: 0 }, "missing records");
            var missing = catalog.Findings().ToDictionary(f => f.Path);
            File.WriteAllText(At("stale"), "changed");
            check(Fails(() => catalog.ConfirmRemoval(missing["stale"], settings.Volume)), "confirmation rechecks a restored path before accepting stale UI data");
            check(Fails(() => catalog.ConfirmRemoval(missing[key], "another-volume")), "confirmation cannot archive an offline or different volume");
            catalog.ConfirmRemoval(missing[key], settings.Volume);
            check(!catalog.Findings().Any(f => f.Path == key) && catalog.ReadFiles(key, "").Single() is { State: "removed" } retired
                && retired.Expected == known, "acknowledged removal clears the active alert while retaining the trusted digest");
            string manifest = Path.Combine(area, "active.sha256");
            catalog.Export(manifest);
            check(!File.ReadAllLines(manifest).Any(p => p.EndsWith("  " + key, StringComparison.Ordinal))
                && catalog.ReadSummary().Files == 8, "removed records are excluded from active metrics and active manifest");
            engine.Verify();
            await Until(() => catalog.ReadSummary().Latest is { Ended: > 0 }, "post-removal weekly-style run");
            check(catalog.ReadSummary().Latest?.Total == 8 && !catalog.Findings().Any(f => f.Path == key),
                "absent confirmed removals stay excluded from later rounds");

            engine.Pause(true);
            await Until(() => engine.Activity.Stage == "已暂停", "pause before relink");
            missing = catalog.Findings().ToDictionary(f => f.Path);
            check(Fails(() => catalog.QueueRelink(missing["old"], "different", settings.Volume)),
                "manual relink rejects a conflicting independently trusted destination");
            check(Fails(() => catalog.QueueRelink(missing["old"], @"..\active.sha256", settings.Volume)),
                "manual relink rejects destinations outside the monitored folder");
            catalog.QueueRelink(missing["old"], "chosen", settings.Volume);
            catalog.QueueRelink(missing["other"], "tampered", settings.Volume);
            catalog.QueueRelink(missing["source2"], "journal-target", settings.Volume, true, "incorrect-file-id");
            File.WriteAllText(At("tampered"), "silently changed");
            check(catalog.Findings().Any(f => f.Path == "old") && catalog.ReadSummary().Pending >= 3,
                "same-digest suggestions never clear a missing record before an idle reread");
            File.WriteAllText(At(key), "damaged on return");
        }
        await using (var engine = new MonitorEngine(settings, home, () => new OpenGate()))
        {
            var catalog = engine.Data;
            engine.Pause(false);
            await Until(() => catalog.ReadSummary().Pending == 0 && !catalog.ReadFiles("old", "").Any()
                && catalog.ReadFiles(key, "").Single().State == "changed", "durable relink and returned file");
            check(catalog.ReadFiles("chosen", "").Single() is { State: "ok" } linked && linked.Expected == known
                && !catalog.Findings().Any(f => f.Path == "old"), "user-selected equal content relinks an already-registered copy atomically across restart");
            check(catalog.Findings().Any(f => f.Path == "other" && f.Expected == known)
                && catalog.Findings().Any(f => f.Path == "tampered" && f.State == "changed")
                && catalog.Findings().Any(f => f.Path == "source2" && f.Detail.Contains("未通过")),
                "a stale cached digest or changed journal identity cannot clear a missing baseline");
            check(catalog.Findings().Single(f => f.Path == key).Expected == known,
                "a returning acknowledged file is physically checked against its first hash");
            check(catalog.ReadFiles("chosen", "").Single().LastPathEvent is { Action: "relink", Path: "old", NewValue: "chosen" }
                && catalog.ReadFiles(key, "").Single().LastPathEvent is { Action: "returned" } returned
                && returned.OldValue == known && returned.NewValue == Hash("damaged on return"),
                "file details show the linked old and new paths and distinguish a mismatching return");
            using var read = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = catalog.Filename,
                Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            read.Open();
            using var query = read.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM history WHERE (path='retire' AND action IN ('confirm-removal','returned')) OR (path='old' AND action='relink' AND newhash='chosen')";
            check((long)query.ExecuteScalar()! == 3, "history preserves both sides of confirmed removal, return, and user relink");
        }
    }
}

using System.IO;
using System.Diagnostics;
using System.Text.Json;
using DiskHashWatch;
using Microsoft.Data.Sqlite;

internal static class CatalogRegression
{
    static readonly string First = new('a', 64);
    static readonly string Second = new('b', 64);
    static readonly string Different = new('c', 64);

    public static void Run(string workspace, Action<bool, string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(workspace, "names")).FullName;
        var state = Directory.CreateDirectory(Path.Combine(workspace, "catalog-regression")).FullName;
        var manifest = Path.Combine(state, "source.sha256");
        void Manifest(params string[] rows) => File.WriteAllLines(manifest, rows);

        using (var db = new Catalog(Path.Combine(state, "identity.db"), root))
        {
            File.WriteAllText(Path.Combine(root, "Årchive.TXT"), "sample");
            Manifest(First + "  Årchive.TXT", Second + "  årchive.txt");
            check(Rejected(() => db.ImportReference(manifest, root)) && db.ReadSummary().Files == 0,
                "conflicting Unicode case aliases in a trusted manifest roll back the entire import");
            Manifest(First + "  årchive.txt", First + "  ÅRCHIVE.TXT");
            check(db.ImportReference(manifest, root) == 1 && db.ReadFiles("", "").Single().Name == "Årchive.TXT",
                "equal manifest aliases create one baseline using the disk spelling");

            Manifest(Second + @"  Sub\Report.TXT");
            db.ImportReference(manifest, root);
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            File.WriteAllText(Path.Combine(root, "sub", "report.txt"), "wrong");
            db.Discover([@"sub\report.txt"], 0);
            db.Touch(@"sub\report.txt", 0, false);
            while (db.Next(false) is { } w)
                db.Record(w, w.Hash == Second ? "changed" : "ok", "", w.Hash == Second ? Different : w.Hash, 1);
            var issue = db.Findings().Single();
            check(db.ReadSummary().Files == 2 && issue.Expected == Second && issue.Actual == Different
                && db.ReadFiles("report", "").Count == 1,
                "a later arrival with different casing is checked against its sole pre-imported baseline");

            string sensitive = Directory.CreateDirectory(Path.Combine(root, "distinct")).FullName;
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "fsutil.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string arg in new[] { "file", "setCaseSensitiveInfo", sensitive, "enable" })
                start.ArgumentList.Add(arg);
            using var permission = Process.Start(start)!;
            permission.WaitForExit();
            if (permission.ExitCode == 0)
            {
                File.WriteAllText(Path.Combine(sensitive, "A.txt"), "first");
                File.WriteAllText(Path.Combine(sensitive, "a.txt"), "second");
                Manifest(First + @"  distinct\A.txt", Second + @"  distinct\a.txt");
                check(db.ImportReference(manifest, root) == 2 && db.ReadFiles("distinct", "").Count == 2,
                    "a case-sensitive NTFS subdirectory keeps genuinely distinct file baselines");
            }
            else Console.WriteLine("SKIP case-sensitive directory fixture requires NTFS case-sensitivity support");
        }

        using (var db = new Catalog(Path.Combine(state, "busy.db"), root, 1))
        {
            db.Discover(["archive", "log"], 0);
            while (db.Next(false) is { } w) db.Record(w, "ok", "", First, 1);
            var firstRound = db.StartRound("week-1");
            var deadline = Paths.Now + 120;
            db.Touch("log", deadline, false);
            var archive = db.Next(true)!;
            db.Record(archive, "ok", "", First, 1);
            check(db.Next(true) == null && db.Rounds().Single() is { Ended: > 0, Done: 1, Total: 2, Deferred: 1, Faults: 0 }
                && db.RoundFindings(firstRound).Single() is { Path: "log", State: "deferred", Actual: null }
                && db.ReadSummary().Pending == 1 && db.ReadFiles("log", "").Single().Pending,
                "an unsettled file is listed as unverified without blocking future rounds or clearing its queue");
            long next = db.StartRound("week-2");
            db.Touch("log", Paths.Now + 2, false);
            archive = db.Next(true)!;
            db.Record(archive, "ok", "", First, 1);
            check(next != firstRound && db.Next(true) == null && db.ReadSummary().Latest is { Ended: 0, Deferred: 0 },
                "a file due within the round's fixed grace period stays in this round");
            var until = DateTime.UtcNow.AddSeconds(6);
            Work? stable;
            while ((stable = db.Next(true)) == null && DateTime.UtcNow < until) Thread.Sleep(40);
            check(stable is { Path: "log" } && stable.Round == next, "recent changes get verified after settling");
            db.Record(stable!, "ok", "", First, 1);
            check(db.ReadSummary().Latest is { Ended: > 0, Done: 2, Total: 2, Deferred: 0 },
                "the next weekly run rechecks both the archive and the newly stable file");
        }

        string offline = Path.Combine(workspace, "unavailable-root");
        using (var db = new Catalog(Path.Combine(state, "offline-identity.db"), offline))
        {
            Manifest(First + "  Original.dat");
            db.ImportReference(manifest, offline);
            Manifest(First + "  Unrelated.dat", Second + "  original.DAT");
            bool rejected = false;
            try { db.ImportReference(manifest, offline); }
            catch (IOException) { rejected = true; }
            db.Discover(["original.DAT", "other-file.dat"], 0);
            check(rejected && db.ReadFiles("", "").Count == 2 && db.Known("other-file.dat")
                && !db.Known("Unrelated.dat") && db.ReadFiles("original", "").Single().Expected == First,
                "unavailable case rules roll back ambiguous imports while discovery preserves baselines and continues");
        }

        using (var db = new Catalog(Path.Combine(state, "history.db"), root))
        {
            db.Discover(["a.txt", "b.txt"], 0);
            while (db.Next(false) is { } w) db.Record(w, "ok", "", w.Path == "a.txt" ? First : Second, 1);
            long id = db.StartRound();
            db.Record(db.Next(true)!, "changed", "first", Different, 1);
            using (var tx = db.Batch())
            {
                db.Rename("a.txt", "z.txt", 0);
                db.Rename("b.txt", "a.txt", 0);
                tx.Commit();
            }
            db.Record(db.Next(true)!, "changed", "second", Different, 1);
            string report = Path.Combine(state, "reused-name.jsonl");
            db.Export(report, id);
            var lines = File.ReadAllLines(report);
            var history = db.RoundFindings(id);
            check(db.Rounds().Single().Faults == 2 && history.Select(i => i.Expected).SequenceEqual([First, Second])
                && history.All(i => i.Path == "a.txt") && lines.Length == 3
                && lines.Skip(1).Select(line => JsonSerializer.Deserialize<JsonElement>(line).GetProperty("expected").GetString())
                    .SequenceEqual([First, Second]), "both anomalies survive path reuse in the details and JSONL report");
        }

        string unrelated = Path.Combine(state, "unrelated.sqlite3");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = unrelated, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version=1; CREATE TABLE notes(message TEXT); INSERT INTO notes VALUES('keep')";
            command.ExecuteNonQuery();
        }
        var original = File.ReadAllBytes(unrelated);
        check(Rejected(() => { using var catalog = new Catalog(unrelated); })
            && original.SequenceEqual(File.ReadAllBytes(unrelated)),
            "an unrecognized SQLite file is rejected with its original contents intact");
    }

    static bool Rejected(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
    }
}

using System.Diagnostics;
using System.IO;
using System.Text.Json;
using DiskHashWatch;

internal static partial class Program
{
    static (Settings Options, string Home) Sample(string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(workspace, name)).FullName;
        string root = Directory.CreateDirectory(Path.Combine(folder, "watched")).FullName;
        string home = Path.Combine(folder, "state");
        var options = Settings.Bind(root, new Settings { Weekly = false, QuietSeconds = 1, IdleSeconds = 1 });
        options.Save(home);
        return (options, home);
    }

    static async Task<JsonElement> Inspect(string home, string? expectFailure = null)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "CatalogAudit.dll"));
        start.ArgumentList.Add("inspect");
        start.ArgumentList.Add(home);
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        if (expectFailure != null && p.ExitCode != 0 && (await error).Contains(expectFailure)) return default;
        if (expectFailure != null || p.ExitCode != 0) throw new Exception("CatalogAudit: " + await error);
        return JsonSerializer.Deserialize<JsonElement>(await output).GetProperty("State");
    }

    static void MovePriority()
    {
        var (s, home) = Sample("move-ranking");
        using var db = new Catalog(s.Database(home), s.Root, 1, s.Volume);
        const string original = "prior";
        const string target = "z-moved";
        string destination = Path.Combine(s.Root, target);
        File.WriteAllText(destination, "content");
        db.Discover([original, target, "a", "b", "c", "d", "e"], 0);
        while (db.Next(false) is { } w)
        {
            string file = w.Path == original ? destination : Path.Combine(s.Root, w.Path);
            if (!File.Exists(file)) File.WriteAllText(file, "content");
            using var handle = Native.OpenMetadata(file);
            db.Record(w, "ok", "", Sha("content"), 7, Native.Stamp(handle), Native.IdentityGuard(handle));
        }
        db.Touch(original, 0, true);
        db.Record(db.Next(false)!, "missing", "", null, 0);
        var finding = db.Findings().Single();
        Check(db.SuggestLocations(finding).First() == target,
            "a verified same-object candidate outranks more than four identical copies");
        var candidate = db.ReviewItems("", "moves", s with { Review = ReviewMode.Smart }).Single();
        Check(candidate.Candidate == target && db.ReviewItems("", "all", s).Single().Candidate == null,
            "only smart review or an explicit move search highlights a matching identity");
        db.QueueRelink(candidate, target, s.Volume);
        Check(Stale(() => db.ConfirmRemoval(candidate, s.Volume)), "a pending relink cannot be confirmed as a removal");
        db.Touch(target, 0, false);
        using var read = Native.OpenMetadata(destination);
        var work = db.Next(false);
        if (work == null) { Thread.Sleep(1100); work = db.Next(false); }
        db.Record(work!, "ok", "", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(destination))),
            7, Native.Stamp(read), Native.IdentityGuard(read));
        Check(db.ReadSummary() is { Faults: 0, Files: 6 } && db.ReadFiles(target, "").Single().LastPathEvent?.Action == "identity-relink",
            "an explicit move suggestion is resolved only after fresh digest and identity verification");
    }

    static async Task CatalogPaths()
    {
        var (settings, seedHome) = Sample("catalog-paths");
        string StateHome(string name, int minimum)
        {
            var directory = Path.Combine(seedHome, name);
            int remaining = minimum - settings.Database(directory).Length;
            while (remaining > 0)
            {
                var segment = new string('文', Math.Clamp(remaining - 1, 1, 44));
                directory = Path.Combine(directory, segment);
                remaining -= segment.Length + 1;
            }
            settings.Save(directory);
            return directory;
        }

        var home = StateHome("new", 252);
        string filename = settings.Database(home);
        using (var db = new Catalog(filename, settings.Root))
        {
            db.Discover(["kept.txt", "retired.txt"], 0);
            while (db.Next(false) is { } item) db.Record(item, "ok", "", Sha(item.Path), item.Path.Length);
            db.Touch("retired.txt", 0, true);
            db.Record(db.Next(false)!, "missing", "", null, 0);
            db.ConfirmRemoval(db.Findings().Single(), settings.Volume);
            Check(db.Filename == filename && File.Exists(filename + "-wal") && db.ReadSummary().Files == 1,
                "long catalog creation and WAL keep the configured file and one active baseline");
        }
        var expected = await Inspect(home);
        var deepHome = StateHome("existing", 512);
        var deepFile = settings.Database(deepHome);
        Directory.CreateDirectory(Path.GetDirectoryName(deepFile)!);
        File.Copy(filename, deepFile);
        using (var existing = new Catalog(deepFile, settings.Root))
        {
            existing.SetMeta("paused", "1");
            var active = await Inspect(deepHome);
            Check(active.GetProperty("Baselines").GetInt64() == 2 && active.GetProperty("Paused").GetString() == "1"
                && active.GetProperty("BaselineFingerprint").GetString() == expected.GetProperty("BaselineFingerprint").GetString(),
                "a read-only audit sees live WAL updates and both retained digests at a deep local path");
        }
        using var reopened = new Catalog(deepFile, settings.Root);
        string output = Path.Combine(seedHome, "check.sha256");
        reopened.Export(output);
        var rows = File.ReadAllLines(output);
        Check(rows.Length == 1 && rows[0].StartsWith(Sha("kept.txt"), StringComparison.OrdinalIgnoreCase)
            && rows[0].EndsWith("kept.txt", StringComparison.Ordinal),
            "a reopened deep catalog exports only the original active digest");
    }

    static async Task RemovalAudit()
    {
        var (s, home) = Sample("audit-removal");
        using var db = new Catalog(s.Database(home), s.Root);
        db.Discover(["active", "retired"], 0);
        while (db.Next(false) is { } w) db.Record(w, "ok", "", Sha(w.Path), w.Path.Length);
        db.Touch("retired", 0, true);
        db.Record(db.Next(false)!, "missing", "", null, 0);
        db.SetMeta("paused", "1");
        db.StartRound();
        var before = await Inspect(home);
        db.ConfirmRemoval(db.Findings().Single(), s.Volume);
        var after = await Inspect(home);
        Check(after.GetProperty("BaselineFingerprint").GetString() == before.GetProperty("BaselineFingerprint").GetString()
            && after.GetProperty("Baselines").GetInt64() == 2 && after.GetProperty("Paused").GetString() == "1"
            && after.GetProperty("RoundJobs").GetInt64() == 1 && db.ReadSummary() is { Files: 1, Bytes: 6 },
            "the real update audit validates active totals and fingerprints all retained digests including removals");
        using var writer = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + db.Filename + ";Pooling=false");
        writer.Open();
        using var sql = writer.CreateCommand();
        using (var tx = writer.BeginTransaction())
        {
            sql.Transaction = tx;
            sql.CommandText = "UPDATE files SET hash='" + Sha("unexpected") + "' WHERE state='removed'";
            sql.ExecuteNonQuery();
            var inProgress = await Inspect(home);
            Check(inProgress.GetProperty("BaselineFingerprint").GetString() == after.GetProperty("BaselineFingerprint").GetString(),
                "an unfinished WAL transaction cannot change the audit snapshot");
            tx.Commit();
        }
        sql.Transaction = null;
        var modified = await Inspect(home);
        Check(modified.GetProperty("BaselineFingerprint").GetString() != after.GetProperty("BaselineFingerprint").GetString(),
            "the upgrade fingerprint catches even a retired digest change with identical totals");
        foreach (string digest in new[] { "short", new string('x', 64), Sha("valid") + "\0suffix" })
        {
            sql.CommandText = "UPDATE files SET hash=$digest WHERE state='removed'";
            sql.Parameters.AddWithValue("$digest", digest);
            sql.ExecuteNonQuery();
            sql.Parameters.Clear();
            await Inspect(home, "Invalid SHA-256 baseline");
        }
        sql.CommandText = "UPDATE files SET hash=NULL WHERE state='removed'";
        sql.ExecuteNonQuery();
        await Inspect(home, "Invalid SHA-256 baseline");
        sql.CommandText = "UPDATE files SET hash='" + Sha("retired") + "' WHERE state='removed'";
        sql.ExecuteNonQuery();
        Check((await Inspect(home)).GetProperty("BaselineFingerprint").GetString() == after.GetProperty("BaselineFingerprint").GetString(),
            "a malformed or lost retained digest blocks the update even when totals look valid");
        sql.CommandText = "UPDATE metrics SET bytes=bytes+1";
        sql.ExecuteNonQuery();
        await Inspect(home, "stored summary");
        Check(true, "a real counter mismatch still blocks the audit");
        sql.CommandText = "PRAGMA application_id=1";
        sql.ExecuteNonQuery();
        await Inspect(home, "Unrecognized catalog");
        Check(true, "the update audit refuses an unrelated SQLite application");
    }

    sealed class StepGate : IReadGate
    {
        public volatile int Budget;
        public int Calls;
        public int Load => Budget > 0 ? 0 : 100;
        public ValueTask<bool> Ready(CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            if (Budget <= 0) return ValueTask.FromResult(false);
            Interlocked.Decrement(ref Budget);
            return ValueTask.FromResult(true);
        }
        public void Dispose() { }
    }

    static async Task BusyInventory()
    {
        var (s, home) = Sample("inventory-gate");
        for (int i = 0; i < 310; i++)
        {
            File.WriteAllText(Path.Combine(s.Root, $"sample{i}"), i.ToString());
            Directory.CreateDirectory(Path.Combine(s.Root, $"empty{i}", "nested"));
        }
        var gate = new StepGate();
        await using var engine = new MonitorEngine(s, home, () => gate);
        await Wait(() => engine.Activity.Stage == "等待磁盘空闲", engine);
        Check(engine.Data.ReadSummary() is { Pending: 0, Files: 0 } && !engine.Data.Known("sample0"),
            "a busy drive prevents even the first inventory page");
        var calls = gate.Calls;
        gate.Budget = 1;
        await Wait(() => gate.Calls > calls + 1, engine);
        Check(engine.Data.ReadSummary() is { Pending: < 310, Files: 0 },
            "directory-only work also consumes a bounded page before rechecking load");
        engine.Pause(true);
        await Wait(() => engine.Activity.Stage == "已暂停", engine);
        gate.Budget = 10000;
        engine.Pause(false);
        await Wait(() => engine.Data.ReadSummary() is { Files: 310, Pending: 0 }, engine, 45);
        string manifest = Path.Combine(home, "verified.sha256");
        engine.Data.Export(manifest);
        Check(File.ReadLines(manifest).ToHashSet().SetEquals(Enumerable.Range(0, 310)
            .Select(i => Sha(i.ToString()) + "  sample" + i)), "all paths and digests match after inventory resumes");
    }
}

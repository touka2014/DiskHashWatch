using System.Diagnostics;
using System.IO;
using DiskHashWatch;

internal static partial class Program
{
    // The parent kills this fixture while the SQLite transaction is still open,
    // or just after a normal verification has committed and before disposal.
    static async Task InterruptRound(string filename, string phase)
    {
        if (!Paths.Inside(Path.GetTempPath(), filename) || phase is not ("before" or "after"))
            throw new ArgumentException("Unknown interruption fixture");
        using var db = new Catalog(filename, review: ReviewMode.Standard, requireExisting: true);
        if (db.Meta("fixture") != "endurance") throw new InvalidOperationException();
        var job = db.Next(true)!;
        if (phase == "after") db.Record(job, "ok", "", job.Hash, job.Path.Length);
        using var tx = db.Batch();
        if (phase == "before")
        {
            using var command = tx.Connection!.CreateCommand();
            command.Transaction = tx;
            command.CommandText = "DELETE FROM jobs; UPDATE meta SET v='0' WHERE k='paused'";
            command.ExecuteNonQuery();
        }
        Console.WriteLine("READY");
        Console.Out.Flush();
        await Task.Delay(Timeout.Infinite);
    }

    static async Task KillDuringRound(string filename, string phase)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--round-interrupt");
        start.ArgumentList.Add(filename);
        start.ArgumentList.Add(phase);
        using var child = Process.Start(start)!;
        try
        {
            if (await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30)) != "READY")
                throw new Exception("Interrupted round fixture did not reach the requested transaction boundary");
        }
        finally
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync();
        }
    }

    static async Task Endurance()
    {
        var (options, home) = Sample("endurance");
        string filename = options.Database(home);
        string[] files = ["fixed", "edited", "returned", "retired"];
        string Local(string path) => Path.Combine(options.Root, path);
        void Verify(Catalog db, Work work)
        {
            if (!File.Exists(Local(work.Path)))
                db.Record(work, "missing", "", null, 0);
            else
            {
                var text = File.ReadAllText(Local(work.Path));
                string actual = Sha(text);
                db.Record(work, work.Hash == null || actual == work.Hash ? "ok" : "changed", "", actual, text.Length);
            }
        }

        using (var seed = new Catalog(filename, options.Root))
        {
            foreach (string path in files) File.WriteAllText(Local(path), path);
            seed.Discover(files, 0);
            while (seed.Next(false) is { } work) Verify(seed, work);
            File.Delete(Local("retired"));
            seed.Touch("retired", 0, true);
            Verify(seed, seed.Next(false)!);
            seed.ConfirmRemoval(seed.Findings().Single(), options.Volume);
            seed.SetMeta("fixture", "endurance");
        }
        var first = await Inspect(home);
        for (int i = 1; i <= 12; i++)
        {
            string slot = Settings.SlotKey(new DateTime(2025, 12, 7, 2, 0, 0).AddDays(7 * i));
            var mode = i % 2 == 0 ? ReviewMode.Standard : ReviewMode.Strict;
            long id;
            using (var db = new Catalog(filename, options.Root, review: mode, requireExisting: true))
            {
                if (i == 4) File.WriteAllText(Local("edited"), "normal edit");
                if (i == 5)
                {
                    File.WriteAllText(Local("edited"), "another edit");
                    var pending = db.Next(false)!;
                    Check(pending.Approved == Sha("normal edit"), "a pending approval survives restart until reread");
                    Verify(db, pending);
                    Check(db.Findings().Single(x => x.Path == "edited").Expected == Sha("edited"),
                        "a second edit cannot inherit an earlier approval");
                }
                if (i == 8) File.WriteAllText(Local("edited"), "edited");
                if (i == 3)
                {
                    File.WriteAllText(Local("returned"), "returned");
                    db.Touch("returned", 0, false);
                    Verify(db, db.Next(false)!);
                }
                id = db.StartRound(slot);
                if (i == 1) File.Delete(Local("returned"));
                if (i is 9 or 10) db.SetMeta("paused", "1");
            }
            if (i is 9 or 10) await KillDuringRound(filename, i == 9 ? "before" : "after");
            using (var db = new Catalog(filename, options.Root, review: mode, requireExisting: true))
            {
                if (i is 9 or 10)
                {
                    Check(db.Meta("paused") == "1" && db.ReadSummary().Latest!.Done == (i == 9 ? 0 : 1),
                        "pause and exact committed progress survive termination " + (i == 9 ? "before" : "after") + " commit");
                    db.SetMeta("paused", "0");
                }
                if (db.StartRound(slot) != id) throw new Exception("Restart duplicated a running slot");
                while (db.Next(true) is { } job) Verify(db, job);
                var round = db.ReadSummary().Latest!;
                if (round.Ended == 0 || round.Total != (i == 2 ? 2 : 3) || round.Done + round.Deferred != round.Total
                    || round.Deferred != (i == 1 ? 1 : 0) || db.StartRound(slot) != 0)
                    throw new Exception("Coverage or schedule diverged at slot " + slot);
                var notice = db.PendingNotice();
                if (i is 4 or 5)
                {
                    if (notice.Faults != 1) throw new Exception("Missing new version alert");
                    db.MarkDelivered(notice.Revision);
                }
                else if (notice.Faults != 0) throw new Exception("Repeated alert at slot " + slot);
                if (i == 4 && !db.Approve(db.Findings().Single(x => x.Path == "edited")))
                    throw new Exception("Could not stage synthetic approval");
            }
            var audit = await Inspect(home);
            Check(audit.GetProperty("BaselineFingerprint").GetString() == first.GetProperty("BaselineFingerprint").GetString()
                && audit.GetProperty("Baselines").GetInt64() == 4 && audit.GetProperty("ActiveBaselines").GetInt64() == 3
                && audit.GetProperty("Rounds").GetInt64() == i && audit.GetProperty("RoundJobs").GetInt64() == 0,
                $"weekly slot {i}/12 retains all active and retired digests with no lost or duplicated jobs");
        }
    }
}

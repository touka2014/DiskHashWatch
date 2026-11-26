using System.IO;
using DiskHashWatch;

internal static partial class Program
{
    static async Task RootRestartReplacement()
    {
        string parent = Directory.CreateDirectory(Path.Combine(workspace, "root-swap-stopped")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(parent, "watched")).FullName;
        string incoming = Directory.CreateDirectory(Path.Combine(parent, "replacement")).FullName;
        string retired = Path.Combine(parent, "retired");
        string home = Path.Combine(parent, "state");
        Directory.CreateDirectory(Path.Combine(root, "nested"));
        const string relative = @"nested\kept.txt";
        string file = Path.Combine(root, relative);
        File.WriteAllText(file, "unchanged original bytes");
        var settings = Settings.Bind(root, new Settings { QuietSeconds = 1, IdleSeconds = 1, Weekly = false });
        settings.Save(home);

        (long, long, string) FileStamp()
        {
            using var handle = Native.OpenMetadata(file);
            return Native.Stamp(handle);
        }
        FileEntry Row(MonitorEngine engine) => engine.Data.ReadFiles("kept", "").Single();
        MonitorEngine Start() => new(Settings.Load(home), home, () => new SwitchGate { Allow = true });
        void ForgetJournalEvidence()
        {
            using var db = new Catalog(settings.Database(home));
            foreach (var key in new[] { Catalog.JournalCursor, Catalog.JournalScan, Catalog.JournalScanned, Catalog.JournalScope })
                db.SetMeta(key, "");
        }
        // Seen has one-second resolution. Cross the clock boundary before restarting
        // so an extra read is distinguishable even on the fastest local storage.
        static async Task NextSecond(long seen)
        {
            while (Paths.Now <= seen) await Task.Delay(40);
        }
        async Task WaitForScan(MonitorEngine engine, string marker) =>
            await Wait(() => engine.Data.ReadFiles(marker, "").SingleOrDefault()?.Expected == Sha(marker)
                && engine.Data.ReadSummary().Pending == 0 && engine.Activity.Stage == "监听中", engine);

        long firstSeen;
        await using (var original = Start())
        {
            await Wait(() => original.Data.ReadFiles("kept", "").SingleOrDefault()?.Expected == Sha("unchanged original bytes"),
                original);
            firstSeen = Row(original).Seen;
        }
        var before = FileStamp();
        Directory.Move(root, retired);
        Directory.Move(Path.Combine(retired, "nested"), Path.Combine(incoming, "nested"));
        Directory.Move(incoming, root);
        Check(Native.RootFileId(root, settings.Volume) != settings.RootFileId && FileStamp() == before,
            "offline replacement changes only the root identity while the original file ID, change time and length remain identical");

        ForgetJournalEvidence();
        await NextSecond(firstSeen);
        const string firstMarker = "new-root-marker";
        File.WriteAllText(Path.Combine(root, firstMarker), firstMarker);
        long recoveredSeen;
        await using (var recovered = Start())
        {
            await WaitForScan(recovered, firstMarker);
            var entry = Row(recovered);
            Check(entry.State == "ok" && entry.Expected == Sha("unchanged original bytes") && entry.Seen > firstSeen,
                "a root replaced while stopped rehashes a metadata-identical file without old USN evidence");
            recoveredSeen = entry.Seen;
        }
        ForgetJournalEvidence();
        await NextSecond(recoveredSeen);
        const string secondMarker = "second-boot-marker";
        File.WriteAllText(Path.Combine(root, secondMarker), secondMarker);
        await using var sameRoot = Start();
        await WaitForScan(sameRoot, secondMarker);
        Check(Row(sameRoot).Seen == recoveredSeen,
            "a later restart on the same replacement root inventories new files without rehashing the entire catalog");
    }
}

using System.IO;
using DiskHashWatch;

internal static partial class Program
{
    const string TransactionLog = @"$Extend\$RmMetadata\$TxfLog\$TxfLog.blf";

    static void MetadataRetries(string area, string volume)
    {
        string path = Path.Combine(area, "retry.sqlite3");
        const string known = @"$Extend\existing";
        const string ordinary = @"$Extend.old\real-error";
        const string copy = @"$Extend\pending-copy";
        using (var db = new Catalog(path))
        {
            db.Discover([known], 0);
            db.Record(db.Next(false)!, "ok", "", Sha("trusted"), 7);
            db.Touch(known, 0, true);
            db.Record(db.Next(false)!, "error", "read error", null, 0);
            foreach (string name in new[] { TransactionLog, ordinary })
            {
                db.Discover([name], 0);
                db.Record(db.Next(false)!, "error", "access denied", null, 0);
            }
            db.RememberCopy(known, copy, Paths.Now + 300);
            db.Discover(["$Mft"], 0);
        }
        using var reopened = new Catalog(path, volume);
        foreach (string format in new[] { "", "ReFS", "exFAT", "FAT32" })
        {
            reopened.FileSystem = format;
            reopened.ClearMetadataRetries();
            Check(reopened.ReadSummary() is { Files: 1, Pending: 5, Faults: 3 },
                $"no NTFS cleanup on a disconnected or different filesystem ({format})");
        }
        reopened.FileSystem = "ntfs";
        reopened.ClearMetadataRetries();
        reopened.ClearMetadataRetries();
        var rows = reopened.ReadFiles("", "");
        Check(reopened.ReadSummary() is { Files: 1, Pending: 3, Faults: 2 } && reopened.ReadAlerts().Faults == 2
            && rows.Count == 3 && rows.Single(f => f.RelativePath == known).Expected == Sha("trusted")
            && rows.Single(f => f.RelativePath == ordinary).State == "error"
            && rows.Single(f => f.RelativePath == copy).Pending,
            "metadata cleanup is idempotent and retains baseline errors, user errors and pending copy references");
        var manifest = Path.Combine(area, "reserved.sha256");
        File.WriteAllText(manifest, Sha("payload") + "  " + TransactionLog.Replace('\\', '/'));
        bool rejected = false;
        try { reopened.ImportReference(manifest, volume); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && reopened.ReadSummary().Files == 1, "manifest cannot introduce an NTFS reserved path");
    }

    static async Task VolumeMetadataChecks()
    {
        string area = Directory.CreateDirectory(Path.Combine(workspace, "metadata")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(area, "archive")).FullName;
        var settings = Settings.Bind(root, new Settings { QuietSeconds = 1, Weekly = false });

        // A synthetic directory record never needs a handle to the system directory.
        string volume = Path.GetPathRoot(area)!;
        string[] reserved = ["$Mft", "$MftMirr", "$LogFile", "$Volume", "$AttrDef", "$Bitmap", "$Boot",
            "$BadClus", "$Secure", "$UpCase", "$Extend", TransactionLog];
        Check(reserved.All(name => Paths.Ignored(name.ToLowerInvariant(), volume, "nTfS"))
            && reserved.All(name => !Paths.Ignored(name, root, "NTFS") && !Paths.Ignored("archive\\" + name, volume, "NTFS"))
            && !Paths.Ignored("$Extend.old", volume, "NTFS") && !Paths.Ignored("$Mft.txt", volume, "NTFS"),
            "NTFS metadata uses exact volume-root components without a blanket dollar-prefix exclusion");
        foreach (string format in new[] { "NTFS", "ReFS", "exFAT", "FAT32" })
        {
            Check(Paths.Ignored(@"$recycle.bin\item", volume, format)
                && Paths.Ignored(@"System Volume Information\data", volume, format)
                && !Paths.Ignored(@"$RECYCLE.BIN\item", root, format)
                && !Paths.Ignored(@"System Volume Information\data", root, format)
                && (format == "NTFS" || reserved.All(name => !Paths.Ignored(name, volume, format))),
                $"{format} separates Windows volume directories from user names");
        }
        MetadataRetries(area, volume);
        using (var db = new Catalog(Path.Combine(area, "journal.sqlite3"), volume) { FileSystem = "NTFS" })
        {
            db.AnchorJournal(new(1, 0, 10), false, "", "fixture");
            var entry = new JournalRecord("file", "parent", "$TxfLog", 0x100, FileAttributes.Directory, 2, 10);
            bool scan = db.ApplyJournal(1, 10, 20, [entry], "serial", _ => @"$Extend\$RmMetadata", volume, 0, default);
            Check(!scan && db.Meta(Catalog.JournalCursor) == Catalog.Position(1, 20),
                "NTFS metadata directory events advance the cursor without scheduling inventory");
            db.FileSystem = "ReFS";
            Check(db.ApplyJournal(1, 20, 30, [entry with { Version = 3, Usn = 20 }], "serial",
                    _ => @"$Extend\$RmMetadata", volume, 0, default),
                "ReFS retains ordinary namespace events with NTFS-like names");
        }

        string[] ordinary = [TransactionLog, @"System Volume Information\one.bin",
            @"$RECYCLE.BIN\two.bin", "$Mft", "$private.txt"];
        foreach (string name in ordinary)
        {
            string file = Path.Combine(root, name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, name);
        }
        await using var engine = new MonitorEngine(settings, Path.Combine(area, "state"), () => new SwitchGate { Allow = true });
        await Wait(() => engine.Data.ReadSummary().Files == ordinary.Length && engine.Data.ReadSummary().Pending == 0, engine);
        var rows = engine.Data.ReadFiles("", "");
        Check(ordinary.All(name => rows.Any(f => f.RelativePath == name && f.Expected == Sha(name))),
            "an archive subfolder keeps ordinary names that match volume-root metadata directories");
        File.WriteAllText(Path.Combine(root, ordinary[1]), "changed");
        await Wait(() => engine.Data.ReadFiles("one.bin", "").Single().State == "changed", engine);
        Check(engine.Data.ReadFiles("one.bin", "").Single().Expected == Sha(ordinary[1]),
            "watching a user-owned system-like folder still detects mismatches against the original hash");
    }
}

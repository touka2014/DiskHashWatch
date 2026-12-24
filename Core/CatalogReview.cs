using Microsoft.Data.Sqlite;

namespace DiskHashWatch;

public sealed partial class Catalog
{
    void InitializeReview() => Exec("""
        CREATE INDEX IF NOT EXISTS removed_files ON files(path) WHERE state='removed';
        CREATE INDEX IF NOT EXISTS excluded_files ON files(path) WHERE state='excluded';
        CREATE TABLE IF NOT EXISTS removalSignals(
          id INTEGER PRIMARY KEY, path TEXT NOT NULL, time INTEGER NOT NULL, kind TEXT NOT NULL,
          hash TEXT NOT NULL, fileId TEXT, current INTEGER NOT NULL DEFAULT 1);
        CREATE INDEX IF NOT EXISTS removal_current ON removalSignals(path,id) WHERE current=1;
        CREATE TRIGGER IF NOT EXISTS expire_signal AFTER UPDATE OF state,path ON files
        WHEN OLD.path!=NEW.path OR NEW.state IN ('ok','changed') BEGIN
          UPDATE removalSignals SET current=0 WHERE path=OLD.path AND current=1;
        END;
        CREATE TRIGGER IF NOT EXISTS retire_signal AFTER DELETE ON files BEGIN
          UPDATE removalSignals SET current=0 WHERE path=OLD.path AND current=1;
        END;
        CREATE TRIGGER IF NOT EXISTS skip_excluded AFTER UPDATE OF due ON files
        WHEN NEW.state='excluded' AND NEW.due IS NOT NULL BEGIN
          UPDATE files SET due=NULL WHERE path=NEW.path;
        END;
        """);

    // These observations are evidence of a filesystem operation, never of intent.
    // Kept inside the same transaction as its watcher batch or USN checkpoint.
    internal void ObserveRemoval(string path, string kind, long time, bool subtree = true, string? identity = null)
    {
        string key = MatchObservedPath(path);
        void Add(string clause, string name) => Exec($"""
            INSERT INTO removalSignals(path,time,kind,hash,fileId)
              SELECT f.path,$t,$k,f.hash,i.id FROM files f LEFT JOIN fileIdentity i ON i.path=f.path
              WHERE {clause} AND f.hash IS NOT NULL AND f.state NOT IN ('removed','excluded')
              AND ($identity IS NULL OR i.id=$identity)
              AND NOT EXISTS(SELECT 1 FROM removalSignals e WHERE e.path=f.path AND e.current=1 AND e.kind=$k)
            """, ("k", kind), ("t", time), ("identity", identity), ("name", name),
            ("lo", name + "\\"), ("hi", name + "]"));
        Add("f.path=$name", key);
        if (subtree)
            foreach (string prefix in SubtreePrefixes(path))
                Add("f.path>=$lo AND f.path<$hi", prefix);
    }

    // Defer the rule decision until rename/copy processing can recover an existing
    // expectation. Never discard a trusted import, relink target or a newer event.
    internal bool SkipNewFile(Work item)
    {
        if (item.Hash != null) return false;
        using var tx = Batch();
        MatchCreatedFile(item.Path, 0);
        using var drop = Cmd(db, """
            DELETE FROM files WHERE path=$p AND gen=$g AND hash IS NULL AND state='new'
              AND NOT EXISTS(SELECT 1 FROM pendingCopies WHERE path=$p)
              AND NOT EXISTS(SELECT 1 FROM relinkRequests WHERE target=$p)
            """, ("p", item.Path), ("g", item.Generation));
        bool skipped = drop.ExecuteNonQuery() == 1;
        if (!skipped)
        {
            using var refreshed = Cmd(db, "SELECT 1 FROM files WHERE path=$p AND hash IS NULL AND gen=$g",
                ("p", item.Path), ("g", item.Generation));
            skipped = refreshed.ExecuteScalar() == null;
        }
        tx.Commit();
        return skipped;
    }

    void CheckReviewRoot(SqliteConnection c, string volume)
    {
        if (monitoredRoot == null || monitoredVolume != null && !monitoredVolume.Equals(volume, StringComparison.OrdinalIgnoreCase) ||
            FolderAccess.ConnectedFormat(monitoredRoot, volume) is not { } format || !Directory.Exists(monitoredRoot))
            throw new IOException(StaleFinding);
        if (!FolderAccess.HasStableIdentity(format)) return;
        using var root = Cmd(c, "SELECT v FROM meta WHERE k=$key", ("key", WatchScope));
        if (root.ExecuteScalar() is string id && Native.RootFileId(monitoredRoot, volume) != id)
            throw new IOException(StaleFinding);
    }

    public void ConfirmRemovals(IReadOnlyList<Finding> selected, string expectedVolume)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        CheckReviewRoot(c, expectedVolume);
        foreach (var item in selected)
        {
            if (item.Members != null) throw new IOException(StaleFinding);
            ConfirmOne(c, item, expectedVolume);
        }
        CheckReviewRoot(c, expectedVolume);
        tx.Commit();
    }

    public void UndoRemovals(IReadOnlyList<Finding> selected)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        foreach (var f in selected)
        {
            using var restore = Cmd(c, """
                UPDATE files SET state='reference',due=0,gen=gen+1,detail=''
                WHERE path=$p AND hash=$h AND gen=$g AND seen=$t AND state='removed' AND due IS NULL
                """, ("p", f.Path), ("h", f.Expected), ("g", f.Generation), ("t", f.Seen));
            if (f.State != "removed" || restore.ExecuteNonQuery() != 1) throw new IOException(StaleFinding);
            Write(c, "INSERT INTO history(time,path,action,oldhash) VALUES($t,$p,'undo-removal',$h)",
                ("t", Paths.Now), ("p", f.Path), ("h", f.Expected));
        }
        tx.Commit();
    }

    public void SetExcluded(FileEntry file, bool exclude)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        string expected = exclude ? "ok" : "excluded";
        using var command = Cmd(c, """
            UPDATE files SET state=$next,gen=gen+1,due=$due,detail='',approved=NULL
            WHERE path=$p AND hash=$h AND gen=$g AND state=$old AND seen=$seen AND due IS NULL
              AND NOT EXISTS(SELECT 1 FROM relinkRequests WHERE target=$p)
            """, ("p", file.RelativePath), ("g", file.Generation), ("h", file.Expected),
            ("old", expected), ("seen", file.Seen), ("next", exclude ? "excluded" : "reference"),
            ("due", exclude ? null : 0));
        if (file.State != expected || command.ExecuteNonQuery() != 1) throw new IOException(StaleFinding);
        if (exclude) SettleOldJob(c, file.RelativePath, "用户已暂停此文件的核对");
        Write(c, "INSERT INTO history(time,path,action,oldhash) VALUES($t,$p,$action,$h)",
            ("t", Paths.Now), ("p", file.RelativePath), ("action", exclude ? "exclude" : "resume"), ("h", file.Expected));
        tx.Commit();
    }

    // This view has no 500-row cap. Selection is always a snapshot of concrete
    // records, never a wildcard that could admit later arrivals at confirmation.
    public List<Finding> ReviewItems(string search, string filter, Settings settings)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction(deferred: true);
        bool separate = settings.SeparateFileChanges();
        string faultsOnly = separate ? " AND NOT " + IsChange : "";
        bool moveFilter = filter is "moves" or "activity-moves";
        bool recycleFilter = filter is "recycled" or "activity-recycled";
        string states = filter switch
        {
            "removed" => "f.state='removed'",
            "excluded" => "f.state='excluded'",
            "changed" => "f.state IN " + FaultStates + " AND f.state='changed'",
            "errors" => "f.state IN " + FaultStates + " AND f.state IN ('error','unstable')",
            "activity" or "activity-moves" or "activity-recycled" => separate ? "f.state='missing' AND " + IsChange : "0",
            "missing" or "recycled" or "moves" => "f.state='missing'" + faultsOnly,
            _ => "f.state IN " + FaultStates + faultsOnly,
        };
        bool activity = filter is "activity" or "activity-moves" or "activity-recycled";
        if (ContentPolicy)
            states = filter switch
            {
                "activity" or "activity-moves" or "activity-recycled" => policy == ReviewMode.Strict ? "f.state='missing'" : "0",
                "missing" or "recycled" or "moves" => "0",
                "removed" or "excluded" or "errors" or "changed" => states,
                _ => IntegrityRows,
            };
        using var q = Cmd(c, $"""
            SELECT f.path,{(activity ? "f.state,f.detail,f.hash,f.actual" : ReportColumns)},f.seen,f.gen,
              e.kind,e.time, r.path IS NOT NULL,
              (SELECT h.time FROM history h WHERE h.path=f.path AND h.action IN {PathActions}
               ORDER BY h.id DESC LIMIT 1),
              CASE WHEN $moves AND f.state='missing' AND f.due IS NULL THEN
                (SELECT g.path FROM fileIdentity a JOIN fileIdentity b ON a.id=b.id AND a.birth=b.birth
                 JOIN files g ON g.path=b.path AND g.path!=f.path
                 WHERE a.path=f.path AND a.links=1 AND b.links=1 AND g.hash=f.hash AND g.state='ok'
                   AND g.hash=g.actual AND g.due IS NULL LIMIT 1) END, {IsChange},
              f.due IS NOT NULL,f.approved IS NOT NULL
            FROM files f {ReportJoin} LEFT JOIN recycleEvidence r ON r.path=f.path
            LEFT JOIN removalSignals e ON e.id=(SELECT id FROM removalSignals
               WHERE path=f.path AND current=1 AND hash=f.hash ORDER BY id DESC LIMIT 1)
            WHERE {states} AND ($find='' OR instr(dhw_fold(f.path),dhw_fold($find))>0)
            ORDER BY CASE f.state WHEN 'changed' THEN 0 WHEN 'error' THEN 1 WHEN 'unstable' THEN 2 ELSE 3 END,
              f.seen DESC, f.path
            """, ("find", search), ("moves", settings.IdentifyMoves() || moveFilter));
        var items = new List<Finding>();
        using (var reader = q.ExecuteReader())
            while (reader.Read())
            {
                string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
                bool recycled = reader.GetBoolean(9);
                string? move = Text(11);
                if (recycleFilter && !recycled || moveFilter && move == null) continue;
                items.Add(new Finding(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    Text(3), Text(4), reader.GetInt64(5), reader.GetInt64(6))
                {
                    Evidence = recycled ? "recycled" : Text(7),
                    Observed = !reader.IsDBNull(8) ? reader.GetInt64(8) : reader.IsDBNull(10) ? 0 : reader.GetInt64(10),
                    Candidate = (!ContentPolicy || activity) && (settings.IdentifyMoves() || moveFilter) ? move : null,
                    ReviewRecycle = recycled && settings.MarkRecycled(),
                    IsPathChange = separate && reader.GetBoolean(12),
                    ReadPending = reader.GetString(1) == "changed" && reader.GetBoolean(13),
                    ApprovalPending = reader.GetString(1) == "changed" && reader.GetBoolean(14)
                });
            }
        if (!settings.GroupByDirectory() || filter is "removed" or "excluded") return items;
        return GroupMissing(c, items);
    }

    static List<Finding> GroupMissing(SqliteConnection c, List<Finding> items)
    {
        // Walk up only through fully missing catalog branches. Never infer that
        // a directory was deleted or access the monitored disk just to draw a list.
        var roots = new Dictionary<string, string>(StringComparer.Ordinal);
        string Prefix(string folder)
        {
            if (roots.TryGetValue(folder, out string? result)) return result;
            string top = folder;
            while (Path.GetDirectoryName(top) is { Length: > 0 } parent)
            {
                using var live = Cmd(c, """
                    SELECT 1 FROM files WHERE path>=$lo AND path<$hi AND state NOT IN ('missing','removed') LIMIT 1
                    """, ("lo", parent + "\\"), ("hi", parent + "]"));
                if (live.ExecuteScalar() != null) break;
                top = parent;
            }
            return roots[folder] = top;
        }
        var result = new List<Finding>();
        var groups = new Dictionary<(string Folder, bool Recycled, bool Quiet), List<Finding>>();
        static long TimeOf(Finding row) => row.Observed > 0 ? row.Observed : row.Seen;
        void Emit(List<Finding> batch)
        {
            if (batch.Count == 1) { result.Add(batch[0]); return; }
            string common = Path.GetDirectoryName(batch[0].Path)!;
            foreach (var file in batch)
                while (!file.Path.StartsWith(common + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    common = Path.GetDirectoryName(common)!;
            result.Add(new(common, "missing", "此目录下有多项文件缺失", null, null, batch.Max(x => x.Seen))
                { Members = batch, ReviewRecycle = batch[0].ReviewRecycle, IsPathChange = batch[0].IsPathChange });
        }
        foreach (var item in items)
        {
            if (item.State != "missing" || item.Candidate != null ||
                Path.GetDirectoryName(item.Path) is not { Length: > 0 } folder)
            {
                result.Add(item);
                continue;
            }
            var key = (Prefix(folder), item.Evidence == "recycled", item.IsPathChange);
            if (!groups.TryGetValue(key, out var rows)) groups.Add(key, rows = []);
            rows.Add(item);
        }
        // Keep independent incidents apart even when a common parent has no remaining files.
        foreach (var rows in groups.Values)
        {
            var batch = new List<Finding>();
            foreach (var row in rows.OrderByDescending(TimeOf))
            {
                if (batch.Count > 0 && TimeOf(batch[0]) - TimeOf(row) > 600)
                {
                    Emit(batch);
                    batch = [];
                }
                batch.Add(row);
            }
            Emit(batch);
        }
        return result;
    }
}

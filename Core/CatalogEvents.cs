namespace DiskHashWatch;

internal readonly record struct InventoryFile(string Path, (long Change, long Size, string Id)? Stamp,
    (long Birth, uint Links)? Identity = null, (long Modified, long Size)? FolderStamp = null);

public sealed partial class Catalog
{
    // An NTFS change-time and file ID from the very handle that was hashed. These
    // avoid rereading an unchanged archive at each login. A lost watcher buffer
    // explicitly bypasses this optimization; so does a scheduled full round.
    void InitializeEvents() => Exec("""
        CREATE TABLE IF NOT EXISTS observations(
          path TEXT PRIMARY KEY, changed INTEGER NOT NULL, size INTEGER NOT NULL, id TEXT NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS renameOrigins(
          path TEXT PRIMARY KEY, hash TEXT NOT NULL, bytes INTEGER NOT NULL, until INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS renameOriginExpiry ON renameOrigins(until);
        CREATE INDEX IF NOT EXISTS renameOriginSpelling ON renameOrigins(dhw_fold(path));
        CREATE TABLE IF NOT EXISTS heldOrigins(path TEXT PRIMARY KEY) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS pendingCopies(
          path TEXT PRIMARY KEY, hash TEXT NOT NULL, bytes INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS recoveryQueued(path TEXT PRIMARY KEY) WITHOUT ROWID;
        CREATE TRIGGER IF NOT EXISTS move_observation AFTER UPDATE OF path ON files
        WHEN OLD.path != NEW.path BEGIN
          UPDATE observations SET path=NEW.path WHERE path=OLD.path;
          UPDATE OR IGNORE pendingCopies SET path=NEW.path WHERE path=OLD.path;
          DELETE FROM pendingCopies WHERE path=OLD.path;
          INSERT OR REPLACE INTO renameOrigins(path,hash,bytes,until)
            SELECT OLD.path,OLD.hash,OLD.bytes,CAST(strftime('%s','now') AS INTEGER)+60
            WHERE OLD.hash IS NOT NULL;
        END;
        CREATE TRIGGER IF NOT EXISTS remove_observation AFTER DELETE ON files BEGIN
          DELETE FROM observations WHERE path=OLD.path;
          DELETE FROM pendingCopies WHERE path=OLD.path;
        END;
        CREATE TEMP TABLE IF NOT EXISTS inventorySeen(
          path TEXT PRIMARY KEY, changed INTEGER, size INTEGER, id TEXT, birth INTEGER, links INTEGER,
          modified INTEGER, listedSize INTEGER
        ) WITHOUT ROWID;
        CREATE TEMP TABLE IF NOT EXISTS folderSnapshot(
          path TEXT PRIMARY KEY, modified INTEGER, listedSize INTEGER
        ) WITHOUT ROWID;
        """);

    void SaveObservation(string path, (long Change, long Size, string Id) s, (long Birth, uint Links)? identity,
        long? lastWrite)
    {
        Exec("INSERT OR REPLACE INTO observations VALUES($p,$c,$s,$i)",
            ("p", path), ("c", s.Change), ("s", s.Size), ("i", s.Id));
        // Directory listings expose last-write time. FAT drivers may return zero for ChangeTime.
        if (lastWrite.HasValue)
            Exec("INSERT OR REPLACE INTO folderSnapshot(path,modified,listedSize) VALUES($p,$m,$s)",
                ("p", path), ("m", lastWrite.Value), ("s", s.Size));
        Exec("DELETE FROM recycleEvidence WHERE path=$p", ("p", path));
        if (identity is { } g && ValidIdentity(s.Id, g.Birth, g.Links))
            Exec("INSERT OR REPLACE INTO fileIdentity(path,id,birth,links) VALUES($p,$id,$birth,$links)",
                ("p", path), ("id", s.Id), ("birth", g.Birth), ("links", (long)g.Links));
        else
            Exec("DELETE FROM fileIdentity WHERE path=$p", ("p", path));
    }

    internal void BeginInventory() => Exec("DELETE FROM inventorySeen");

    // Run only on the worker after the update audit and root identity check.
    // Remove stale queue rows without a digest. Keep all trusted expectations
    // and unfinished operations, including copies waiting to inherit a digest.
    internal void ClearMetadataRetries()
    {
        if (monitoredRoot == null || !Paths.IsVolumeRoot(monitoredRoot)
            || !FileSystem.Equals("NTFS", StringComparison.OrdinalIgnoreCase)) return;
        db.CreateFunction<string, bool>("dhw_metadata", p => Paths.Ignored(p, monitoredRoot, FileSystem));
        Exec("""
            DELETE FROM files WHERE due IS NOT NULL AND hash IS NULL AND approved IS NULL
              AND state IN ('new','error','unstable') AND dhw_metadata(path)
              AND NOT EXISTS(SELECT 1 FROM pendingCopies WHERE path=files.path)
              AND NOT EXISTS(SELECT 1 FROM renameOrigins WHERE path=files.path)
              AND NOT EXISTS(SELECT 1 FROM relinkRequests WHERE target=files.path)
              AND NOT EXISTS(SELECT 1 FROM jobs WHERE path=files.path)
            """);
    }

    // The process could stop between an editor moving the original to a backup
    // and installing the replacement. Wall-clock time spent offline cannot
    // prove the old name was genuinely retired.
    internal void HoldRenameOrigins() =>
        Exec("INSERT OR IGNORE INTO heldOrigins SELECT path FROM renameOrigins");

    internal void BeginWatchGap(string notice)
    {
        using var tx = Batch();
        MarkWatchGap(notice);
        tx.Commit();
    }

    void MarkWatchGap(string notice)
    {
        HoldRenameOrigins();
        Exec("DELETE FROM recoveryQueued");
        SetMeta("watchGap", "1");
        SetMeta("inventoryNote", notice);
    }

    internal bool HasPartialRecovery()
    {
        using var q = Cmd(db, "SELECT 1 FROM recoveryQueued LIMIT 1");
        return q.ExecuteScalar() != null;
    }

    internal void ObserveInventory(List<InventoryFile> batch, long due)
    {
        Discover(batch.Select(entry => entry.Path), due);
        using var tx = Batch();
        using var insert = Cmd(db, """
            INSERT OR REPLACE INTO inventorySeen(path,changed,size,id,birth,links,modified,listedSize)
            VALUES ($p,$c,$s,$i,$b,$l,$m,$n)
            """, ("p", ""), ("c", null), ("s", null), ("i", null), ("b", null), ("l", null),
            ("m", null), ("n", null));
        foreach (var entry in batch)
        {
            string key = MatchObservedPath(entry.Path);
            if (key != entry.Path && entry.Stamp is { } stamp && entry.Identity is { } guard
                && SameSpelling(key, entry.Path) && KnownIdentity(key, stamp.Id, guard.Birth))
            {
                Rename(key, entry.Path, due, "rename-id");
                key = entry.Path;
            }
            insert.Parameters["$p"].Value = key;
            insert.Parameters["$c"].Value = (object?)entry.Stamp?.Change ?? DBNull.Value;
            insert.Parameters["$s"].Value = (object?)entry.Stamp?.Size ?? DBNull.Value;
            insert.Parameters["$i"].Value = (object?)entry.Stamp?.Id ?? DBNull.Value;
            insert.Parameters["$b"].Value = (object?)entry.Identity?.Birth ?? DBNull.Value;
            insert.Parameters["$l"].Value = entry.Identity is { } g ? (object)(long)g.Links : DBNull.Value;
            insert.Parameters["$m"].Value = (object?)entry.FolderStamp?.Modified ?? DBNull.Value;
            insert.Parameters["$n"].Value = (object?)entry.FolderStamp?.Size ?? DBNull.Value;
            insert.ExecuteNonQuery();
        }
        tx.Commit();
    }

    internal void FinishInventory(bool wholeVolume, bool compareStamps, bool recheckAll, long due,
        bool compareFolderSnapshot = false)
    {
        using var tx = Batch();
        // A process can exit between the two rename notifications of ReplaceFile.
        // Restore its old path's baseline before starting any content reads.
        Exec("""
            UPDATE files AS f SET hash=(SELECT hash FROM renameOrigins WHERE path=f.path),
              bytes=(SELECT bytes FROM renameOrigins WHERE path=f.path),state='reference',due=$d,gen=gen+1
            WHERE f.hash IS NULL AND f.path IN (
              SELECT r.path FROM renameOrigins r JOIN inventorySeen i ON i.path=r.path
              WHERE r.until >= $now OR r.path IN heldOrigins
            )
            """, ("d", due), ("now", Paths.Now));
        var aliases = new List<string>();
        using (var q = Cmd(db, """
            SELECT DISTINCT f.path FROM renameOrigins r JOIN files f ON f.pathFold=dhw_fold(r.path)
            JOIN inventorySeen i ON i.path=f.path WHERE (r.until >= $t OR r.path IN heldOrigins)
              AND f.path!=r.path AND f.hash IS NULL
            """, ("t", Paths.Now)))
        using (var rows = q.ExecuteReader())
            while (rows.Read()) aliases.Add(rows.GetString(0));
        foreach (string path in aliases)
            RestoreReplacedPath(path, Paths.Now, due);
        ReconcileInventoryIdentity(due);
        if (compareFolderSnapshot)
        {
            // Directory enumeration supplies these metadata values in batches. They
            // schedule reads, never mark a file verified or replace its baseline.
            Exec("""
                UPDATE files SET due=$d,gen=gen+1 WHERE due IS NULL AND hash IS NOT NULL AND path IN (
                  SELECT i.path FROM inventorySeen i LEFT JOIN folderSnapshot s ON s.path=i.path
                  WHERE (s.path IS NULL AND $checkNew) OR (s.path IS NOT NULL AND
                    (i.modified IS NULL OR i.modified IS NOT s.modified OR i.listedSize IS NOT s.listedSize)));
                INSERT OR REPLACE INTO folderSnapshot SELECT path,modified,listedSize FROM inventorySeen;
                """, ("d", due), ("checkNew", !compareStamps && !recheckAll));
            if (wholeVolume)
                Exec("DELETE FROM folderSnapshot WHERE path NOT IN (SELECT path FROM inventorySeen)");
        }
        Exec("""
            UPDATE files SET due=$d,gen=gen+1 WHERE due IS NULL AND path IN (
              SELECT i.path FROM inventorySeen i JOIN files f ON f.path=i.path
              LEFT JOIN observations o ON o.path=f.path
              WHERE f.state IN ('missing','removed') OR (f.hash IS NOT NULL AND
                (($force AND NOT EXISTS(SELECT 1 FROM recoveryQueued g WHERE g.path=i.path))
                  OR ($compare AND (o.id IS NULL OR i.id IS NULL OR
                  o.id!=i.id OR o.changed!=i.changed OR o.size!=i.size))))
            )
            """, ("d", due), ("force", recheckAll), ("compare", compareStamps));
        // Do not infer absence from a subtree, an inaccessible directory, or an
        // unplugged disk. A queued read confirms absence before changing state.
        if (wholeVolume)
            Exec("""
                UPDATE files SET due=0,gen=gen+1 WHERE due IS NULL AND state NOT IN ('missing','removed')
                AND NOT EXISTS(SELECT 1 FROM inventorySeen i WHERE i.path=files.path)
                """);
        if (recheckAll)
        {
            if (wholeVolume)
            {
                Exec("DELETE FROM recoveryQueued");
                SetMeta("watchGap", "0");
            }
            else
            {
                // An inaccessible subtree keeps coverage open. The rest of an
                // 8 TB archive must not be hashed again at each 15-minute retry.
                Exec("""
                    INSERT OR IGNORE INTO recoveryQueued
                    SELECT i.path FROM inventorySeen i JOIN files f ON f.path=i.path WHERE f.hash IS NOT NULL
                    """);
            }
        }
        if (wholeVolume) Exec("DELETE FROM heldOrigins");
        ClearExpiredOrigins(Paths.Now);
        tx.Commit();
    }

    internal void ClearExpiredOrigins(long now) =>
        Exec("DELETE FROM renameOrigins WHERE until<$t AND path NOT IN heldOrigins", ("t", now));

    // True renames transfer a record. If an editor subsequently installs a new
    // file at the vacated name in another notification batch, revive its prior
    // checksum before the new bytes can establish a baseline.
    internal void RestoreReplacedPath(string path, long observedAt, long due)
    {
        string? original = null;
        using (var prior = Cmd(db, """
            SELECT path FROM renameOrigins WHERE dhw_fold(path)=$fold AND (until >= $t OR path IN heldOrigins)
            ORDER BY path=$p DESC
            """, ("fold", path.ToUpperInvariant()), ("p", path), ("t", observedAt)))
        using (var rows = prior.ExecuteReader())
            while (rows.Read())
            {
                string candidate = rows.GetString(0);
                if (candidate == path || SameSpelling(candidate, path)) { original = candidate; break; }
            }
        if (original == null) return;
        path = MatchObservedPath(path);
        Touch(path, due, false);
        Exec("""
            UPDATE files SET hash=(SELECT hash FROM renameOrigins WHERE path=$source),
              bytes=(SELECT bytes FROM renameOrigins WHERE path=$source),state='reference',approved=NULL
            WHERE path=$p AND hash IS NULL
            """, ("p", path), ("source", original));
    }

    internal void QueueRemovedTree(string path, long due)
    {
        // The trailing separator bounds descendants and lets SQLite use the
        // binary path index. A common prefix like "photos-old" is excluded.
        foreach (string prefix in SubtreePrefixes(path))
            Exec("UPDATE files SET due=$d,gen=gen+1 WHERE state!='removed' AND path >= $lo AND path < $hi",
                ("d", due), ("lo", prefix + "\\"), ("hi", prefix + "]"));
    }

    List<string> SubtreePrefixes(string path)
    {
        // A trusted manifest can predate the creation of the folder and supply
        // a different spelling. Narrow via the index, then ask NTFS to settle
        // each spelling difference in its own parent directory.
        string folded = path.ToUpperInvariant();
        using var query = Cmd(db, """
            SELECT DISTINCT substr(path,1,length($path)) FROM files
            WHERE pathFold >= $lo AND pathFold < $hi
            """, ("path", path), ("lo", folded + "\\"), ("hi", folded + "]"));
        using var rows = query.ExecuteReader();
        List<string> matches = [];
        PathSpelling? names = null;
        while (rows.Read())
        {
            string spelling = rows.GetString(0);
            if (spelling == path || (monitoredRoot != null && (names ??= new(monitoredRoot)).Equivalent(spelling, path)))
                matches.Add(spelling);
        }
        return matches;
    }

    internal bool SameSpelling(string first, string second) =>
        first.Equals(second, StringComparison.OrdinalIgnoreCase) && monitoredRoot != null
            && new PathSpelling(monitoredRoot).Equivalent(first, second);

    // Both names still exist: the original may have been atomically replaced.
    // Keep its baseline at its pathname. The destination inherits the same
    // expectation only if a regular file can actually be read there. Windows'
    // ephemeral ReplaceFile backup can vanish before any read should occur.
    internal void RememberCopy(string oldPath, string newPath, long due)
    {
        string source = MatchObservedPath(oldPath), target = MatchObservedPath(newPath);
        if (source != oldPath && !SameSpelling(source, oldPath)) return;
        Exec("""
            INSERT OR IGNORE INTO pendingCopies(path,hash,bytes)
            SELECT $new,hash,bytes FROM files WHERE path=$old AND hash IS NOT NULL
              AND NOT EXISTS(SELECT 1 FROM files WHERE path=$new AND hash IS NOT NULL)
            """, ("new", target), ("old", source));
        Touch(target, due, false);
    }

    internal Work ApplyCopyReference(Work item)
    {
        if (item.Hash != null) return item;
        using var expected = Cmd(db, "SELECT hash FROM pendingCopies WHERE path=$p", ("p", item.Path));
        if (expected.ExecuteScalar() is not string hash) return item;
        using var tx = Batch();
        using var assign = Cmd(db, """
            UPDATE files SET hash=$h,bytes=(SELECT bytes FROM pendingCopies WHERE path=$p),
              state='reference' WHERE path=$p AND gen=$g AND hash IS NULL
            """, ("p", item.Path), ("h", hash), ("g", item.Generation));
        if (assign.ExecuteNonQuery() == 1)
        {
            item = item with { Hash = hash };
            Exec("DELETE FROM pendingCopies WHERE path=$p", ("p", item.Path));
        }
        tx.Commit();
        return item;
    }

    internal void MoveWatchedPath(string oldPath, string newPath, long due)
    {
        // Enumeration may have inserted an unverified target first. Verified
        // destination records retain precedence if two different trees collide.
        void MoveOne(string source, string destination)
        {
            if (!source.Equals(destination, StringComparison.OrdinalIgnoreCase))
                destination = MatchObservedPath(destination);
            Exec("""
                DELETE FROM files WHERE path=$new AND hash IS NULL
                  AND EXISTS(SELECT 1 FROM files WHERE path=$old AND hash IS NOT NULL)
                """, ("old", source), ("new", destination));
            Rename(source, destination, due);
        }
        if (oldPath == newPath) return;
        string originalKey = MatchObservedPath(oldPath);
        if (originalKey == oldPath || SameSpelling(originalKey, oldPath))
            MoveOne(originalKey, newPath);
        // Read a bounded page, close the reader, then move rows. The containing
        // notification transaction commits both descendants and active jobs.
        foreach (var prefix in SubtreePrefixes(oldPath))
        {
            string cursor = prefix + "\\";
            while (true)
            {
                var rows = new List<string>(256);
                using (var q = Cmd(db, """
                    SELECT path FROM files WHERE path>$after AND path<$hi ORDER BY path LIMIT 256
                    """, ("after", cursor), ("hi", prefix + "]")))
                using (var reader = q.ExecuteReader())
                    while (reader.Read()) rows.Add(reader.GetString(0));
                foreach (var source in rows)
                    MoveOne(source, newPath + source[prefix.Length..]);
                if (rows.Count < 256) break;
                cursor = rows[^1];
            }
        }
    }
}

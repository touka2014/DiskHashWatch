using System.ComponentModel;

namespace DiskHashWatch;

public sealed partial class Catalog
{
    void InitializeIdentity() => Exec("""
        CREATE TABLE IF NOT EXISTS fileIdentity(
          path TEXT PRIMARY KEY, id TEXT NOT NULL, birth INTEGER NOT NULL, links INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS identity_lookup ON fileIdentity(id,birth);
        CREATE TABLE IF NOT EXISTS recycleEvidence(path TEXT PRIMARY KEY) WITHOUT ROWID;
        CREATE TRIGGER IF NOT EXISTS move_identity AFTER UPDATE OF path ON files WHEN OLD.path!=NEW.path BEGIN
          UPDATE fileIdentity SET path=NEW.path WHERE path=OLD.path;
          DELETE FROM recycleEvidence WHERE path=OLD.path;
        END;
        CREATE TRIGGER IF NOT EXISTS remove_identity AFTER DELETE ON files BEGIN
          DELETE FROM fileIdentity WHERE path=OLD.path;
          DELETE FROM recycleEvidence WHERE path=OLD.path;
        END;
        """);

    // The caller supplies guards only for a local NTFS volume. FILE_ID_INFO includes
    // the volume serial number. Reject a driver that returns a zero identifier.
    static bool ValidIdentity(string id, long birth, uint links) =>
        birth > 0 && links > 0 && id.Length == 48 && id.AsSpan(16).ContainsAnyExcept('0');

    internal bool KnownIdentity(string path, string id, long birth)
    {
        using var query = Cmd(db, "SELECT 1 FROM fileIdentity WHERE path=$p AND id=$i AND birth=$b",
            ("p", path), ("i", id), ("b", birth));
        return query.ExecuteScalar() != null;
    }

    static bool ConfirmAbsent(string absolutePath)
    {
        try { File.GetAttributes(absolutePath); }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return false;
    }

    bool TryMoveIdentity(string target, string id, long birth, long due, long? generation)
    {
        if (monitoredRoot == null) return false;
        string source;
        using (var query = Cmd(db, """
            SELECT g.path,g.links FROM fileIdentity g JOIN files f ON f.path=g.path
            WHERE g.id=$id AND g.birth=$birth AND f.hash IS NOT NULL LIMIT 2
            """, ("id", id), ("birth", birth)))
        using (var rows = query.ExecuteReader())
        {
            if (!rows.Read() || rows.GetInt64(1) != 1) return false;
            source = rows.GetString(0);
            if (source == target || rows.Read()) return false;
        }
        using var eligible = Cmd(db, """
            SELECT 1 FROM files f WHERE f.path=$p AND f.hash IS NULL AND ($g IS NULL OR f.gen=$g)
            AND NOT EXISTS(SELECT 1 FROM pendingCopies c WHERE c.path=f.path)
            AND NOT EXISTS(SELECT 1 FROM relinkRequests r WHERE r.target=f.path OR r.source=$old)
            """, ("p", target), ("g", generation), ("old", source));
        if (eligible.ExecuteScalar() == null) return false;
        // Re-open the destination at the moment we transfer the baseline. A directory
        // entry observed early in a large inventory could now name another file.
        string absolute = Path.Combine(monitoredRoot, target);
        string original = Path.Combine(monitoredRoot, source);
        bool missing = ConfirmAbsent(original);
        try
        {
            using var handle = File.OpenHandle(absolute, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            string volume = Native.VolumeId(monitoredRoot);
            if (monitoredVolume != null && !volume.Equals(monitoredVolume, StringComparison.OrdinalIgnoreCase))
                return false;
            Native.CheckLocation(handle, absolute, volume);
            if (Native.Stamp(handle).Id != id || Native.IdentityGuard(handle) != (birth, 1u)) return false;
            if (!missing)
            {
                // A rotation can leave two files: the verified object at a new path
                // and a replacement at the original one. Preserve BOTH expectations.
                using var replacement = Native.OpenMetadata(original);
                Native.CheckLocation(replacement, original, volume);
                if (Native.FileId(replacement) is not { } replacementId || replacementId == id) return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or System.Security.SecurityException)
        { return false; }
        if (missing)
        {
            Exec("DELETE FROM files WHERE path=$p AND hash IS NULL", ("p", target));
            Rename(source, target, due, "rename-id");
        }
        else
        {
            Exec("""
                UPDATE files SET hash=(SELECT hash FROM files WHERE path=$old),
                  bytes=(SELECT bytes FROM files WHERE path=$old),state='reference',due=$due,gen=gen+1
                WHERE path=$new AND hash IS NULL;
                INSERT INTO history(time,path,action,oldhash,newhash)
                  SELECT $t,$old,'rotation-id',hash,$new FROM files WHERE path=$old
                """, ("old", source), ("new", target), ("due", due), ("t", Paths.Now));
        }
        return true;
    }

    void ReconcileInventoryIdentity(long due)
    {
        // Attach identity evidence only while the observed file and its verified stamp agree.
        Exec("""
            INSERT OR IGNORE INTO fileIdentity(path,id,birth,links)
            SELECT i.path,i.id,i.birth,i.links FROM inventorySeen i
              JOIN observations o ON o.path=i.path AND o.id=i.id AND o.changed=i.changed AND o.size=i.size
              WHERE i.birth>0 AND i.links>0 AND length(i.id)=48 AND trim(substr(i.id,17),'0')!=''
            """);
        using var query = Cmd(db, """
            SELECT DISTINCT i.path,i.id,i.birth FROM inventorySeen i JOIN fileIdentity g
              ON i.id=g.id AND i.birth=g.birth AND i.path!=g.path
              JOIN files f ON f.path=i.path
              WHERE i.links=1 AND g.links=1 AND f.hash IS NULL AND i.path>$after
              ORDER BY i.path LIMIT 128
            """, ("after", ""));
        while (true)
        {
            var page = new List<(string Path, string Id, long Birth)>();
            using (var rows = query.ExecuteReader())
                while (rows.Read()) page.Add((rows.GetString(0), rows.GetString(1), rows.GetInt64(2)));
            foreach (var candidate in page)
                TryMoveIdentity(candidate.Path, candidate.Id, candidate.Birth, due, null);
            if (page.Count < 128) return;
            query.Parameters["$after"].Value = page[^1].Path;
        }
    }

    internal Work MatchMovedFile(Work target, string id, (long Birth, uint Links) identity)
    {
        if (target.Hash != null || identity.Links != 1 || !ValidIdentity(id, identity.Birth, identity.Links)) return target;
        using var tx = Batch();
        if (!TryMoveIdentity(target.Path, id, identity.Birth, 0, target.Generation)) return target;
        using var query = Cmd(db, """
            SELECT f.hash,f.approved,f.gen,COALESCE(j.round,0) FROM files f LEFT JOIN jobs j ON j.path=f.path
            WHERE f.path=$p
            """, ("p", target.Path));
        using (var row = query.ExecuteReader())
        {
            if (!row.Read() || row.IsDBNull(0)) throw new InvalidDataException("Missing moved baseline");
            target = target with { Hash = row.GetString(0), Approved = row.IsDBNull(1) ? null : row.GetString(1),
                Generation = row.GetInt64(2), Round = row.GetInt64(3) };
        }
        tx.Commit();
        return target;
    }

    // Called in the event batch transaction so paired Remove/Add notifications
    // can redirect active verification jobs before their old names report missing.
    internal void MatchCreatedFile(string path, long due)
    {
        if (monitoredRoot == null) return;
        path = MatchObservedPath(path);
        using var unverified = Cmd(db, "SELECT 1 FROM files WHERE path=$p AND hash IS NULL", ("p", path));
        if (unverified.ExecuteScalar() == null) return;
        string absolute = Path.Combine(monitoredRoot, path);
        try
        {
            using var handle = File.OpenHandle(absolute, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var id = Native.Stamp(handle).Id;
            if (Native.IdentityGuard(handle) is { Links: 1 } guard && ValidIdentity(id, guard.Birth, guard.Links))
                TryMoveIdentity(path, id, guard.Birth, due, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or System.Security.SecurityException)
        { /* A content read after the quiet interval gets another chance. */ }
    }

    internal void RememberRecycled(string path)
    {
        Exec("INSERT OR IGNORE INTO recycleEvidence SELECT path FROM files WHERE path=$p AND hash IS NOT NULL",
            ("p", MatchObservedPath(path)));
        foreach (var prefix in SubtreePrefixes(path))
            Exec("INSERT OR IGNORE INTO recycleEvidence SELECT path FROM files WHERE path>=$lo AND path<$hi AND hash IS NOT NULL",
                ("lo", prefix + "\\"), ("hi", prefix + "]"));
    }

    internal string MissingDetail(string path, string fallback)
    {
        using var q = Cmd(db, "SELECT 1 FROM recycleEvidence WHERE path=$p", ("p", path));
        return q.ExecuteScalar() != null ? "已观察到该路径移入 Windows 回收站" : fallback;
    }
}

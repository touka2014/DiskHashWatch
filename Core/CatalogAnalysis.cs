namespace DiskHashWatch;

public sealed record ChangeFacts(long Appended = 0, string? Shape = null, int? Added = null, int? Removed = null,
    int WriteReason = 0, long WriteTime = 0, int SameRounds = 0, long? SizeDelta = null);

public sealed partial class Catalog
{
    void InitializeAnalysis() => Exec("""
        CREATE TABLE IF NOT EXISTS jsonProfiles(
          path TEXT PRIMARY KEY, hash TEXT NOT NULL, kind TEXT NOT NULL, entries BLOB NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS contentChanges(
          path TEXT PRIMARY KEY, hash TEXT NOT NULL, actual TEXT NOT NULL, size INTEGER NOT NULL,
          appended INTEGER NOT NULL, shape TEXT, added INTEGER, removed INTEGER
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS writeSignals(
          path TEXT PRIMARY KEY, hash TEXT NOT NULL, id TEXT NOT NULL, time INTEGER NOT NULL, reason INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TRIGGER IF NOT EXISTS discard_analysis AFTER DELETE ON files BEGIN
          DELETE FROM jsonProfiles WHERE path=OLD.path;
          DELETE FROM contentChanges WHERE path=OLD.path;
          DELETE FROM writeSignals WHERE path=OLD.path;
        END;
        CREATE TRIGGER IF NOT EXISTS reset_analysis AFTER UPDATE OF path,hash ON files
        WHEN OLD.path!=NEW.path OR (OLD.hash IS NOT NULL AND OLD.hash IS NOT NEW.hash) BEGIN
          DELETE FROM jsonProfiles WHERE path=OLD.path;
          DELETE FROM contentChanges WHERE path=OLD.path;
          DELETE FROM writeSignals WHERE path=OLD.path;
        END;
        """);

    void RecordWrite(string path, string id, long time, uint reason) => Exec("""
        INSERT INTO writeSignals(path,hash,id,time,reason)
        SELECT f.path,f.hash,$id,$t,$reason FROM files f LEFT JOIN observations o ON o.path=f.path
        WHERE f.path=$p AND f.hash IS NOT NULL AND (o.id IS NULL OR o.id=$id)
          AND (f.state='changed' OR f.seen<=$t)
        ON CONFLICT(path) DO UPDATE SET hash=excluded.hash,id=excluded.id,time=excluded.time,reason=excluded.reason
        WHERE excluded.time>=writeSignals.time
        """, ("p", path), ("id", id), ("t", time), ("reason", (long)reason));

    void SaveAnalysis(Work work, string state, string? digest, long size, ContentSample? sample)
    {
        if (digest == null || state is not ("ok" or "changed")) return;
        if (sample?.Digest != digest) sample = null;
        var profile = sample?.Profile;
        if (state == "ok")
        {
            if (work.Hash != null)
                Exec("DELETE FROM contentChanges WHERE path=$p; DELETE FROM writeSignals WHERE path=$p", ("p", work.Path));
            if (profile != null)
                Exec("""
                    INSERT INTO jsonProfiles VALUES($p,$h,$k,$v)
                    ON CONFLICT(path) DO UPDATE SET hash=excluded.hash,kind=excluded.kind,entries=excluded.entries
                    WHERE jsonProfiles.hash!=excluded.hash
                    """, ("p", work.Path), ("h", digest), ("k", profile.Kind), ("v", profile.Entries));
            return;
        }
        if (work.Hash == null) return;
        int? added = null, removed = null;
        if (profile != null)
        {
            using var q = Cmd(db, "SELECT kind,entries FROM jsonProfiles WHERE path=$p AND hash=$h",
                ("p", work.Path), ("h", work.Hash));
            using var r = q.ExecuteReader();
            if (r.Read()) (added, removed) = profile.Compare(r.GetString(0), (byte[])r[1]);
        }
        long appended = sample?.Prefix == work.Hash ? size - work.BaselineBytes : 0;
        Exec("""
            INSERT OR REPLACE INTO contentChanges VALUES($p,$h,$a,$b,$append,$shape,$plus,$minus)
            """, ("p", work.Path), ("h", work.Hash), ("a", digest), ("b", size), ("append", appended),
            ("shape", profile?.Kind), ("plus", added), ("minus", removed));
    }

    // Load only for the frozen preview, never on each dashboard refresh.
    public Dictionary<string, ChangeFacts> Analyze(IEnumerable<Finding> rows)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction(deferred: true);
        using var details = Cmd(c, """
            SELECT x.appended,x.shape,x.added,x.removed,w.reason,w.time,
              CASE WHEN f.bytes>0 THEN COALESCE(x.size,o.size)-f.bytes END
            FROM files f LEFT JOIN contentChanges x ON x.path=f.path AND x.hash=f.hash AND x.actual=f.actual
            LEFT JOIN observations o ON o.path=f.path
            LEFT JOIN writeSignals w ON w.path=f.path AND w.hash=f.hash AND w.time<=f.seen
              AND (o.id IS NULL OR w.id=o.id)
            WHERE f.path=$p AND f.hash=$h AND f.actual=$a AND f.state='changed' AND f.gen=$g AND f.seen=$s
            """, ("p", ""), ("h", ""), ("a", ""), ("g", 0L), ("s", 0L));
        using var rounds = Cmd(c, """
            SELECT EXISTS(SELECT 1 FROM exceptions e WHERE e.round=r.id AND e.path=$p
              AND e.state='changed' AND e.expected=$h AND e.actual=$a)
            FROM rounds r WHERE ended>0 ORDER BY r.id DESC LIMIT 20
            """, ("p", ""), ("h", ""), ("a", ""));
        var result = new Dictionary<string, ChangeFacts>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!row.CanApprove) continue;
            details.Parameters["$p"].Value = rounds.Parameters["$p"].Value = row.Path;
            details.Parameters["$h"].Value = rounds.Parameters["$h"].Value = row.Expected!;
            details.Parameters["$a"].Value = rounds.Parameters["$a"].Value = row.Actual!;
            details.Parameters["$g"].Value = row.Generation;
            details.Parameters["$s"].Value = row.Seen;
            using var r = details.ExecuteReader();
            if (!r.Read()) continue;
            using var history = rounds.ExecuteReader();
            int count = 0;
            while (history.Read() && history.GetBoolean(0)) count++;
            result.Add(row.Path, new(r.IsDBNull(0) ? 0 : r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1),
                r.IsDBNull(2) ? null : r.GetInt32(2), r.IsDBNull(3) ? null : r.GetInt32(3),
                r.IsDBNull(4) ? 0 : r.GetInt32(4), r.IsDBNull(5) ? 0 : r.GetInt64(5), count,
                r.IsDBNull(6) ? null : r.GetInt64(6)));
        }
        return result;
    }
}

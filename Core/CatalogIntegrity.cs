namespace DiskHashWatch;

public sealed partial class Catalog
{
    readonly ReviewMode? policy;
    bool ContentPolicy => policy is ReviewMode.Standard or ReviewMode.Strict;
    internal const string AppendNote = "仅追加日志内容";
    internal static bool IsLog(string path) => path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".log", StringComparison.OrdinalIgnoreCase);

    // Preserve the raw state, counters and round audit. A read failure or disappearance
    // must not erase an unresolved mismatch. Only a verified read can resolve it.
    void InitializeIntegrity()
    {
        using var tx = db.BeginTransaction();
        Exec("""
            CREATE TABLE IF NOT EXISTS contentRisks(path TEXT PRIMARY KEY,hash TEXT NOT NULL,actual TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS deliveredNotice(id INTEGER PRIMARY KEY,revision INTEGER NOT NULL);
            INSERT OR IGNORE INTO deliveredNotice VALUES(1,-1);
            CREATE TABLE IF NOT EXISTS integrityNotice(id INTEGER PRIMARY KEY,revision INTEGER NOT NULL);
            INSERT OR IGNORE INTO integrityNotice VALUES(1,0);
            CREATE TRIGGER IF NOT EXISTS notice_new AFTER INSERT ON contentRisks BEGIN
              UPDATE integrityNotice SET revision=revision+1 WHERE id=1;
            END;
            CREATE TRIGGER IF NOT EXISTS notice_different AFTER UPDATE OF actual,hash ON contentRisks
              WHEN OLD.actual IS NOT NEW.actual OR OLD.hash IS NOT NEW.hash BEGIN
              UPDATE integrityNotice SET revision=revision+1 WHERE id=1;
            END;
            CREATE TRIGGER IF NOT EXISTS clear_risk AFTER UPDATE OF state,hash,path ON files BEGIN
              DELETE FROM contentRisks WHERE path=OLD.path AND
                (NEW.hash IS NOT OLD.hash OR NEW.state IN ('ok','removed'));
              UPDATE contentRisks SET path=NEW.path WHERE OLD.path!=NEW.path AND path=OLD.path;
            END;
            CREATE TRIGGER IF NOT EXISTS drop_risk AFTER DELETE ON files BEGIN
              DELETE FROM contentRisks WHERE path=OLD.path;
            END;
            CREATE INDEX IF NOT EXISTS integrity_files ON files(state) WHERE state IN ('changed','error','unstable');
            INSERT OR IGNORE INTO contentRisks
              SELECT f.path,f.hash,f.actual FROM files f
              WHERE f.state IN ('changed','error','unstable') AND f.state='changed'
                AND f.hash IS NOT NULL AND f.actual IS NOT NULL AND NOT (
                  (lower(substr(f.path,-4))='.log' OR lower(substr(f.path,-6))='.jsonl')
                  AND EXISTS(SELECT 1 FROM contentChanges x
                    WHERE x.path=f.path AND x.hash=f.hash AND x.actual=f.actual AND x.appended>0));
            """);
        tx.Commit();
    }

    void TrackDifference(Work w, string digest, bool append)
    {
        if (append)
            Exec("DELETE FROM contentRisks WHERE path=$p", ("p", w.Path));
        else
            Exec("""
                INSERT INTO contentRisks VALUES($p,$h,$a)
                ON CONFLICT(path) DO UPDATE SET hash=excluded.hash,actual=excluded.actual
                WHERE hash!=excluded.hash OR actual!=excluded.actual
                """, ("p", w.Path), ("h", w.Hash), ("a", digest));
    }

    // This cursor is separate from the raw alert counter checked by the updater.
    public (long Faults, long Revision) PendingNotice()
    {
        if (!ContentPolicy) return ReadAlerts();
        using var c = Connect();
        using var q = Cmd(c, """
            SELECT CASE WHEN n.revision>d.revision THEN (SELECT count(*) FROM contentRisks) ELSE 0 END,n.revision
            FROM integrityNotice n JOIN deliveredNotice d ON d.id=n.id WHERE n.id=1
            """);
        using var r = q.ExecuteReader();
        if (!r.Read()) throw new InvalidDataException("Missing delivery state.");
        return (r.GetInt64(0), r.GetInt64(1));
    }

    public void MarkDelivered(long revision)
    {
        if (!ContentPolicy) return;
        using var c = Connect();
        Write(c, "UPDATE deliveredNotice SET revision=$r WHERE id=1 AND revision<$r", ("r", revision));
    }

    internal bool AlreadyConfirmed(Work w, string digest, out string detail)
    {
        using var q = Cmd(db, """
            SELECT detail FROM files WHERE path=$p AND state='changed' AND hash=$h AND actual=$a
            """, ("p", w.Path), ("h", w.Hash), ("a", digest));
        detail = q.ExecuteScalar() as string ?? "";
        return detail is RepeatedMismatch or SuspectedDamage;
    }

    internal const string RepeatedMismatch = "两次稳定读取均与基准不符，请核对可信副本";
    internal const string SuspectedDamage = "两次读取均不符，文件标识、大小和变更时间未变，疑似损坏";

    internal bool SameObservation(Work w, (long Change, long Size, string Id) stamp)
    {
        if (stamp.Change <= 0 || stamp.Id.Length == 0) return false;
        using var q = Cmd(db, """
            SELECT 1 FROM observations o JOIN files f ON o.path=f.path
            WHERE o.path=$p AND f.hash=$h AND f.state='ok' AND f.actual=f.hash
              AND o.changed=$t AND o.size=$b AND o.id=$id
              AND NOT EXISTS(SELECT 1 FROM writeSignals WHERE path=o.path AND hash=f.hash)
              AND NOT EXISTS(SELECT 1 FROM meta WHERE k='watchGap' AND v='1')
            """, ("p", w.Path), ("h", w.Hash), ("t", stamp.Change), ("b", stamp.Size), ("id", stamp.Id));
        return q.ExecuteScalar() != null;
    }

    const string IntegritySummary = """
        SELECT files,bytes,(SELECT count(*) FROM files WHERE due IS NOT NULL),
        (SELECT count(*) FROM contentRisks),
        CASE WHEN $strict THEN (SELECT count(*) FROM files WHERE state='missing') ELSE 0 END,
        (SELECT count(*) FROM files WHERE state IN ('changed','error','unstable') AND state!='changed'),
        (SELECT count(*) FROM files f WHERE state IN ('changed','error','unstable') AND state='changed'
          AND NOT EXISTS(SELECT 1 FROM contentRisks k WHERE k.path=f.path))
        FROM metrics
        """;
    const string IntegrityRows = "(f.state IN ('changed','error','unstable') OR f.path IN (SELECT path FROM contentRisks))";
    string ReportJoin => ContentPolicy ? "LEFT JOIN contentRisks k ON k.path=f.path" : "";
    string FileDetail => ContentPolicy
        ? $"CASE WHEN f.state='changed' AND k.path IS NULL THEN '{AppendNote}' ELSE f.detail END"
        : "f.detail";
    string ReportColumns => ContentPolicy ? $"""
        CASE WHEN k.path IS NOT NULL AND f.state!='changed' THEN 'unresolved' ELSE f.state END,
        CASE WHEN k.path IS NOT NULL AND f.state!='changed' THEN '上次检测到内容不符，尚未重新验证'
             ELSE {FileDetail} END,
        f.hash,COALESCE(k.actual,f.actual)
        """ : "f.state,f.detail,f.hash,f.actual";
    string RoundFilter => policy == ReviewMode.Standard
        ? "AND state!='missing' AND NOT (state='deferred' AND detail IN ('已记录路径变动，未读取文件','已在新位置核对原基准','用户已确认移除，文件返回时将与原基准复核'))"
        : "";
}

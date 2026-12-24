using System.ComponentModel;
using Microsoft.Data.Sqlite;

namespace DiskHashWatch;

public sealed partial class Catalog
{
    const string StaleFinding = "记录已变化，请刷新后重试";
    const string RelinkPending = "等待复核新位置的内容";
    const string RelinkFailed = "新位置未通过复核，已保留原路径和基准";
    const string RemovedDetail = "用户已确认移除，文件返回时将与原基准复核";
    const string MoveActions = "('rename','rename-id','rotation-id','relink','journal-relink','identity-relink')";
    const string PathActions = "('rename','rename-id','rotation-id','relink','journal-relink','identity-relink','confirm-removal','undo-removal','exclude','resume','returned','absent','recycled')";

    // A pathname can be reused. Include outbound moves as well as inbound ones
    // and label the result explicitly as the history of this pathname.
    static string LastPathEvent(string row) => $"""
        max(
          COALESCE((SELECT id FROM history WHERE path={row}.path AND action IN {PathActions} ORDER BY id DESC LIMIT 1),0),
          COALESCE((SELECT id FROM history WHERE newhash={row}.path AND action IN {MoveActions} ORDER BY id DESC LIMIT 1),0))
        """;

    void InitializeResolutions() => Exec($"""
        CREATE INDEX IF NOT EXISTS review_source ON history(path,id) WHERE action IN {PathActions};
        CREATE INDEX IF NOT EXISTS review_target ON history(newhash,id) WHERE action IN {MoveActions};
        CREATE TABLE IF NOT EXISTS relinkRequests(
          source TEXT PRIMARY KEY, target TEXT NOT NULL UNIQUE, hash TEXT NOT NULL,
          generation INTEGER NOT NULL, volume TEXT NOT NULL, id TEXT) WITHOUT ROWID;
        CREATE TRIGGER IF NOT EXISTS retired_metrics AFTER UPDATE OF state,bytes,hash ON files
          WHEN OLD.state='removed' OR NEW.state='removed' BEGIN
            UPDATE metrics SET files=files+(OLD.state='removed' AND OLD.hash IS NOT NULL)
                                          -(NEW.state='removed' AND NEW.hash IS NOT NULL),
              bytes=bytes+(OLD.state='removed')*OLD.bytes-(NEW.state='removed')*NEW.bytes;
          END;
        CREATE TRIGGER IF NOT EXISTS deleted_baseline_metrics AFTER DELETE ON files
          WHEN OLD.state!='removed' AND OLD.hash IS NOT NULL BEGIN
            UPDATE metrics SET files=files-1,bytes=bytes-OLD.bytes;
          END;
        CREATE TRIGGER IF NOT EXISTS restored_baseline AFTER UPDATE OF state ON files
          WHEN OLD.state IN ('removed','missing') AND NEW.state IN ('ok','changed') BEGIN
            INSERT INTO history(time,path,action,oldhash,newhash)
              SELECT NEW.seen,NEW.path,'returned',OLD.hash,NEW.actual
              WHERE NOT EXISTS(SELECT 1 FROM history WHERE id={LastPathEvent("NEW")}
                  AND action IN {MoveActions} AND time>=OLD.seen);
          END;
        CREATE TRIGGER IF NOT EXISTS missing_path_event AFTER UPDATE OF state ON files
          WHEN NEW.state='missing' AND OLD.state!='missing' BEGIN
            INSERT INTO history(time,path,action,oldhash)
              VALUES(NEW.seen,NEW.path,CASE WHEN NEW.detail='已观察到该路径移入 Windows 回收站'
                  THEN 'recycled' ELSE 'absent' END,NEW.hash);
          END;
        CREATE TRIGGER IF NOT EXISTS cancel_resolved_request AFTER UPDATE OF state ON files
          WHEN OLD.state='missing' AND NEW.state!='missing' BEGIN
            DELETE FROM relinkRequests WHERE source=OLD.path;
          END;
        CREATE TRIGGER IF NOT EXISTS cancel_renamed_request AFTER UPDATE OF path ON files
          WHEN NEW.path!=OLD.path BEGIN
            UPDATE files SET detail='新位置未通过复核，已保留原路径和基准'
              WHERE state='missing' AND path IN (SELECT source FROM relinkRequests WHERE target=OLD.path);
            DELETE FROM relinkRequests WHERE source=OLD.path OR target=OLD.path;
          END;
        CREATE TRIGGER IF NOT EXISTS cancel_vanished_request AFTER DELETE ON files BEGIN
          UPDATE files SET detail='新位置未通过复核，已保留原路径和基准'
            WHERE state='missing' AND path IN (SELECT source FROM relinkRequests WHERE target=OLD.path);
          DELETE FROM relinkRequests WHERE source=OLD.path OR target=OLD.path;
        END;
        """);

    static void Write(SqliteConnection connection, string sql, params (string, object?)[] values)
    {
        using var command = Cmd(connection, sql, values);
        command.ExecuteNonQuery();
    }

    string ResolutionPath(string relative)
    {
        if (monitoredRoot == null || string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)
            || relative.Split('\\', '/').Any(p => p is "" or "." or ".." || p.EndsWith('.') || p.EndsWith(' ')
                || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new IOException("请选择监控目录内的普通文件");
        string full = Path.GetFullPath(relative, monitoredRoot);
        if (!Paths.Inside(monitoredRoot, full) || Paths.Ignored(Path.GetRelativePath(monitoredRoot, full), monitoredRoot, FileSystem))
            throw new IOException("请选择监控目录内的普通文件");
        return full;
    }

    // File.Exists returns false for access failures. Only explicit NTFS/Win32
    // not-found results on the connected, expected volume qualify as absence.
    bool ConfirmAbsent(string path, string volume)
    {
        string full = ResolutionPath(path);
        if (!Directory.Exists(monitoredRoot) || !Native.VolumeId(monitoredRoot!).Equals(volume, StringComparison.OrdinalIgnoreCase))
            throw new IOException("等待原监控卷重新连接");
        try { _ = File.GetAttributes(full); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return Directory.Exists(monitoredRoot) && Native.VolumeId(monitoredRoot!).Equals(volume, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    void RequireCurrentMissing(SqliteConnection connection, Finding source, string volume)
    {
        if (monitoredVolume != null && !monitoredVolume.Equals(volume, StringComparison.OrdinalIgnoreCase))
            throw new IOException(StaleFinding);
        if (source.State != "missing" || source.Expected == null || !ConfirmAbsent(source.Path, volume))
            throw new IOException(StaleFinding);
        using var current = Cmd(connection, """
            SELECT 1 FROM files WHERE path=$p AND hash=$h AND state='missing' AND due IS NULL
            AND gen=$g AND seen=$t
            """, ("p", source.Path), ("h", source.Expected), ("g", source.Generation), ("t", source.Seen));
        if (current.ExecuteScalar() == null) throw new IOException(StaleFinding);
    }

    // Preserve the coverage of a round already in progress: an item retired
    // before the worker got to it is deferred, never counted as a passing read.
    static void SettleOldJob(SqliteConnection connection, string source, string reason)
    {
        using var job = Cmd(connection, "SELECT round FROM jobs WHERE path=$p LIMIT 1", ("p", source));
        if (job.ExecuteScalar() is not long round) return;
        Write(connection, """
            INSERT INTO exceptions(round,path,state,detail,expected,actual)
              SELECT $r,path,'deferred',$d,hash,NULL FROM files WHERE path=$p;
            DELETE FROM jobs WHERE round=$r AND path=$p;
            UPDATE rounds SET deferred=deferred+1,
              ended=CASE WHEN done+deferred+1=total THEN $t ELSE ended END WHERE id=$r;
            """, ("r", round), ("d", reason), ("p", source), ("t", Paths.Now));
    }

    public void ConfirmRemoval(Finding source, string expectedVolume) =>
        ConfirmRemovals([source], expectedVolume);

    void ConfirmOne(SqliteConnection connection, Finding source, string expectedVolume)
    {
        RequireCurrentMissing(connection, source, expectedVolume);
        using var pending = Cmd(connection, "SELECT 1 FROM relinkRequests WHERE source=$p OR target=$p", ("p", source.Path));
        if (pending.ExecuteScalar() != null) throw new IOException(StaleFinding);
        SettleOldJob(connection, source.Path, RemovedDetail);
        Write(connection, """
            UPDATE files SET state='removed',detail=$d,due=NULL,approved=NULL,gen=gen+1 WHERE path=$p;
            INSERT INTO history(time,path,action,oldhash) VALUES($t,$p,'confirm-removal',$h);
            """, ("p", source.Path), ("d", RemovedDetail), ("t", Paths.Now), ("h", source.Expected));
    }

    public void QueueRelink(Finding source, string targetRelativePath, string expectedVolume,
        bool journalConfirmed = false, string? requiredFileId = null)
    {
        if (journalConfirmed && string.IsNullOrEmpty(requiredFileId))
            throw new ArgumentException("A journal-confirmed move requires its file ID.", nameof(requiredFileId));
        string full = ResolutionPath(targetRelativePath);
        var attrs = File.GetAttributes(full);
        if ((attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("请选择监控目录内的普通文件");
        using (var handle = File.OpenHandle(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Native.CheckLocation(handle, full, expectedVolume);
        }
        using var connection = Connect();
        using var tx = connection.BeginTransaction();
        CheckReviewRoot(connection, expectedVolume);
        RequireCurrentMissing(connection, source, expectedVolume);
        var names = new PathSpelling(monitoredRoot!);
        string target = MatchObservedPath(connection, names.OnDiskSpelling(Path.GetRelativePath(monitoredRoot!, full)));
        if (names.Compare(source.Path, target) != false) throw new IOException(StaleFinding);
        if (source.Candidate != null && target == source.Candidate && !journalConfirmed)
        {
            using var matching = Cmd(connection, """
                SELECT a.id FROM fileIdentity a JOIN fileIdentity b ON b.id=a.id AND b.birth=a.birth
                  JOIN files f ON f.path=b.path AND f.state='ok' AND f.due IS NULL
                WHERE a.path=$old AND b.path=$new AND a.links=1 AND b.links=1 AND f.hash=$hash AND f.actual=f.hash
                """, ("old", source.Path), ("new", target), ("hash", source.Expected));
            requiredFileId = "identity:" + (matching.ExecuteScalar() as string ?? throw new IOException(StaleFinding));
        }
        using var existing = Cmd(connection, "SELECT hash FROM files WHERE path=$p", ("p", target));
        using var excluded = Cmd(connection, "SELECT 1 FROM files WHERE path=$p AND state='excluded'", ("p", target));
        if (excluded.ExecuteScalar() != null) throw new IOException(StaleFinding);
        if (existing.ExecuteScalar() is string targetHash && targetHash != source.Expected)
            throw new IOException("所选位置已有不同的基准");
        using var assigned = Cmd(connection, "SELECT source FROM relinkRequests WHERE target=$p", ("p", target));
        if (assigned.ExecuteScalar() is string other && other != source.Path)
            throw new IOException("所选位置已在复核另一条记录");
        using var pending = Cmd(connection, "SELECT target FROM relinkRequests WHERE source=$p", ("p", source.Path));
        if (pending.ExecuteScalar() is string previous && (previous == target || journalConfirmed))
            return;
        Write(connection, """
            INSERT OR REPLACE INTO relinkRequests(source,target,hash,generation,volume,id) VALUES($p,$target,$h,$g,$v,$id);
            INSERT INTO files(path,pathFold,due) VALUES($target,dhw_fold($target),$due)
              ON CONFLICT(path) DO UPDATE SET due=max(COALESCE(due,0),$due),gen=gen+1;
            UPDATE files SET detail=$d WHERE path=$p;
            """, ("p", source.Path), ("h", source.Expected), ("g", source.Generation), ("v", expectedVolume),
            ("id", requiredFileId), ("target", target), ("due", Paths.Now + settleSeconds), ("d", RelinkPending));
        tx.Commit();
    }

    // Called inside the transaction that records the candidate's fresh read.
    // In particular a digest cached by an older version cannot commit a move.
    void CompleteRelink(string target, string state, string? actual, (long Change, long Size, string Id)? verifiedStamp)
    {
        string source, expected, volume;
        string? requiredId;
        long generation;
        using (var query = Cmd(db, "SELECT source,hash,generation,volume,id FROM relinkRequests WHERE target=$p", ("p", target)))
        using (var row = query.ExecuteReader())
        {
            if (!row.Read()) return;
            (source, expected, generation, volume, requiredId) = (row.GetString(0), row.GetString(1), row.GetInt64(2),
                row.GetString(3), row.IsDBNull(4) ? null : row.GetString(4));
        }
        // A sharing violation or a retryable disk error gets another normal idle-time read.
        if (state is "unstable" or "error") return;
        Exec("DELETE FROM relinkRequests WHERE target=$p", ("p", target));
        using var current = Cmd(db, """
            SELECT 1 FROM files WHERE path=$p AND state='missing' AND hash=$h AND gen=$g AND due IS NULL
            """, ("p", source), ("h", expected), ("g", generation));
        bool byIdentity = requiredId?.StartsWith("identity:", StringComparison.Ordinal) == true;
        if (byIdentity) requiredId = requiredId![9..];
        bool matches = state == "ok" && actual == expected && verifiedStamp.HasValue
            && (requiredId == null || verifiedStamp.Value.Id == requiredId)
            && current.ExecuteScalar() != null;
        if (matches)
        {
            try
            {
                // The catalog writer may have waited for another SQLite writer
                // after the data read. Check that the selected name still refers
                // to the very object and version whose bytes were verified.
                string full = ResolutionPath(target);
                using var probe = File.OpenHandle(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                Native.CheckLocation(probe, full, volume);
                matches = Native.Stamp(probe) == verifiedStamp && ConfirmAbsent(source, volume);
                if (matches && byIdentity)
                {
                    using var birth = Cmd(db, "SELECT birth FROM fileIdentity WHERE path=$p AND id=$id AND links=1",
                        ("p", source), ("id", requiredId));
                    matches = birth.ExecuteScalar() is long created && Native.IdentityGuard(probe) == (created, 1u);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
            { matches = false; }
        }
        if (!matches)
        {
            Exec("UPDATE files SET detail=$d WHERE path=$p AND state='missing'", ("d", RelinkFailed), ("p", source));
            return;
        }
        SettleOldJob(db, source, "已在新位置核对原基准");
        Exec("""
            INSERT OR REPLACE INTO renameOrigins(path,hash,bytes,until)
              SELECT path,hash,bytes,$t+60 FROM files WHERE path=$p;
            INSERT INTO history(time,path,action,oldhash,newhash) VALUES($t,$p,$action,$hash,$target);
            DELETE FROM files WHERE path=$p;
            """, ("t", Paths.Now), ("p", source), ("action", byIdentity ? "identity-relink" : requiredId == null ? "relink" : "journal-relink"),
            ("hash", expected), ("target", target));
    }
}

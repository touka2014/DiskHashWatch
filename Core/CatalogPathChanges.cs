namespace DiskHashWatch;

public sealed partial class Catalog
{
    // Keep raw missing states, manifest entries and the updater's counters intact.
    // Each open catalog chooses a view. Switching policy never retires a digest.
    readonly bool separateChanges;
    const string IsChange = "EXISTS(SELECT 1 FROM pathChanges pc WHERE pc.path=f.path)";
    string ActiveIssues => ContentPolicy ? IntegrityRows : "f.state IN " + FaultStates + (separateChanges ? " AND NOT " + IsChange : "");

    void InitializePathChanges()
    {
        using var tx = db.BeginTransaction();
        Exec($"""
            CREATE TABLE IF NOT EXISTS pathChanges(path TEXT PRIMARY KEY) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS attention(id INTEGER PRIMARY KEY, revision INTEGER NOT NULL);
            INSERT OR IGNORE INTO attention SELECT id,revision FROM alert_state WHERE id=1;

            -- Classify only the first verified absence after a successful hash.
            -- The writer has already checked the online volume and attached root.
            CREATE TRIGGER IF NOT EXISTS track_absence BEFORE UPDATE OF state ON files
            WHEN NEW.state='missing' AND OLD.state='ok' AND OLD.hash=OLD.actual AND NEW.hash=OLD.hash
              AND NOT EXISTS(SELECT 1 FROM meta WHERE k='watchGap' AND v='1')
              AND NOT EXISTS(SELECT 1 FROM relinkRequests WHERE target=OLD.path)
              AND EXISTS(SELECT 1 FROM removalSignals e WHERE e.path=OLD.path AND e.current=1
                AND e.hash=OLD.hash AND e.time>=OLD.seen AND e.kind IN ('delete','rename','watch','recycled')
                AND (e.fileId IS NULL OR EXISTS(SELECT 1 FROM fileIdentity i
                    WHERE i.path=e.path AND i.id=e.fileId)))
            BEGIN
              INSERT OR IGNORE INTO pathChanges VALUES(OLD.path);
            END;

            CREATE TRIGGER IF NOT EXISTS clear_absence AFTER UPDATE OF state,path,hash ON files
            WHEN OLD.state='missing' AND
              (NEW.state!='missing' OR OLD.path!=NEW.path OR OLD.hash IS NOT NEW.hash)
            BEGIN
              DELETE FROM pathChanges WHERE path=OLD.path;
            END;
            CREATE TRIGGER IF NOT EXISTS forget_absence AFTER DELETE ON files WHEN OLD.state='missing'
            BEGIN
              DELETE FROM pathChanges WHERE path=OLD.path;
            END;

            -- A new path event must not reannounce a pre-existing mismatch.
            CREATE TRIGGER IF NOT EXISTS attention_insert AFTER INSERT ON files
            WHEN NEW.state IN {FaultStates} BEGIN
              UPDATE attention SET revision=revision+1 WHERE id=1;
            END;
            CREATE TRIGGER IF NOT EXISTS attention_update AFTER UPDATE OF state,path,actual ON files
            WHEN NEW.state IN {FaultStates}
              AND (NEW.state IS NOT OLD.state OR NEW.path IS NOT OLD.path OR NEW.actual IS NOT OLD.actual)
              AND (NEW.state!='missing' OR NOT EXISTS(SELECT 1 FROM pathChanges WHERE path=NEW.path))
            BEGIN
              UPDATE attention SET revision=revision+1 WHERE id=1;
            END;
            """);

        // Earlier catalogs did not record the preceding state. Only backfill
        // same-object journal evidence with a matching digest and observation.
        if (Meta("pathChanges.initialized") == null)
        {
            Exec("""
                INSERT OR IGNORE INTO pathChanges(path)
                SELECT f.path FROM files f WHERE f.state='missing' AND f.hash IS NOT NULL
                  AND NOT EXISTS(SELECT 1 FROM meta WHERE k='watchGap' AND v='1')
                  AND EXISTS(SELECT 1 FROM removalSignals e
                    JOIN fileIdentity i ON i.path=e.path AND i.id=e.fileId AND i.links=1
                    JOIN observations o ON o.path=i.path AND o.id=i.id
                    WHERE e.path=f.path AND e.hash=f.hash AND e.current=1
                      AND e.time>0 AND e.time<=f.seen AND e.kind IN ('delete','rename','recycled'));
                """);
            SetMeta("pathChanges.initialized", "1");
        }
        tx.Commit();
    }

    bool IsRecordedChange(string path)
    {
        if (!separateChanges) return false;
        using var check = Cmd(db, "SELECT 1 FROM pathChanges WHERE path=$p", ("p", path));
        return check.ExecuteScalar() != null;
    }
}

namespace DiskHashWatch;

public sealed partial class Catalog
{
    const string FaultStates = "('changed','missing','error','unstable')";

    // The count measures the current backlog. The revision identifies newly observed
    // issues even when another file recovers in the same polling interval.
    void InitializeAlerts()
    {
        using var tx = db.BeginTransaction();
        Exec($"""
            CREATE TABLE IF NOT EXISTS alert_state(
              id INTEGER PRIMARY KEY, faults INTEGER NOT NULL, revision INTEGER NOT NULL);
            INSERT OR IGNORE INTO alert_state(id,faults,revision) VALUES(1,0,0);
            CREATE TRIGGER IF NOT EXISTS alert_insert AFTER INSERT ON files
              WHEN NEW.state IN {FaultStates} BEGIN
                UPDATE alert_state SET faults=faults+1,revision=revision+1 WHERE id=1;
              END;
            CREATE TRIGGER IF NOT EXISTS alert_delete AFTER DELETE ON files
              WHEN OLD.state IN {FaultStates} BEGIN
                UPDATE alert_state SET faults=faults-1 WHERE id=1;
              END;
            CREATE TRIGGER IF NOT EXISTS alert_update AFTER UPDATE OF state,path,actual,detail ON files
              WHEN (NEW.state IN {FaultStates} OR OLD.state IN {FaultStates}) AND
                   (NEW.state IS NOT OLD.state OR NEW.path COLLATE BINARY IS NOT OLD.path OR
                    NEW.actual IS NOT OLD.actual OR NEW.detail IS NOT OLD.detail) BEGIN
                UPDATE alert_state SET faults=faults+(NEW.state IN {FaultStates})-(OLD.state IN {FaultStates}),
                       revision=revision+(NEW.state IN {FaultStates}) WHERE id=1;
              END;
            """);
        tx.Commit();
    }

    public (long Faults, long Revision) ReadAlerts()
    {
        using var connection = Connect();
        using var query = Cmd(connection, ContentPolicy
            ? "SELECT (SELECT count(*) FROM contentRisks),revision FROM integrityNotice WHERE id=1"
            : separateChanges
            ? "SELECT faults-(SELECT count(*) FROM pathChanges),(SELECT revision FROM attention WHERE id=1) FROM alert_state WHERE id=1"
            : "SELECT faults,revision FROM alert_state WHERE id=1");
        using var row = query.ExecuteReader();
        if (!row.Read())
            throw new InvalidDataException("Missing catalog alert counters.");
        return (row.GetInt64(0), row.GetInt64(1));
    }
}

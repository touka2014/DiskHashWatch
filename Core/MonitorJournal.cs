using System.ComponentModel;

namespace DiskHashWatch;

public sealed partial class MonitorEngine
{
    sealed class Replay(ulong id, string scope, long cursor, long end)
    {
        public readonly ulong Id = id;
        public readonly string Scope = scope;
        public long Cursor = cursor, End = end;
        public bool Wake;
        public long After;
        public long PollWithoutWatcher = Environment.TickCount64 + 300_000;
    }
    Replay? journal;
    string journalScanAtStart = "";
    long journalRetryAfter;
    bool journalRetryRequested;
    public string FileSystem => db.FileSystem;
    public bool JournalActive => journal != null;
    static bool JournalFailure(Exception e) => e is Win32Exception or IOException or InvalidDataException
        or UnauthorizedAccessException or System.Security.SecurityException;

    void AttachJournal()
    {
        journal = null;
        if (!stableIdentity) return;
        string? previous = db.Meta(Catalog.JournalCursor);
        try
        {
            using var feed = new UsnFeed(settings.Root, settings.Volume);
            CheckAttachedRoot(feed.ScopeIdentity);
            var head = feed.Query();
            if (!Catalog.ResumePosition(previous, head, out long cursor) || feed.ScopeIdentity != db.Meta(Catalog.JournalScope))
            {
                bool lost = !string.IsNullOrEmpty(previous);
                db.AnchorJournal(head, lost, RecoveryNotice, feed.ScopeIdentity);
                if (lost) { recoverAll = true; InventoryNotice = RecoveryNotice; }
                compareOnAttach = true;
                RestartInventory();
                cursor = head.Next;
                diagnostics?.Write("journal.anchor", new { lost });
            }
            else if (!recoverAll && !db.HasHeldOrigins() && string.IsNullOrEmpty(db.Meta(Catalog.JournalScan))
                && (db.Meta("inventory.rules") is string priorRules ? priorRules == ruleFingerprint
                    : Paths.IsVolumeRoot(settings.Root) && settings.NewFileExclusions.Length == 0)
                && long.TryParse(db.Meta(Catalog.JournalScanned), out long last)
                && last <= Paths.Now && last > Paths.Now - 86400)
            {
                // A complete inventory plus a continuous journal covers absence
                // while the app was stopped. Preserve the daily metadata audit.
                inventoryDue = last + 86400;
                compareOnAttach = false;
            }
            journal = new(head.Id, feed.ScopeIdentity, cursor, head.Next);
            diagnostics?.Write("journal.attached", new { fileSystem = FileSystem, pending = head.Next - cursor });
        }
        catch (Exception e) when (JournalFailure(e))
        {
            StopJournal(e, !string.IsNullOrEmpty(previous));
        }
    }

    void StopJournal(Exception error, bool lost)
    {
        journal = null;
        journalRetryAfter = Environment.TickCount64 + 900_000;
        journalRetryRequested = false;
        diagnostics?.Error("journal.unavailable", error);
        if (!lost) return;
        db.InvalidateJournal(RecoveryNotice);
        recoverAll = compareOnAttach = true;
        InventoryNotice = RecoveryNotice;
        RestartInventory();
    }

    // The real-time watcher wakes replay. If the driver rejects notifications,
    // check the journal every five minutes. Release the volume between slices.
    bool ReplayJournal(CancellationToken token)
    {
        var replay = journal;
        if (replay == null)
        {
            if (stableIdentity && journalRetryRequested && Environment.TickCount64 >= journalRetryAfter)
            {
                journalRetryRequested = false;
                AttachJournal();
            }
            return false;
        }
        if (watcher == null && Environment.TickCount64 >= replay.PollWithoutWatcher)
        {
            replay.Wake = true;
            replay.PollWithoutWatcher = Environment.TickCount64 + 300_000;
        }
        if (replay.Cursor >= replay.End && (!replay.Wake || Environment.TickCount64 < replay.After))
            return false;
        try
        {
            using var feed = new UsnFeed(settings.Root, settings.Volume);
            // A feed opened through the current pathname can already belong to
            // its replacement while the notification handle follows the old root.
            CheckAttachedRoot(feed.ScopeIdentity);
            if (replay.Cursor >= replay.End || replay.Scope != feed.ScopeIdentity)
            {
                var head = feed.Query();
                if (!head.Contains(replay.Id, replay.Cursor) || replay.Scope != feed.ScopeIdentity)
                {
                    db.AnchorJournal(head, true, RecoveryNotice, feed.ScopeIdentity);
                    recoverAll = compareOnAttach = true;
                    InventoryNotice = RecoveryNotice;
                    RestartInventory();
                    journal = new(head.Id, feed.ScopeIdentity, head.Next, head.Next);
                    diagnostics?.Write("journal.anchor", new { lost = true });
                    return false;
                }
                replay.End = head.Next;
                replay.Wake = false;
                replay.After = Environment.TickCount64 + 2000;
            }
            if (replay.Cursor < replay.End)
            {
                var page = feed.Read(replay.Id, replay.Cursor, replay.End);
                bool scan = db.ApplyJournal(replay.Id, replay.Cursor, page.Next, page.Records, feed.Serial,
                    feed.RelativeParent, settings.Root, Paths.Now + settings.QuietSeconds, token, CheckAttachedRoot);
                replay.Cursor = page.Next;
                if (scan)
                {
                    compareOnAttach = true;
                    if (inventory == null) inventoryDue = 0;
                    else repeatInventory = 1;
                }
                diagnostics?.Write("journal.page", new { records = page.Records.Count, inventory = scan,
                    remaining = replay.End - replay.Cursor });
            }
            return replay.Cursor < replay.End;
        }
        catch (Exception e) when (JournalFailure(e))
        {
            StopJournal(e, true);
            return false;
        }
    }
}

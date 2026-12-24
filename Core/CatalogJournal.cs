using System.ComponentModel;
using System.Globalization;

namespace DiskHashWatch;

public sealed partial class Catalog
{
    internal const string JournalCursor = "usn.cursor";
    internal const string JournalScan = "usn.pendingInventory";
    internal const string JournalScanned = "usn.lastInventory";
    internal const string JournalScope = "usn.rootId";
    internal const string WatchScope = "watch.rootId";

    internal bool HasHeldOrigins()
    {
        using var query = Cmd(db, "SELECT 1 FROM heldOrigins LIMIT 1");
        return query.ExecuteScalar() != null;
    }

    internal static string Position(ulong id, long usn) => FormattableString.Invariant($"{id:X16}/{usn}");

    internal static bool ResumePosition(string? position, JournalHead head, out long usn)
    {
        usn = 0;
        var parts = position?.Split('/');
        return parts is { Length: 2 }
            && ulong.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id)
            && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out usn)
            && head.Contains(id, usn);
    }

    internal void AnchorJournal(JournalHead head, bool lost, string notice, string scope)
    {
        using var tx = Batch();
        if (lost) MarkWatchGap(notice);
        var start = Position(head.Id, head.Next);
        SetMeta(JournalScan, start); // a crash before the initial inventory must keep it due
        SetMeta(JournalScope, scope);
        SetMeta(JournalCursor, start);
        tx.Commit();
    }

    internal void InvalidateJournal(string notice)
    {
        using var tx = Batch();
        MarkJournalInvalid(notice);
        tx.Commit();
    }

    void MarkJournalInvalid(string notice)
    {
        MarkWatchGap(notice);
        SetMeta(JournalCursor, "");
        SetMeta(JournalScan, "gap");
    }

    // The selected collection keeps its original identity. Remember the latest
    // actual directory separately so a stopped or journal-less monitor also
    // detects replacements, without repeating a completed recovery on restart.
    internal bool AttachWatchRoot(string currentId, string selectedId, bool interrupted, string notice)
    {
        using var tx = Batch();
        string? stored = Meta(WatchScope);
        string? previous = stored ?? Meta(JournalScope);
        if (string.IsNullOrEmpty(previous)) previous = selectedId;
        bool replaced = interrupted || previous.Length != 0 && !currentId.Equals(previous, StringComparison.OrdinalIgnoreCase);
        if (replaced) MarkJournalInvalid(notice);
        if (stored != currentId) SetMeta(WatchScope, currentId);
        tx.Commit();
        return replaced;
    }

    internal void JournalInventoryComplete(string observed, long now)
    {
        using var tx = Batch();
        if ((Meta(JournalScan) ?? "") == observed)
            SetMeta(JournalScan, "");
        SetMeta(JournalScanned, now.ToString(CultureInfo.InvariantCulture));
        tx.Commit();
    }

    // Keep the cursor and every consequence of a page in a single transaction.
    // Never transfer a baseline on journal IDs alone: the existing move matcher
    // checks the live object, birth time, link count, old path and volume.
    internal bool ApplyJournal(ulong id, long from, long next, IEnumerable<JournalRecord> records, string serial,
        Func<JournalRecord, string?> resolve, string root, long due, CancellationToken token, Action? checkRoot = null)
    {
        using var tx = Batch();
        if (Meta(JournalCursor) != Position(id, from))
            throw new InvalidOperationException("The journal checkpoint changed during replay");
        bool inventory = false;
        var parents = new Dictionary<(ushort, string), string?>();
        var touched = new HashSet<string>(StringComparer.Ordinal);
        var known = new HashSet<string>(StringComparer.Ordinal);
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var renameOrigins = new Dictionary<string, string>(StringComparer.Ordinal);
        using var byId = Cmd(db, "SELECT path FROM fileIdentity WHERE id=$id", ("id", ""));
        foreach (var change in records)
        {
            token.ThrowIfCancellationRequested();
            bool directory = (change.Attributes & FileAttributes.Directory) != 0;
            if (!directory && (change.Reason & 0x1200) != 0)
            {
                string identity = serial + change.Id;
                byId.Parameters["$id"].Value = identity;
                var removed = new List<string>();
                using (var matches = byId.ExecuteReader())
                    while (matches.Read()) removed.Add(matches.GetString(0));
                foreach (var oldName in removed)
                    if (Path.GetFileName(oldName) == change.Name)
                        ObserveRemoval(oldName, (change.Reason & 0x200) != 0 ? "delete" : "rename",
                            change.Time > 0 ? change.Time : Paths.Now, false, identity);
            }
            if (!directory && touched.Add(change.Id))
            {
                byId.Parameters["$id"].Value = serial + change.Id;
                using var rows = byId.ExecuteReader();
                while (rows.Read()) known.Add(rows.GetString(0));
            }
            if (directory && (change.Reason & UsnFeed.Namespace) == 0) continue;
            string? origin = null;
            if (!directory && (change.Reason & 0x3300) != 0)
                renameOrigins.Remove(change.Id, out origin);
            var key = (change.Version, change.Parent);
            if (!parents.TryGetValue(key, out string? parent))
            {
                try { parent = resolve(change); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
                { parent = null; }
                parents.Add(key, parent);
            }
            if (parent == null) { inventory = true; continue; }
            if (Path.IsPathRooted(parent)) continue;
            string path = Path.Combine(parent, change.Name);
            // Only pair names in the same committed page and for one known, single-link file.
            // Split pages or an unavailable parent leave a plain rename observation.
            if (!directory && (change.Reason & 0x3300) == 0x1000)
            {
                using var source = Cmd(db, "SELECT 1 FROM fileIdentity WHERE path=$p AND id=$id AND links=1",
                    ("p", path), ("id", serial + change.Id));
                if (source.ExecuteScalar() != null) renameOrigins[change.Id] = path;
            }
            if (Paths.Ignored(path, root, FileSystem))
            {
                if (origin != null && (change.Reason & 0x3300) == 0x2000 && Paths.IsRecycleItem(Path.Combine(root, path)))
                {
                    ObserveRemoval(origin, "recycled", change.Time > 0 ? change.Time : Paths.Now, false, serial + change.Id);
                    RememberRecycled(origin);
                }
                continue;
            }
            if (directory || (change.Reason & 0x100000) != 0) { inventory = true; continue; }
            if ((change.Reason & 5) != 0 && change.Time > 0)
                RecordWrite(path, serial + change.Id, change.Time, change.Reason & 5);
            if ((change.Reason & 0x2000) != 0 && MatchObservedPath(path) != path) inventory = true;
            observed.Add(path);
        }
        foreach (string path in known)
            if (!observed.Contains(path)) Touch(path, due, true);
        PathSpelling? spelling = null;
        var currentNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (string historicalPath in observed)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var attr = File.GetAttributes(Path.Combine(root, historicalPath));
                if ((attr & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                {
                    Touch(historicalPath, due, true);
                    inventory = true;
                    continue;
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                Touch(historicalPath, due, true);
                continue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { /* Let the normal read surface a permission or device error. */ }
            // An OLD_NAME may now resolve to a different live entry on a
            // case-insensitive directory. Queue its current on-disk spelling.
            spelling ??= new PathSpelling(root);
            string path = spelling.OnDiskSpelling(historicalPath);
            if (!currentNames.Add(path)) continue;
            Touch(path, due, false);
            RestoreReplacedPath(path, Paths.Now, due);
            MatchCreatedFile(path, due);
        }
        string position = Position(id, next);
        if (inventory) SetMeta(JournalScan, position);
        SetMeta(JournalCursor, position);
        checkRoot?.Invoke();
        tx.Commit();
        return inventory;
    }
}

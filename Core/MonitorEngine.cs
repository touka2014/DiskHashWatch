using System.Collections.Concurrent;
using System.ComponentModel;
using Microsoft.Data.Sqlite;

namespace DiskHashWatch;

public sealed record Activity(
    string Stage,
    string File = "",
    long Read = 0,
    long Size = 0,
    int Load = -1,
    string Note = "",
    int? IdleRemaining = null
);

public sealed partial class MonitorEngine : IAsyncDisposable
{
    readonly Settings settings;
    readonly Catalog db;
    readonly string ruleFingerprint;
    readonly Func<IReadGate> makeGate;
    readonly RuntimeDiagnostics? diagnostics;
    long notifications, filesChecked, bytesChecked, changedChecks, missingChecks, errorChecks, deferredChecks;
    long inventoryFiles;
    int inventoryErrors;
    readonly CancellationTokenSource stop = new();
    int checkVolume;
    public void NotifyVolumeChange() => Interlocked.Exchange(ref checkVolume, 1);
    readonly record struct Change(string Path, bool Removed, bool MayBeNewDirectory, string? Old, long Time, bool Recycled);
    // A disposed watcher can still deliver a callback. Its queue and overflow
    // flags must stay with the root it actually watched.
    sealed class WatchEvents
    {
        public readonly ConcurrentQueue<Change> Changes = new();
        public int Queued, Rescan;
    }
    WatchEvents watchEvents = new();
    readonly List<Change> pendingBatch = new(512);
    readonly ConcurrentQueue<Action> commands = new();
    FileSystemWatcher? watcher;
    bool useFolderInventory;
    long retryWatcherAt;
    // Some filesystem providers reject directory change notifications or stop
    // delivering them. Keep verification available on those volumes.
    internal Func<string, FileSystemWatcher> CreateWatcher { get; init; } = root => new(root);
    internal int FolderInventorySeconds { get; init; } = 900;
    public bool WatchingDirectory => Volatile.Read(ref watcher) != null;
    IEnumerator<InventoryEntry?>? inventory;
    readonly HashSet<string> newFolders = new(StringComparer.Ordinal);
    bool fullInventory, compareOnAttach, compareThisScan, recoverAll;
    bool stableIdentity;
    const string RecoveryNotice = "监听通知中断，正在重新核对监控范围";
    string inventoryError = "";
    long inventoryDue, nextOnline;
    string? attachedRootId;
    bool rootRebindRequested;
    const int SubfolderPollMs = 10_000;
    volatile bool paused;
    volatile Activity activity = new("启动中");
    readonly object lifetime = new();
    Task? worker, disposal;
    public Catalog Data => db;
    public Activity Activity => activity;
    public bool Paused => paused;
    public string InventoryNotice { get; private set; } = "";

    public MonitorEngine(Settings options, string home, Func<IReadGate>? gate = null, bool startImmediately = true,
        RuntimeDiagnostics? diagnostics = null, bool requireExisting = false)
    {
        settings = options with { NewFileExclusions = ExclusionRules.Validate(options.NewFileExclusions) };
        ruleFingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(string.Join("\n", settings.NewFileExclusions))));
        // Only subfolders gain coverage. A volume-root monitor can keep its journal fast path.
        if (!Paths.IsVolumeRoot(settings.Root)) ruleFingerprint = "subfolder-v2:" + ruleFingerprint;
        string? format = settings.ConnectedFormat();
        this.diagnostics = diagnostics;
        try
        {
            db = new Catalog(settings.Database(home), settings.Root, settings.QuietSeconds, settings.Volume,
                settings.SeparateFileChanges(), settings.Review, requireExisting) { FileSystem = format ?? "" };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            stop.Dispose();
            throw new IOException(CatalogFault.OpeningError(e), e);
        }
        makeGate = gate ?? (() => new DiskGate(settings));
        try
        {
            paused = db.Meta("paused") == "1";
            recoverAll = db.Meta("watchGap") == "1";
            InventoryNotice = db.Meta("inventoryNote") ?? "";
            if (startImmediately) Start();
        }
        catch
        {
            db.Dispose();
            stop.Dispose();
            throw;
        }
    }

    public void Start()
    {
        lock (lifetime)
        {
            ObjectDisposedException.ThrowIf(disposal != null, this);
            worker ??= Task.Run(Run);
        }
    }

    public void Pause(bool value)
    {
        paused = value;
        diagnostics?.Write("monitor.pause", new { paused = value });
        commands.Enqueue(() => db.SetMeta("paused", value ? "1" : "0"));
    }

    public void Verify() => commands.Enqueue(() =>
    {
        db.StartRound();
        diagnostics?.Write("round.requested", new { source = "user" });
    });

    public void Accept(Finding f)
    {
        if (f.Actual != null && f.State == "changed")
            commands.Enqueue(() => db.Approve(f));
    }

    static bool FileError(Exception e) =>
        e
            is IOException
                or UnauthorizedAccessException
                or Win32Exception
                or System.Security.SecurityException;

    bool Online()
    {
        var format = settings.ConnectedFormat();
        if (format == null || !Directory.Exists(settings.Root)) return false;
        db.FileSystem = format;
        return true;
    }

    void CheckAttachedRoot(string observed)
    {
        if (attachedRootId == null || attachedRootId == observed) return;
        rootRebindRequested = true;
        NotifyVolumeChange();
        throw new WorkInterruptedException();
    }

    void CheckAttachedRoot()
    {
        if (attachedRootId != null)
            CheckAttachedRoot(Native.RootFileId(settings.Root, settings.Volume));
    }

    void Signal(WatchEvents source, string path, bool removed, bool newDirectory = false, string? old = null,
        bool recycled = false)
    {
        if (!Paths.Inside(settings.Root, path))
            return;
        var rel = Path.GetRelativePath(settings.Root, path);
        if (rel == "." || Paths.Ignored(rel, settings.Root, FileSystem))
            return;
        if (Interlocked.Increment(ref source.Queued) > 16000)
        {
            Interlocked.Decrement(ref source.Queued);
            Interlocked.Or(ref source.Rescan, 1);
            return;
        }
        source.Changes.Enqueue(new(rel, removed, newDirectory, old, Paths.Now, recycled));
    }

    void Watch()
    {
        var w = CreateWatcher(settings.Root);
        var source = watchEvents;
        try
        {
            w.IncludeSubdirectories = true;
            w.InternalBufferSize = 65536;
            w.NotifyFilter =
                NotifyFilters.FileName
                | NotifyFilters.DirectoryName
                | NotifyFilters.LastWrite
                | NotifyFilters.Size;
            w.Created += (_, e) => Signal(source, e.FullPath, false, true);
            w.Changed += (_, e) => Signal(source, e.FullPath, false);
            w.Deleted += (_, e) => Signal(source, e.FullPath, true);
            w.Renamed += (_, e) =>
            {
                Signal(source, e.OldFullPath, true, recycled: Paths.IsRecycleItem(e.FullPath));
                Signal(source, e.FullPath, false, true, e.OldFullPath);
            };
            w.Error += (_, e) =>
            {
                Interlocked.Or(ref source.Rescan, 2);
                diagnostics?.Error("watch.error", e.GetException());
            };
            w.EnableRaisingEvents = true;
        }
        catch
        {
            w.Dispose();
            throw;
        }
        watcher = w;
        diagnostics?.Write("watch.attached");
    }

    void TryWatch()
    {
        try
        {
            Watch();
            useFolderInventory = !stableIdentity;
        }
        catch (Exception e) when (FileError(e) || e is NotSupportedException or ArgumentException)
        {
            useFolderInventory = true;
            retryWatcherAt = Environment.TickCount64 + 900_000;
            diagnostics?.Error("watch.folderFallback", e);
        }
        CheckAttachedRoot();
    }

    // Empty directories and skipped entries must also consume time in this slice.
    IEnumerable<InventoryEntry?> Walk(string start)
    {
        var folders = new Stack<string>();
        folders.Push(start);
        while (folders.TryPop(out var dir))
        {
            stop.Token.ThrowIfCancellationRequested();
            yield return null;
            IEnumerator<InventoryEntry>? it = null;
            try
            {
                var info = new DirectoryInfo(dir);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                it = DirectoryInventory.Read(dir, FileSystem.Equals("ReFS", StringComparison.OrdinalIgnoreCase)).GetEnumerator();
            }
            catch (Exception e) when (FileError(e))
            {
                inventoryError = dir + " · " + e.Message;
                InventoryFailure(dir, e);
            }
            if (it == null)
                continue;
            using (it)
            {
                while (true)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    InventoryEntry info;
                    FileAttributes attr;
                    try
                    {
                        if (!it.MoveNext())
                            break;
                        info = it.Current;
                        attr = info.Attributes;
                    }
                    catch (Exception e) when (FileError(e))
                    {
                        inventoryError = dir + " · " + e.Message;
                        InventoryFailure(dir, e);
                        break;
                    }
                    var rel = Path.GetRelativePath(settings.Root, info.Path);
                    if (Paths.Ignored(rel, settings.Root, FileSystem) || (attr & FileAttributes.ReparsePoint) != 0)
                    {
                        yield return null;
                        continue;
                    }
                    if ((attr & FileAttributes.Directory) != 0)
                    {
                        folders.Push(info.Path);
                        yield return null;
                        continue;
                    }
                    yield return info with { Path = rel };
                }
            }
        }
    }

    void InventoryFailure(string dir, Exception error)
    {
        inventoryErrors++;
        diagnostics?.Error("inventory.error", error);
        if (diagnostics?.Detailed == true)
            diagnostics.FileTrace("inventory.inaccessible", Path.GetRelativePath(settings.Root, dir));
    }

    void InventoryBatch()
    {
        if (inventory == null)
        {
            fullInventory = Paths.Now >= inventoryDue;
            compareThisScan = fullInventory && compareOnAttach && (!recoverAll || db.HasPartialRecovery())
                && db.ReadSummary().Files != 0;
            string start = fullInventory ? settings.Root : newFolders.First();
            if (fullInventory)
                newFolders.Clear();
            else
                newFolders.Remove(start);
            inventoryError = "";
            inventoryFiles = 0;
            inventoryErrors = 0;
            if (fullInventory)
            {
                journalScanAtStart = db.Meta(Catalog.JournalScan) ?? "";
                if (journal != null) journal.Wake = true;
                else if (stableIdentity) journalRetryRequested = true;
            }
            db.BeginInventory();
            inventory = Walk(start).GetEnumerator();
            diagnostics?.Write("inventory.start", new { full = fullInventory, recovery = recoverAll, compare = compareThisScan });
            activity = new("发现文件");
        }
        var batch = new List<InventoryFile>(256);
        bool exhausted = false;
        long until = Environment.TickCount64 + 150;
        for (int budget = 256; budget > 0 && !paused && Environment.TickCount64 < until; budget--)
        {
            if (!inventory.MoveNext()) { exhausted = true; break; }
            if (inventory.Current is not { } entry) continue;
            string path = entry.Path;
            (long Change, long Size, string Id)? stamp = null;
            (long Birth, uint Links)? guard = null;
            // Coarse timestamps and driver-dependent IDs on other filesystems
            // cannot exclude edits while detached. NULL queues a SHA-256 reread.
            if (stableIdentity && (compareThisScan || recoverAll || !fullInventory))
            {
                if (entry.Stamp is { } entryStamp && db.KnownIdentity(path, entryStamp.Id, entry.Birth))
                {
                    // ReFS already returned a volume-qualified 128-bit ID and change time.
                    // Only a new identity needs a separate handle to inspect its hard links.
                    stamp = entryStamp;
                }
                else try
                {
                    using var file = Native.OpenMetadata(Path.Combine(settings.Root, path));
                    stamp = Native.Stamp(file);
                    guard = Native.IdentityGuard(file);
                }
                catch (Exception e) when (FileError(e))
                { /* No usable stamp: queue a normal content read. */ }
            }
            batch.Add(new(path, stamp, guard, entry.FolderStamp));
        }
        long due = Paths.Now + settings.QuietSeconds;
        CheckAttachedRoot();
        if (batch.Count != 0)
        {
            db.ObserveInventory(batch, due);
            inventoryFiles += batch.Count;
        }
        if (exhausted)
        {
            if (!Online()) throw new DriveNotFoundException("等待原监控卷重新连接");
            bool complete = fullInventory && inventoryError.Length == 0;
            db.FinishInventory(complete, compareThisScan, fullInventory && recoverAll, due,
                fullInventory && useFolderInventory);
            if (complete)
            {
                db.SetMeta("inventory.rules", ruleFingerprint);
                if (journal != null) db.JournalInventoryComplete(journalScanAtStart, Paths.Now);
                compareOnAttach = journal != null && !string.IsNullOrEmpty(db.Meta(Catalog.JournalScan));
                if (recoverAll)
                {
                    // The queue and the completion of this gap committed together.
                    recoverAll = false;
                }
            }
            if (fullInventory || inventoryError.Length > 0)
            {
                InventoryNotice = inventoryError;
                db.SetMeta("inventoryNote", inventoryError);
            }
            if (fullInventory)
                inventoryDue = Paths.Now + (useFolderInventory ? FolderInventorySeconds : inventoryError.Length == 0 ? 86400 : 900);
            else if (inventoryError.Length > 0)
                inventoryDue = Math.Min(inventoryDue, Paths.Now + 900);
            inventory.Dispose();
            inventory = null;
            diagnostics?.Write("inventory.end", new { full = fullInventory, complete, files = inventoryFiles, errors = inventoryErrors });
        }
    }

    void DrainEvents()
    {
        if (pendingBatch.Count == 0)
            while (pendingBatch.Count < 512 && watchEvents.Changes.TryDequeue(out var next))
                pendingBatch.Add(next);
        if (pendingBatch.Count == 0)
            return;
        CheckAttachedRoot();
        var changes = new Dictionary<string, (bool Removed, bool NewDirectory, long Time)>(
            StringComparer.Ordinal
        );
        var renames = new List<(string Old, string New, long Time)>();
        foreach (var e in pendingBatch)
        {
            changes[e.Path] = (
                e.Removed,
                e.MayBeNewDirectory
                    || changes.TryGetValue(e.Path, out var prior) && prior.NewDirectory,
                e.Time
            );
            if (e.Old != null && Paths.Inside(settings.Root, e.Old))
            {
                var old = Path.GetRelativePath(settings.Root, e.Old);
                if (!Paths.Ignored(old, settings.Root, FileSystem)) renames.Add((old, e.Path, e.Time));
            }
        }
        using var tx = db.Batch();
        long due = Paths.Now + settings.QuietSeconds;
        foreach (var e in pendingBatch)
        {
            if (e.Removed) db.ObserveRemoval(e.Path, e.Recycled ? "recycled" : "watch", e.Time);
            if (e.Recycled) db.RememberRecycled(e.Path);
        }
        foreach (var (oldPath, newPath, when) in renames)
        {
            string oldFull = Path.Combine(settings.Root, oldPath);
            string newFull = Path.Combine(settings.Root, newPath);
            bool caseOnly = db.SameSpelling(oldPath, newPath);
            // ReplaceFile can rename the original to its backup, then install a
            // temporary file at the original name. Prefer the existing pathname
            // baseline. Never transfer it onto a transient, already-removed file.
            // Preserve an intermediate name if it is itself renamed in this batch.
            if (Missing(newFull) && !renames.Any(r => r.Old == newPath))
                continue;
            bool reused = !caseOnly && !Missing(oldFull);
            if (reused && !Directory.Exists(newFull))
            {
                db.RememberCopy(oldPath, newPath, due);
                continue;
            }
            if (!caseOnly) db.RestoreReplacedPath(newPath, when, due);
            db.MoveWatchedPath(oldPath, newPath, due);
            if (reused && Directory.Exists(oldFull))
                // A rotated directory was immediately recreated under its old name.
                // The later inventory catches newly created children at that path.
                inventoryDue = 0;
        }
        foreach (var (rel, change) in changes)
        {
            bool wasRemoved = change.Removed;
            var full = Path.Combine(settings.Root, rel);
            if (!wasRemoved)
            {
                try
                {
                    var attr = File.GetAttributes(full);
                    if ((attr & FileAttributes.ReparsePoint) != 0)
                    {
                        db.Touch(rel, Paths.Now, true);
                        db.QueueRemovedTree(rel, Paths.Now);
                        continue;
                    }
                    if ((attr & FileAttributes.Directory) != 0)
                    {
                        if (change.NewDirectory)
                        {
                            if (newFolders.Count < 128)
                                newFolders.Add(full);
                            else if (inventory != null)
                                repeatInventory = 1;
                            else
                                inventoryDue = 0;
                        }
                        continue;
                    }
                }
                catch (FileNotFoundException)
                {
                    db.Touch(rel, Paths.Now, true);
                    db.QueueRemovedTree(rel, Paths.Now);
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    db.Touch(rel, Paths.Now, true);
                    db.QueueRemovedTree(rel, Paths.Now);
                    continue;
                }
                catch (Exception e) when (FileError(e))
                { /* The worker records any read failure. */
                }
            }
            if (wasRemoved)
                db.QueueRemovedTree(rel, Paths.Now);
            else
                db.RestoreReplacedPath(rel, change.Time, due);
            db.Touch(rel, wasRemoved ? Paths.Now : due, wasRemoved);
            if (!wasRemoved && change.NewDirectory && stableIdentity)
                db.MatchCreatedFile(rel, due);
        }
        db.ClearExpiredOrigins(pendingBatch[0].Time);
        // A directory can move while a large rename batch is inside SQLite.
        // Roll it back before old relative names change the new tree's records.
        CheckAttachedRoot();
        tx.Commit();
        if (journal != null) journal.Wake = true;
        else if (stableIdentity) journalRetryRequested = true;
        Interlocked.Add(ref notifications, pendingBatch.Count);
        if (diagnostics?.Detailed == true)
            foreach (var item in pendingBatch)
                diagnostics.FileTrace(item.Old != null ? "watch.renamed" : item.Removed ? "watch.pathRemoved" :
                    item.MayBeNewDirectory ? "watch.created" : "watch.changed", item.Path,
                    item.Old == null ? null : Path.GetRelativePath(settings.Root, item.Old));
        Interlocked.Add(ref watchEvents.Queued, -pendingBatch.Count);
        pendingBatch.Clear();
    }

    static bool Missing(string path)
    {
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception e) when (FileError(e)) { /* Absence is unconfirmed. */ }
        return false;
    }

    void RestartInventory()
    {
        inventory?.Dispose();
        inventory = null;
        inventoryDue = 0;
    }

    void DetachReplacedRoot()
    {
        // AttachWatchRoot has committed the recovery obligation. Callbacks to
        // the old watcher may now be discarded, including while paused.
        recoverAll = true;
        InventoryNotice = RecoveryNotice;
        watcher?.Dispose();
        watcher = null;
        journal = null;
        watchEvents = new();
        pendingBatch.Clear();
        newFolders.Clear();
        repeatInventory = 0;
        RestartInventory();
        diagnostics?.Write("watch.rootReplaced");
    }

    void EnsureWeek()
    {
        if (!settings.Weekly)
            return;
        var slot = settings.LatestSlot(DateTime.Now);
        var key = Settings.SlotKey(slot);
        if (
            new DateTimeOffset(slot).ToUnixTimeSeconds() >= settings.ScheduleFrom
            && db.Meta("slot") != key
        )
        {
            db.StartRound(key);
            diagnostics?.Write("round.requested", new { source = "schedule", slot = key });
        }
    }

    async Task Run()
    {
        var token = stop.Token;
        IReadGate? gate = null;
        bool phase = false;
        long nextWatchRecovery = 0;
        bool watchSubfolder = !Paths.IsVolumeRoot(settings.Root);
        long nextSchedule = 0;
        diagnostics?.Write("monitor.start", new { settings.QuietSeconds, settings.IdleSeconds, settings.BusyLimit,
            settings.Weekly, paused });
        using var heartbeat = diagnostics == null ? null : new System.Threading.Timer(_ => ReportHealth(),
            null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    while (commands.TryPeek(out var cmd))
                    {
                        cmd();
                        commands.TryDequeue(out _);
                    }
                    bool volumeChanged = Interlocked.Exchange(ref checkVolume, 0) != 0;
                    if (gate == null || volumeChanged || Environment.TickCount64 >= nextOnline)
                    {
                        // Retry immediately on a contended recovery transaction.
                        nextOnline = 0;
                        if (!Online())
                            throw new DriveNotFoundException("等待原监控卷重新连接");
                        if (gate == null)
                            stableIdentity = FolderAccess.HasStableIdentity(FileSystem);
                        if (stableIdentity && (gate == null || watchSubfolder))
                        {
                            string currentId = Native.RootFileId(settings.Root, settings.Volume);
                            if (!watchSubfolder && currentId.Equals(settings.RootFileId, StringComparison.OrdinalIgnoreCase))
                                db.ClearMetadataRetries();
                            if (watchSubfolder && (rootRebindRequested || currentId != attachedRootId))
                            {
                                if (db.AttachWatchRoot(currentId, settings.RootFileId,
                                    rootRebindRequested || attachedRootId != null, RecoveryNotice))
                                {
                                    DetachReplacedRoot();
                                    gate?.Dispose();
                                    gate = null;
                                    nextWatchRecovery = 0;
                                }
                                rootRebindRequested = false;
                                attachedRootId = currentId;
                            }
                        }
                        if (gate == null)
                        {
                            db.HoldRenameOrigins();
                            recoverAll |= db.Meta("watchGap") == "1";
                            compareOnAttach = true;
                            RestartInventory();
                            gate = makeGate();
                            useFolderInventory = !stableIdentity;
                            TryWatch();
                            AttachJournal();
                            checkMissingLocations = stableIdentity;
                        }
                        else if (watcher == null && Environment.TickCount64 >= retryWatcherAt)
                            TryWatch();
                        // Moving a subfolder or one of its ancestors has no device message.
                        nextOnline = Environment.TickCount64 + (watchSubfolder ? SubfolderPollMs : 60_000);
                    }
                    int requested = Interlocked.Exchange(ref watchEvents.Rescan, 0);
                    if (requested != 0)
                    {
                        diagnostics?.Write("watch.gap", new { queueOverflow = (requested & 1) != 0,
                            watcherError = (requested & 2) != 0, journalRecovery = journal != null });
                        try
                        {
                            if (journal != null)
                            {
                                // A retained cursor is durable even if the process exits during this gap.
                                journal.Wake = true;
                                journal.After = 0;
                            }
                            else
                            {
                                db.BeginWatchGap(RecoveryNotice);
                                recoverAll = true;
                                InventoryNotice = RecoveryNotice;
                                RestartInventory();
                            }
                        }
                        catch
                        {
                            Interlocked.Or(ref watchEvents.Rescan, requested);
                            throw;
                        }
                    }
                    if ((requested & 2) != 0)
                    {
                        watcher?.Dispose();
                        watcher = null;
                        useFolderInventory = true;
                        long now = Environment.TickCount64;
                        if (now >= nextWatchRecovery)
                        {
                            nextWatchRecovery = now + 60_000;
                            TryWatch();
                        }
                        else retryWatcherAt = nextWatchRecovery;
                    }
                    DrainEvents();
                    if (ReplayJournal(token)) { await Task.Yield(); continue; }
                    if (paused)
                    {
                        activity = new("已暂停");
                        await Task.Delay(250, token);
                        continue;
                    }
                    if (!watchEvents.Changes.IsEmpty)
                    {
                        // Drain preceding rename notifications before inventory
                        // can establish first-time baselines at their new names.
                        await Task.Yield();
                        continue;
                    }
                    if (inventory != null || Paths.Now >= inventoryDue || newFolders.Count != 0)
                    {
                        if (!await ReadyForDisk(gate!, token) || paused || Volatile.Read(ref watchEvents.Rescan) != 0)
                            continue;
                        InventoryBatch();
                        if (inventory == null && Interlocked.Exchange(ref repeatInventory, 0) != 0)
                            inventoryDue = 0;
                        // Yield between batches so shutdown, the watcher and controls remain responsive.
                        await Task.Yield();
                        continue;
                    }
                    if (Paths.Now >= nextSchedule)
                    {
                        EnsureWeek();
                        nextSchedule = Paths.Now + 20;
                    }
                    var w = db.Next(phase);
                    phase = !phase;
                    if (w == null)
                    {
                        if (checkMissingLocations && Environment.TickCount64 >= nextJournalCheck)
                        {
                            nextJournalCheck = Environment.TickCount64 + 30_000;
                            int recovered = db.RecoverJournalMoves(settings.Root, settings.Volume, token, diagnostics);
                            checkMissingLocations = db.HasPendingLocationCandidates();
                            if (recovered > 0) continue;
                        }
                        activity = new("监听中", Load: gate!.Load);
                        await Task.Delay(450, token);
                        continue;
                    }
                    if (!await ReadyForDisk(gate!, token) || paused || Volatile.Read(ref watchEvents.Rescan) != 0)
                        continue;
                    if (w.Hash == null && ExclusionRules.Matches(w.Path, settings.NewFileExclusions)
                        && db.SkipNewFile(w)) continue;
                    await Process(w, gate!, token);
                }
                catch (WorkInterruptedException)
                {
                    continue;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (SqliteException e) when (e.SqliteErrorCode is 5 or 6)
                {
                    diagnostics?.Error("catalog.busy", e);
                    // Keep watching while another connection has the write lock.
                    // An inventory page may have advanced before its write failed.
                    // The pending notification batch is retained through commit.
                    if (inventory != null)
                    {
                        compareOnAttach = true;
                        RestartInventory();
                    }
                    activity = new("等待恢复", Note: CatalogFault.Describe(e));
                    await Task.Delay(300, token);
                }
                catch (Exception e)
                {
                    diagnostics?.Error("monitor.retry", e);
                    journal = null;
                    activity = new("等待恢复", Note: CatalogFault.Describe(e));
                    watcher?.Dispose();
                    watcher = null;
                    gate?.Dispose();
                    gate = null;
                    inventory?.Dispose();
                    inventory = null;
                    await Task.Delay(3000, token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            diagnostics?.Write("monitor.stop");
            journal = null;
            watcher?.Dispose();
            gate?.Dispose();
            inventory?.Dispose();
            while (commands.TryDequeue(out var cmd))
                cmd();
        }
    }

    int repeatInventory;

    // Run once after attachment when normal inventory and queued work have settled.
    // An unavailable journal is an ordinary fallback to manual content matching.
    bool checkMissingLocations;
    long nextJournalCheck;

    public void ReportHealth()
    {
        var sample = activity;
        diagnostics?.Write("monitor.health", new { stage = sample.Stage, read = sample.Read, size = sample.Size,
            load = sample.Load, paused, queuedNotifications = Volatile.Read(ref watchEvents.Queued),
            committedNotifications = Interlocked.Read(ref notifications), filesChecked = Interlocked.Read(ref filesChecked),
            bytesChecked = Interlocked.Read(ref bytesChecked), changed = Interlocked.Read(ref changedChecks),
            missing = Interlocked.Read(ref missingChecks), errors = Interlocked.Read(ref errorChecks),
            deferred = Interlocked.Read(ref deferredChecks), managedBytes = GC.GetTotalMemory(false) });
    }

    async Task<bool> ReadyForDisk(IReadGate gate, CancellationToken token)
    {
        try
        {
            if (await gate.Ready(token))
                return true;
            activity = new("等待磁盘空闲", Load: gate.Load, IdleRemaining: gate.IdleRemaining);
            await Task.Delay(250, token);
            return false;
        }
        catch (Exception e) when (FileError(e))
        {
            diagnostics?.Error("disk.counterError", e);
            activity = new("等待恢复", Note: "无法读取物理盘活动率 · " + e.Message);
            await Task.Delay(3000, token);
            return false;
        }
    }

    async Task Process(Work w, IReadGate gate, CancellationToken token)
    {
        string stage =
            w.Round != 0 ? "逐文件复核"
            : w.Hash == null ? "建立校验记录"
            : "核对变动";
        var path = Path.Combine(settings.Root, w.Path);
        long read = 0,
            size = 0;
        void Show() => activity = new(stage, w.Path, read, size, gate.Load);
        async ValueTask Point(CancellationToken ct)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (paused || Volatile.Read(ref watchEvents.Rescan) != 0)
                    throw new WorkInterruptedException();
                if (attachedRootId != null && (Environment.TickCount64 >= nextOnline
                    || Interlocked.Exchange(ref checkVolume, 0) != 0))
                {
                    CheckAttachedRoot();
                    nextOnline = Environment.TickCount64 + SubfolderPollMs;
                }
                if (!await IsReady())
                {
                    activity = new("等待磁盘空闲", w.Path, read, size, gate.Load, IdleRemaining: gate.IdleRemaining);
                    await Task.Delay(350, ct);
                    continue;
                }
                Show();
                return;
            }
            async ValueTask<bool> IsReady()
            {
                // Counter failures are a device state, not evidence that a file is corrupt.
                try
                {
                    return await gate.Ready(ct);
                }
                catch (Exception e) when (FileError(e))
                {
                    throw new InvalidOperationException("磁盘负载暂不可用 · " + e.Message, e);
                }
            }
        }
        Show();
        string state,
            detail = "";
        string? digest = null;
        (long Change, long Size, string Id)? observation = null;
        (long Birth, uint Links)? identity = null;
        long? lastWrite = null;
        long bytes = 0;
        var sample = new ContentSample(w);
        try
        {
            void Progress(long n, long s) { read = n; size = s; Show(); }
            (digest, bytes) = await ContentReader.Hash(path, settings.Volume, Point, Progress, token,
                verifiedStamp: stamp => observation = stamp,
                verifiedIdentity: stableIdentity ? guard => identity = guard : null,
                verifiedLastWrite: useFolderInventory ? modified => lastWrite = modified : null,
                sample: sample);
            CheckAttachedRoot();
            if (w.Hash == null) w = db.ApplyCopyReference(w);
            if (w.Hash == null && identity is { } g && observation is { } s)
                w = db.MatchMovedFile(w, s.Id, g);
            state = w.Hash == null || digest == w.Hash ? "ok" : "changed";
            if (state == "changed")
            {
                detail = "实测 SHA-256 与已保存的校验值不同";
                if (settings.Review is ReviewMode.Standard or ReviewMode.Strict &&
                    !(sample.Prefix == w.Hash && Catalog.IsLog(w.Path)) && digest != null)
                {
                    if (db.AlreadyConfirmed(w, digest, out string evidence))
                        detail = evidence;
                    else
                    {
                        // A second open still obeys pause, cancellation, the idle gate and root binding.
                        // Discard the first read if confirmation fails or sees a different object.
                        var first = (digest, bytes, observation, identity, lastWrite);
                        digest = null;
                        observation = null;
                        identity = null;
                        lastWrite = null;
                        sample = new ContentSample(w);
                        read = size = 0;
                        (digest, bytes) = await ContentReader.Hash(path, settings.Volume, Point, Progress, token,
                            verifiedStamp: stamp => observation = stamp,
                            verifiedIdentity: stableIdentity ? guard => identity = guard : null,
                            verifiedLastWrite: useFolderInventory ? modified => lastWrite = modified : null,
                            sample: sample);
                        CheckAttachedRoot();
                        if (first != (digest, bytes, observation, identity, lastWrite))
                            throw new UnstableFileException();
                        detail = stableIdentity && JournalActive && observation is { } prior && db.SameObservation(w, prior)
                            ? Catalog.SuspectedDamage : Catalog.RepeatedMismatch;
                    }
                }
            }
        }
        catch (UnstableFileException)
        {
            state = "unstable";
            detail = "文件仍在写入，稍后重试";
        }
        catch (FileNotFoundException)
        {
            state = "missing";
            detail = "原路径已不存在，可能已移动或删除";
        }
        catch (DirectoryNotFoundException)
        {
            state = "missing";
            detail = "上级目录已移动或删除";
        }
        catch (Exception e) when (FileError(e))
        {
            state = "error";
            detail = e.Message;
            diagnostics?.Error("file.readError", e);
        }
        if (state is "missing" or "unstable" or "error")
        {
            observation = null;
            identity = null;
            digest = null;
            bytes = 0;
        }
        if (state != "ok")
        {
            if (!Online()) throw new DriveNotFoundException("原卷已离线，进度已保留");
            CheckAttachedRoot();
        }
        if (state == "missing" && w.Hash == null)
        {
            db.DropUnregistered(w);
            return;
        }
        if (state == "missing") detail = db.MissingDetail(w.Path, detail);
        db.Record(w, state, detail, digest, bytes, observation, identity, lastWrite, sample);
        if (digest != null)
        {
            Interlocked.Increment(ref filesChecked);
            Interlocked.Add(ref bytesChecked, bytes);
        }
        switch (state)
        {
            case "changed": Interlocked.Increment(ref changedChecks); break;
            case "missing": Interlocked.Increment(ref missingChecks); break;
            case "error": Interlocked.Increment(ref errorChecks); break;
            case "unstable": Interlocked.Increment(ref deferredChecks); break;
        }
        diagnostics?.FileTrace("file.result", w.Path, result: state);
    }

    public ValueTask DisposeAsync()
    {
        lock (lifetime)
            return new(disposal ??= StopAndRelease());
    }

    async Task StopAndRelease()
    {
        stop.Cancel();
        try
        {
            if (worker != null) await worker.ConfigureAwait(false);
        }
        finally
        {
            stop.Dispose();
            db.Dispose();
        }
    }
}

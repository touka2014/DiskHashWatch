using System.IO;
using System.Reflection;
using DiskHashWatch;

internal static partial class Program
{
    static async Task RootReplacement()
    {
        string parent = Directory.CreateDirectory(Path.Combine(workspace, "root-swap")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(parent, "watched")).FullName;
        string incoming = Directory.CreateDirectory(Path.Combine(parent, "incoming")).FullName;
        string retired = Path.Combine(parent, "retired");
        string home = Path.Combine(parent, "state");
        var settings = Settings.Bind(root, new Settings { Review = ReviewMode.Custom, QuietSeconds = 1, IdleSeconds = 1, Weekly = false });
        settings.Save(home);
        File.WriteAllText(Path.Combine(root, "same.txt"), "AAAA");
        File.WriteAllText(Path.Combine(root, "old.txt"), "old");
        File.WriteAllText(Path.Combine(incoming, "same.txt"), "BBBB");
        File.WriteAllText(Path.Combine(incoming, "first.txt"), "first");
        int subscribed = 0;
        FileSystemWatcher? originalWatcher = null;
        var gate = new SwitchGate { Allow = true };
        await using (var engine = new MonitorEngine(settings, home, () => gate, startImmediately: false)
        {
            CreateWatcher = path =>
            {
                Interlocked.Increment(ref subscribed);
                var watcher = new FileSystemWatcher(path);
                originalWatcher ??= watcher;
                return watcher;
            }
        })
        {
            engine.Start();
            await Wait(() => engine.Activity.Stage == "监听中" && engine.Data.ReadSummary().Files == 2, engine);
            engine.Pause(true);
            await Wait(() => engine.Activity.Stage == "已暂停", engine);
            Directory.Move(root, retired);
            Directory.Move(incoming, root);
            engine.NotifyVolumeChange();
            await Task.Delay(800);
            engine.NotifyVolumeChange();
            engine.Pause(false);
            try
            {
                await Wait(() => Volatile.Read(ref subscribed) >= 2 && engine.Activity.Stage == "监听中"
                    && engine.Data.ReadSummary().Files == 3, engine, 12);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Replacement after two online checks: watcher creations={subscribed}, "
                    + $"first.txt known={engine.Data.Known("first.txt")}", ex);
            }
            var findings = engine.Data.Findings();
            Check(findings.Any(f => f.Path == "same.txt" && f.State == "changed"
                    && f.Expected == Sha("AAAA") && f.Actual == Sha("BBBB"))
                && findings.Any(f => f.Path == "old.txt" && f.State == "missing" && f.Expected == Sha("old")),
                "same-volume root replacement rechecks the original hashes and reports the missing original");
            Check(engine.Data.ReadFiles("first.txt", "").Single().Expected == Sha("first"),
                "replacement inventory hashes a file already present at the new root");
            File.WriteAllText(Path.Combine(root, "later.txt"), "later");
            await Wait(() => engine.Data.ReadFiles("later.txt", "").SingleOrDefault()?.Expected == Sha("later"), engine);
            Check(engine.WatchingDirectory, "the rebound watcher discovers a later write without another inventory request");
            engine.Pause(true);
            await Wait(() => engine.Activity.Stage == "已暂停" && engine.Data.Meta("paused") == "1", engine);
            // Deliver a delayed callback from the disposed watcher, followed by a real
            // write to the replacement. Pausing lets us inspect the committed queue.
            typeof(FileSystemWatcher).GetMethod("OnChanged", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(originalWatcher, [new FileSystemEventArgs(WatcherChangeTypes.Changed, root, "same.txt")]);
            File.WriteAllText(Path.Combine(root, "pause-marker.txt"), "marker");
            await Wait(() => engine.Data.Known("pause-marker.txt"), engine);
            Check(engine.Data.ReadFiles("same.txt", "").Single() is { Pending: false }
                && engine.Data.ReadFiles("pause-marker.txt", "").Single() is { Expected: null, Pending: true },
                "delayed events from the retired watcher are ignored while the active watcher queues paused writes");
        }
        await using var reopened = new MonitorEngine(Settings.Load(home), home, () => gate, startImmediately: false);
        Check(reopened.Paused && reopened.Data.Findings().Any(f => f.Path == "same.txt" && f.Expected == Sha("AAAA"))
            && reopened.Data.ReadFiles("later.txt", "").SingleOrDefault()?.Expected == Sha("later"),
            "restarting the saved monitor after root replacement reopens its original catalog and pause state");
        reopened.Start();
        await Wait(() => reopened.Activity.Stage == "已暂停", reopened);
        string third = Directory.CreateDirectory(Path.Combine(parent, "third")).FullName;
        File.WriteAllText(Path.Combine(third, "while-paused.txt"), "third");
        Directory.Move(root, Path.Combine(parent, "retired-again"));
        Directory.Move(third, root);
        // Renaming a subfolder generates no device-arrival message. Let the normal
        // online poll detect this replacement while verification stays paused.
        string currentId = Native.RootFileId(root, settings.Volume);
        await Wait(() => reopened.Data.Meta(Catalog.WatchScope) == currentId && reopened.WatchingDirectory, reopened, 25);
        Check(reopened.Paused && reopened.Data.Meta("watchGap") == "1"
            && reopened.Data.ReadFiles("while-paused.txt", "").SingleOrDefault()?.Expected == null,
            "an unsignalled second replacement is detected and its recovery persists while hashing stays paused");
        reopened.Pause(false);
        await Wait(() => reopened.Data.ReadFiles("while-paused.txt", "").SingleOrDefault()?.Expected == Sha("third"), reopened);
        Check(reopened.Data.Findings().Any(f => f.Path == "same.txt" && f.Expected == Sha("AAAA")),
            "resuming after an unsignalled swap inventories the latest directory and retains the original digest");
    }
}

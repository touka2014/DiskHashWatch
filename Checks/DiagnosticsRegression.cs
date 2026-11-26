using System.IO;
using System.Text.Json;
using DiskHashWatch;

internal static class DiagnosticsRegression
{
    sealed class IdleGate : IReadGate
    {
        public int Load => 0;
        public ValueTask<bool> Ready(CancellationToken token) => ValueTask.FromResult(true);
        public void Dispose() { }
    }

    public static async Task RunAsync(string workspace, Action<bool, string> check)
    {
        string home = Path.Combine(workspace, "diagnostic-state");
        string root = Directory.CreateDirectory(Path.Combine(workspace, "diagnostic-root")).FullName;
        const string privateFile = "private-unlogged-name.txt";
        const string detailedFile = "traced-file.txt";
        var settings = Settings.Bind(root, new Settings { QuietSeconds = 1, Weekly = false });
        string privateContent = "private-test-file-contents";
        File.WriteAllText(Path.Combine(root, privateFile), privateContent);
        await using (var log = new RuntimeDiagnostics(home))
        {
            await using var engine = new MonitorEngine(settings, home, () => new IdleGate(), diagnostics: log);
            await WaitFor(() => engine.Activity.Stage == "监听中" && engine.Data.ReadSummary() is { Files: 1, Pending: 0 });
            log.Error("test.error", new IOException(Path.Combine(root, privateFile)));
            log.Error("test.error", new IOException(Path.Combine(root, privateFile)));
            log.SetDetailed(true);
            File.WriteAllText(Path.Combine(root, detailedFile), privateContent);
            await WaitFor(() => engine.Activity.Stage == "监听中" && engine.Data.ReadSummary() is { Files: 2, Pending: 0 });
            engine.ReportHealth();
        }
        string file = Path.Combine(home, "diagnostics", "monitor.jsonl");
        var lines = File.ReadAllLines(file).Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToList();
        bool Has(string kind) => lines.Any(l => l.GetProperty("event").GetString() == kind);
        var raw = File.ReadAllText(file);
        check(Has("session.start") && Has("watch.attached") && Has("inventory.end") && Has("monitor.health")
            && Has("monitor.stop") && Has("session.stop"), "diagnostics capture lifecycle, watcher, inventory and health");
        check(lines.Count(l => l.GetProperty("event").GetString() == "test.error") == 1
            && !raw.Contains(privateFile) && !raw.Contains(privateContent)
            && !raw.Contains(Path.GetFileName(root)) && raw.Contains(detailedFile),
            "diagnostics suppress repeated errors and keep paths private until explicitly enabled");
        await using (var fresh = new RuntimeDiagnostics(home))
            check(!fresh.Detailed, "detailed path tracing resets on restart");
        await TimedTrace(Path.Combine(workspace, "timed-path-trace"), check);

        string rotationHome = Path.Combine(workspace, "diagnostics-rotation");
        await using (var log = new RuntimeDiagnostics(rotationHome, 1024, 256))
            for (int i = 0; i < 100; i++) log.Write("fixture.event", new { sequence = i });
        var files = Directory.GetFiles(Path.Combine(rotationHome, "diagnostics"));
        check(files.Length == 4 && files.All(f => new FileInfo(f).Length <= 1024)
            && files.SelectMany(File.ReadLines).All(s => JsonSerializer.Deserialize<JsonElement>(s).TryGetProperty("event", out _)),
            "rotating diagnostic logs preserve four size-bounded readable JSONL files");
        string unavailable = Path.Combine(workspace, "diagnostic-directory-blocked");
        File.WriteAllText(unavailable, "fixture");
        await using (var log = new RuntimeDiagnostics(unavailable))
            log.Error("test.error", new IOException("fixture"));
        check(File.ReadAllText(unavailable) == "fixture", "unwritable log directory leaves monitor and existing files intact");
    }

    static async Task TimedTrace(string home, Action<bool, string> check)
    {
        var clock = new TraceClock();
        await using (var log = new RuntimeDiagnostics(home, 1 << 20, 256, clock))
        {
            log.FileTrace("watch.created", "before-start.txt");
            log.StartPathTrace();
            var originalDeadline = log.DetailedUntil;
            clock.Advance(TimeSpan.FromMinutes(3));
            log.StartPathTrace();
            check(originalDeadline == clock.GetUtcNow().AddMinutes(7) && log.DetailedUntil == originalDeadline,
                "starting an active trace preserves its original ten-minute deadline");
            log.FileTrace("watch.created", "while-enabled.txt");
            log.StopPathTrace();
            log.StopPathTrace();
            log.FileTrace("watch.created", "after-stop.txt");
            check(log.DetailedUntil == null && !clock.Timer.Armed, "stopping a trace disarms it immediately");

            log.StartPathTrace();
            clock.Advance(TimeSpan.FromMinutes(1));
            clock.Timer.Fire(); // Simulate a stale callback from the previous run.
            check(log.Detailed && clock.Timer.NextDelay == TimeSpan.FromMinutes(9),
                "a delayed callback cannot stop a newer trace");
            clock.Advance(TimeSpan.FromMinutes(9));
            clock.Timer.Fire();
            log.Write("test.afterIdleExpiry");
            log.FileTrace("watch.created", "after-timeout.txt");

            log.StartPathTrace();
            clock.Advance(TimeSpan.FromMinutes(10)); // Timer worker has not run yet.
            log.FileTrace("watch.created", "at-deadline.txt");
            check(!log.Detailed, "a path arriving at expiration is excluded even before the timer callback");
            log.StartPathTrace();
            log.FileTrace("watch.created", "restarted-trace.txt");
        }
        var lines = File.ReadAllLines(Path.Combine(home, "diagnostics", "monitor.jsonl"));
        var events = lines.Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToList();
        int FirstEvent(string name) => events.FindIndex(e => e.GetProperty("event").GetString() == name);
        int firstExpiry = events.FindIndex(e => e.GetProperty("event").GetString() == "trace.setting"
            && e.GetProperty("data").TryGetProperty("reason", out var reason) && reason.GetString() == "expired");
        check(firstExpiry >= 0 && firstExpiry < FirstEvent("test.afterIdleExpiry") && !clock.Timer.Armed,
            "an idle trace writes its expiration without UI activity and shutdown disarms the timer");
        var raw = string.Join('\n', lines);
        check(raw.Contains("while-enabled.txt") && raw.Contains("restarted-trace.txt")
            && !raw.Contains("before-start.txt") && !raw.Contains("after-stop.txt")
            && !raw.Contains("after-timeout.txt") && !raw.Contains("at-deadline.txt"),
            "only paths observed during an explicit trace window reach the log");
    }

    sealed class TraceClock : TimeProvider
    {
        TimeSpan elapsed;
        public TraceTimer Timer { get; private set; } = null!;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => elapsed.Ticks;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch + elapsed;
        public void Advance(TimeSpan interval) => elapsed += interval;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => Timer = new TraceTimer(callback, state, dueTime);
    }

    sealed class TraceTimer(TimerCallback callback, object? state, TimeSpan dueTime) : ITimer
    {
        public TimeSpan NextDelay { get; private set; } = dueTime;
        public bool Armed => NextDelay != Timeout.InfiniteTimeSpan;
        public bool Change(TimeSpan due, TimeSpan period) { NextDelay = due; return true; }
        public void Fire() => callback(state);
        public void Dispose() => NextDelay = Timeout.InfiniteTimeSpan;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }

    static async Task WaitFor(Func<bool> condition)
    {
        long timeout = Environment.TickCount64 + 20000;
        while (!condition())
        {
            if (Environment.TickCount64 >= timeout) throw new TimeoutException("diagnostic test monitor");
            await Task.Delay(50);
        }
    }
}

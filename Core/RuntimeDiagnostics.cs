using System.ComponentModel;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;

namespace DiskHashWatch;

/// <summary>Local, bounded JSONL diagnostics for one running desktop session.</summary>
public sealed class RuntimeDiagnostics : IAsyncDisposable
{
    const int Archives = 3;
    readonly long maxBytes;
    readonly Channel<Entry> queue;
    readonly Task writer;
    readonly string session = Guid.NewGuid().ToString("N");
    public static readonly TimeSpan PathTraceDuration = TimeSpan.FromMinutes(10);
    readonly object traceLock = new();
    readonly TimeProvider clock;
    readonly ITimer traceTimer;
    DateTimeOffset? traceUntil;
    long traceStarted;
    long dropped;
    bool closed;
    readonly object errorsLock = new();
    readonly Dictionary<string, long> errorTimes = new();
    readonly record struct Entry(DateTimeOffset Utc, string Event, object? Data);

    public string Folder { get; }
    public bool Detailed => DetailedUntil.HasValue;
    public DateTimeOffset? DetailedUntil
    {
        get
        {
            lock (traceLock)
            {
                ExpireTraceIfDue();
                return traceUntil;
            }
        }
    }

    public RuntimeDiagnostics(string home) : this(home, 1 << 20, 512) { }

    internal RuntimeDiagnostics(string home, long maxBytes, int capacity, TimeProvider? clock = null)
    {
        Folder = Path.Combine(home, "diagnostics");
        this.maxBytes = maxBytes;
        this.clock = clock ?? TimeProvider.System;
        traceTimer = this.clock.CreateTimer(_ => OnTraceTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        queue = Channel.CreateBounded<Entry>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        writer = Task.Run(WriteLoop);
        Write("session.start", new { version = typeof(RuntimeDiagnostics).Assembly.GetName().Version?.ToString(),
            pid = Environment.ProcessId, runtime = Environment.Version.ToString() });
    }

    public void StartPathTrace()
    {
        lock (traceLock)
        {
            ExpireTraceIfDue();
            if (closed || traceUntil.HasValue) return;
            traceStarted = clock.GetTimestamp();
            traceUntil = clock.GetUtcNow() + PathTraceDuration;
            traceTimer.Change(PathTraceDuration, Timeout.InfiniteTimeSpan);
            Write("trace.setting", new { includeRelativePaths = true, untilUtc = traceUntil });
        }
    }

    public void StopPathTrace()
    {
        lock (traceLock) EndTrace("stopped");
    }

    // Keep the public entry point used by earlier desktop clients on the same timer.
    public void SetDetailed(bool enabled)
    {
        if (enabled) StartPathTrace();
        else StopPathTrace();
    }

    void EndTrace(string reason)
    {
        if (!traceUntil.HasValue) return;
        traceUntil = null;
        traceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Write("trace.setting", new { includeRelativePaths = false, reason });
    }

    TimeSpan ExpireTraceIfDue()
    {
        if (traceUntil is not { } until) return TimeSpan.Zero;
        // Elapsed time covers a system clock adjustment. UTC also covers sleep.
        var elapsedRemaining = PathTraceDuration - clock.GetElapsedTime(traceStarted);
        var wallRemaining = until - clock.GetUtcNow();
        var remaining = elapsedRemaining < wallRemaining ? elapsedRemaining : wallRemaining;
        if (remaining <= TimeSpan.Zero) EndTrace("expired");
        return remaining;
    }

    void OnTraceTimer()
    {
        lock (traceLock)
        {
            // A callback queued before a stop/restart may belong to the previous window.
            var remaining = ExpireTraceIfDue();
            if (remaining > TimeSpan.Zero)
                traceTimer.Change(remaining < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : remaining,
                    Timeout.InfiniteTimeSpan);
        }
    }

    internal void Write(string name, object? data = null)
    {
        if (!queue.Writer.TryWrite(new(clock.GetUtcNow(), name, data)))
            Interlocked.Increment(ref dropped);
    }

    internal void FileTrace(string name, string relativePath, string? oldPath = null, string? result = null)
    {
        // The deadline and the enqueue share a lock with StopPathTrace, so a
        // worker cannot pass an earlier enable check and write a path after stop.
        lock (traceLock)
        {
            ExpireTraceIfDue();
            if (!traceUntil.HasValue) return;
            Write(name, new { path = Limit(relativePath), oldPath = Limit(oldPath), result });
        }
        static string? Limit(string? path)
        {
            if (path == null || Path.IsPathRooted(path) || path == ".." || path.StartsWith(@"..\")
                || path.StartsWith("../")) return null;
            return path.Length > 1024 ? path[..1024] + "…" : path;
        }
    }

    // Error messages and stacks may contain absolute paths. Emit structured codes and
    // the failing method instead. A repeating offline device cannot flood the logs.
    public void Error(string operation, Exception error)
    {
        var cause = error.GetBaseException();
        var code = cause switch
        {
            SqliteException sqlite => sqlite.SqliteExtendedErrorCode,
            Win32Exception windows => windows.NativeErrorCode,
            _ => cause.HResult,
        };
        lock (errorsLock)
        {
            var now = Environment.TickCount64;
            if (errorTimes.TryGetValue(operation, out var previous) && now - previous < 60_000)
                return;
            errorTimes[operation] = now;
        }
        Write(operation, new { type = cause.GetType().Name, code, method = cause.TargetSite?.Name });
    }

    async Task WriteLoop()
    {
        string active = Path.Combine(Folder, "monitor.jsonl");
        long retryAfter = 0;
        await foreach (var first in queue.Reader.ReadAllAsync())
        {
            // The await-foreach processes single entries even between bursts. Open
            // once per drained batch, close promptly for readers and rollover.
            var item = first;
            if (Environment.TickCount64 < retryAfter)
            {
                Interlocked.Increment(ref dropped);
                continue;
            }
            FileStream? output = null;
            try
            {
                Directory.CreateDirectory(Folder);
                do
                {
                    long missed = Interlocked.Exchange(ref dropped, 0);
                    if (missed > 0)
                        Append(new(DateTimeOffset.UtcNow, "diagnostics.dropped", new { count = missed }));
                    Append(item);
                } while (queue.Reader.TryRead(out item));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Interlocked.Increment(ref dropped);
                retryAfter = Environment.TickCount64 + 60_000;
            }
            finally
            {
                try { output?.Dispose(); }
                catch (IOException) { Interlocked.Increment(ref dropped); }
            }

            void Append(Entry entry)
            {
                var line = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    utc = entry.Utc, session, @event = entry.Event, data = entry.Data
                });
                output ??= Open();
                if (output.Length != 0 && output.Length + line.Length + 1 > maxBytes)
                {
                    output.Dispose();
                    output = null;
                    for (var i = Archives; i > 0; i--)
                    {
                        string previous = i == 1 ? active : active + "." + (i - 1);
                        if (File.Exists(previous)) File.Move(previous, active + "." + i, true);
                    }
                    output = Open();
                }
                output.Write(line);
                output.WriteByte((byte)'\n');
            }

            FileStream Open() => new(active, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (traceLock)
        {
            if (!closed)
            {
                closed = true;
                EndTrace("sessionEnd");
                traceTimer.Dispose();
                Write("session.stop");
                queue.Writer.TryComplete();
            }
        }
        await writer.ConfigureAwait(false);
    }
}

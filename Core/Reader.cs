using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace DiskHashWatch;

public interface IReadGate : IDisposable
{
    int Load { get; }
    int? IdleRemaining => null;
    ValueTask<bool> Ready(CancellationToken token);
}

public sealed class DiskGate(Settings settings, bool usePerformanceCounters = false) : IReadGate
{
    SafeFileHandle? counter;
    PerformanceCounter? fallback;
    bool perflib = usePerformanceCounters;
    long quietSince,
        leaseEnds,
        lastSample;
    public int Load { get; private set; } = -1;
    public int? IdleRemaining { get; private set; }

    public async ValueTask<bool> Ready(CancellationToken token)
    {
        if (Environment.TickCount64 < leaseEnds)
            return true;
        if (Environment.TickCount64 - lastSample > 7500)
            quietSince = 0;
        try
        {
            int busy;
            long queue;
            if (!perflib)
            {
                try
                {
                    counter ??= Native.OpenCounter(Native.DiskNumber(settings.Root));
                    var a = Native.Counter(counter);
                    // The worker issues no reads during sampling, so it does not mistake its own I/O for foreground activity.
                    await Task.Delay(650, token);
                    var b = Native.Counter(counter);
                    long elapsed = b.Time - a.Time;
                    if (elapsed <= 0 || b.Idle < a.Idle)
                        throw new IOException("磁盘计数器采样无效。");
                    busy = (int)
                        Math.Clamp(
                            Math.Round(100.0 * (1 - (double)(b.Idle - a.Idle) / elapsed)),
                            0,
                            100
                        );
                    queue = b.Queue;
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
                {
                    counter?.Dispose();
                    counter = null;
                    perflib = true;
                    (busy, queue) = await Fallback(token);
                }
            }
            else
                (busy, queue) = await Fallback(token);
            Load = busy;
            var now = Environment.TickCount64;
            lastSample = now;
            if (Load > settings.BusyLimit || queue > 1)
            {
                quietSince = 0;
                IdleRemaining = settings.IdleSeconds;
                return false;
            }
            if (quietSince == 0)
                quietSince = now - 650;
            IdleRemaining = (int)Math.Max(0, settings.IdleSeconds - (now - quietSince) / 1000);
            if (now - quietSince < settings.IdleSeconds * 1000L)
                return false;
            leaseEnds = now + 4500;
            return true;
        }
        catch
        {
            counter?.Dispose();
            counter = null;
            fallback?.Dispose();
            fallback = null;
            quietSince = 0;
            leaseEnds = 0;
            Load = -1;
            IdleRemaining = null;
            throw;
        }
    }

    Task<(int Busy, long Queue)> Fallback(CancellationToken token) =>
        (fallback ??= new PerformanceCounter(settings.Root)).Sample(token);

    public void Dispose()
    {
        counter?.Dispose();
        fallback?.Dispose();
    }
}

public sealed class UnstableFileException : IOException { }

public sealed class WorkInterruptedException : Exception { }

public static class ContentReader
{
    // FILE_FLAG_NO_BUFFERING is supported by File.OpenHandle on Windows.
    const FileOptions NoBuffering = (FileOptions)0x20000000;
    const int BlockSize = 1024 * 1024;
    static byte[]? spareBuffer;

    public static async Task<(string Hash, long Bytes)> Hash(
        string path,
        string expectedVolume,
        Func<CancellationToken, ValueTask> checkpoint,
        Action<long, long> progress,
        CancellationToken token,
        Action<(long Change, long Size, string Id)>? verifiedStamp = null,
        Action<(long Birth, uint Links)>? verifiedIdentity = null,
        Action<long>? verifiedLastWrite = null,
        ContentSample? sample = null
    )
    {
        token.ThrowIfCancellationRequested();
        FolderAccess.RequireWindowsBinding(path, expectedVolume);
        if (!FolderAccess.IsLocalDrivePath(path)) throw new DriveNotFoundException("等待原监控卷重新连接");
        try
        {
            // Only the two metadata probes deny writers. The data handle permits ordinary file activity.
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                NoBuffering | FileOptions.Asynchronous | FileOptions.SequentialScan);
            Native.CheckLocation(handle, path, expectedVolume);
            Native.PreferBackgroundReads(handle);
            var before = Native.Stamp(handle, out long lastWrite);
            using var weakGuard = before.Id.StartsWith("weak:", StringComparison.Ordinal)
                ? File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read)
                : null;
            if (weakGuard != null && Native.Stamp(weakGuard) != before) throw new UnstableFileException();
            CheckStable(path, before);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sample?.Begin(before.Size);
            if (before.Size > 0)
            {
                var storage = Interlocked.Exchange(ref spareBuffer, null)
                    ?? GC.AllocateUninitializedArray<byte>(BlockSize * 2 - 1, pinned: true);
                try
                {
                    // Offsets, requested lengths and buffer addresses are sector aligned, including
                    // the last request. Only the bytes actually belonging to the file enter SHA-256.
                    long address = Marshal.UnsafeAddrOfPinnedArrayElement(storage, 0).ToInt64();
                    var block = storage.AsMemory((int)(-address & (BlockSize - 1)), BlockSize);
                    long total = 0;
                    long last = Environment.TickCount64;
                    while (total < before.Size)
                    {
                        int count = await RandomAccess.ReadAsync(handle, block, total, token);
                        if (count != Math.Min(BlockSize, before.Size - total))
                            throw new UnstableFileException();
                        if (sample == null) sha.AppendData(block.Span[..count]);
                        else sample.Append(sha, block.Span[..count], total);
                        total += count;
                        if (Environment.TickCount64 - last < 450)
                            continue;
                        progress(total, before.Size);
                        await checkpoint(token);
                        last = Environment.TickCount64;
                    }
                }
                finally
                {
                    Interlocked.CompareExchange(ref spareBuffer, storage, null);
                }
            }
            CheckStable(path, before);
            if (before != Native.Stamp(handle, out long finalLastWrite) || lastWrite != finalLastWrite)
                throw new UnstableFileException();
            if (verifiedIdentity != null && Native.IdentityGuard(handle) is { } guard)
                verifiedIdentity(guard);
            verifiedStamp?.Invoke(before);
            verifiedLastWrite?.Invoke(lastWrite);
            progress(before.Size, before.Size);
            string digest = Convert.ToHexStringLower(sha.GetHashAndReset());
            sample?.Finish(digest);
            return (digest, before.Size);
        }
        catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33)
        {
            // Both the initial open and a later probe/read can race a writer's sharing or byte-range lock.
            throw new UnstableFileException();
        }
        catch (IOException e) when ((e.HResult & 0xffff) is 1 or 50 or 87)
        {
            throw new IOException("无缓存读取不可用 · " + e.Message, e);
        }
    }

    static void CheckStable(string path, (long Change, long Size, string Id) stamp)
    {
        using var probe = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (Native.Stamp(probe) != stamp)
            throw new UnstableFileException();
    }
}

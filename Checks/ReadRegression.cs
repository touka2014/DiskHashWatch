using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DiskHashWatch;
using Microsoft.Win32.SafeHandles;

internal static class ReadRegression
{
    static Task<(string Hash, long Bytes)> Read(string path, string volume, CancellationToken token = default) =>
        ContentReader.Hash(path, volume, _ => ValueTask.CompletedTask, (_, _) => { }, token);

    public static async Task Run(string workspace, Action<bool, string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(workspace, "read-cases")).FullName;
        var volume = Native.VolumeId(root);
        int[] sizes = [0, 1, 511, 512, 4095, 4096, 1048575, 1048576, 1048577, 2097191];
        var results = await Task.WhenAll(sizes.Select(async size =>
        {
            string path = Path.Combine(root, size + ".bin");
            var bytes = RandomNumberGenerator.GetBytes(size);
            await File.WriteAllBytesAsync(path, bytes);
            var result = await Read(path, volume);
            return result.Bytes == size && result.Hash == Convert.ToHexStringLower(SHA256.HashData(bytes));
        }));
        check(results.All(matches => matches), "uncached SHA-256 handles zero bytes, sector and block boundaries, and concurrent readers");

        var locked = Path.Combine(root, "exclusive.bin");
        using (File.Open(locked, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            bool busy = false;
            try { await Read(locked, volume); }
            catch (UnstableFileException) { busy = true; }
            check(busy, "exclusive writer at the initial open is classified as an unstable file");
        }
        var data = RandomNumberGenerator.GetBytes(32 * 1024 * 1024);
        var sample = Path.Combine(root, "warm.bin");
        using (var file = File.Create(sample)) { file.Write(data); file.Flush(true); }
        _ = await File.ReadAllBytesAsync(sample); // deliberately populate the Windows file cache
        using var counter = Native.OpenCounter(Native.DiskNumber(root));
        long before = BytesRead(counter);
        var direct = await Read(sample, volume);
        long deviceBytes = BytesRead(counter) - before;
        check(direct.Hash == Convert.ToHexStringLower(SHA256.HashData(data)), "warm-file reread matches the independent digest");
        // A disk-wide counter can include unrelated I/O. The direct handle and buffer are
        // validated separately by the aligned/unaligned end-of-file cases above.
        Console.WriteLine($"INFO warm-file verification: {direct.Bytes:N0} bytes hashed; physical disk reported {deviceBytes:N0} bytes read");
        if ((File.GetAttributes(sample) & (FileAttributes.Compressed | FileAttributes.SparseFile)) == 0)
            check(deviceBytes >= data.Length, "a warm ordinary test file generates disk reads on this host");
    }

    static long BytesRead(SafeFileHandle disk)
    {
        byte[] data = new byte[88];
        if (!DeviceIoControl(disk, 0x70020, IntPtr.Zero, 0, data, data.Length, out int length, IntPtr.Zero) || length < 64)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return BitConverter.ToInt64(data);
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle disk, uint code, IntPtr input, int inputSize,
        [Out] byte[] output, int outputSize, out int bytes, IntPtr overlapped);
}

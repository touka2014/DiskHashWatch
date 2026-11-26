using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DiskHashWatch;

// Per-instance PDH counters provide a non-raw-device fallback on installations with restricted device handles.
internal sealed class PerformanceCounter : IDisposable
{
    readonly string letter;
    readonly int? disk;
    IntPtr query,
        idle,
        queue;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(
        IntPtr query,
        string path,
        IntPtr user,
        out IntPtr counter
    );

    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArrayW(
        IntPtr counter,
        uint format,
        ref uint size,
        out uint items,
        IntPtr data
    );

    [StructLayout(LayoutKind.Sequential)]
    struct Item
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    static void Check(uint status)
    {
        if (status != 0)
            throw new IOException($"Windows 性能计数器不可用 (0x{status:X8})");
    }

    public PerformanceCounter(string root)
    {
        letter = Path.GetPathRoot(root)!.TrimEnd('\\');
        try
        {
            disk = Native.DiskNumber(root);
        }
        catch (Win32Exception)
        {
            disk = null;
        }
        try
        {
            Check(PdhOpenQueryW(null, IntPtr.Zero, out query));
            Check(
                PdhAddEnglishCounterW(query, @"\PhysicalDisk(*)\% Idle Time", IntPtr.Zero, out idle)
            );
            Check(
                PdhAddEnglishCounterW(
                    query,
                    @"\PhysicalDisk(*)\Current Disk Queue Length",
                    IntPtr.Zero,
                    out queue
                )
            );
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    double Read(IntPtr counter)
    {
        const uint format = 0x200,
            more = 0x800007D2;
        uint length = 0;
        var rc = PdhGetFormattedCounterArrayW(counter, format, ref length, out _, IntPtr.Zero);
        if (rc != more)
            Check(rc);
        if (length == 0 || length > 16 * 1024 * 1024)
            throw new IOException("物理盘性能数据为空。");
        var data = Marshal.AllocHGlobal(checked((int)length));
        try
        {
            Check(PdhGetFormattedCounterArrayW(counter, format, ref length, out uint items, data));
            int bytes = Marshal.SizeOf<Item>();
            for (int i = 0; i < items; i++)
            {
                var item = Marshal.PtrToStructure<Item>(IntPtr.Add(data, checked(i * bytes)));
                string[] parts = (Marshal.PtrToStringUni(item.Name) ?? "").Split(
                    ' ',
                    StringSplitOptions.RemoveEmptyEntries
                );
                if (parts.Length == 0)
                    continue;
                bool match = disk.HasValue
                    ? parts[0] == disk.Value.ToString()
                    : parts.Contains(letter, StringComparer.OrdinalIgnoreCase);
                if (match)
                {
                    Check(item.Status <= 1 ? 0 : item.Status);
                    return item.Value;
                }
            }
            throw new IOException("无法定位监控卷对应的物理盘性能实例。");
        }
        finally
        {
            Marshal.FreeHGlobal(data);
        }
    }

    public async Task<(int Busy, long Queue)> Sample(CancellationToken token)
    {
        Check(PdhCollectQueryData(query));
        await Task.Delay(700, token);
        Check(PdhCollectQueryData(query));
        return ((int)Math.Clamp(Math.Round(100 - Read(idle)), 0, 100), (long)Read(queue));
    }

    public void Dispose()
    {
        if (query != IntPtr.Zero)
        {
            PdhCloseQuery(query);
            query = IntPtr.Zero;
        }
    }
}

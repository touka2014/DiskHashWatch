using System.ComponentModel;
using System.IO;

namespace DiskHashWatch;

internal sealed record LocalVolume(
    string Root,
    string VolumeLabel,
    string Format,
    long Total,
    long Free,
    int? DiskNumber,
    string GuidPath,
    string? Error,
    string Model = "",
    string Bus = "",
    string Media = ""
)
{
    public string Label => Error != null ? L.T("View.Unreadable") : VolumeLabel;
    public string Letter => Root.TrimEnd('\\');
    public bool CanMonitor => Error == null && FolderAccess.IsSupportedFileSystem(Format);
    public bool IsSsd => Media == "SSD";
    public bool IsHdd => Media == "HDD";
    public bool IsUsb => Media == "USB" || (Media.Length == 0 && Bus == "USB");
    public string MediaKind => Media.Length > 0 ? Media : (Bus == "USB" ? "USB" : "");
    public string MediaBadge => MediaKind.Length > 0 ? MediaKind : "—";
    public string MediaAndBus =>
        string.Join("  ·  ", new[] { MediaKind, CoreText.Display(Bus) }.Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
    public string DriveGlyph => IsSsd ? "\uE950" : IsUsb ? "\uE88E" : "\uEDA2";
    public string Disk => DiskNumber is { } number ? L.T("View.Disk", number) : "—";
    public string DeviceDescription =>
        string.Join("  ·  ", new[] { Disk, Model, CoreText.Display(Bus) }.Where(s => s.Length > 0));
    public string TotalText => Total > 0 ? Paths.Size(Total) : "—";
    public string FreeText => Total > 0 ? Paths.Size(Free) : "—";
    public double UsedPercent => Total > 0 ? 100.0 * (Total - Free) / Total : 0;
    public string Ratio => Total > 0 ? $"{UsedPercent:0}%" : "—";

    public static List<LocalVolume> Enumerate()
    {
        var volumes = new List<LocalVolume>();
        // Cache for this refresh. A later hot-plug may legitimately reuse the same disk number.
        var devices = new Dictionary<int, (string Model, string Bus, string Media)>();
        foreach (
            var d in DriveInfo.GetDrives().OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        )
        {
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable) || !d.IsReady)
                    continue;
                int? number = null;
                string id = "";
                try
                {
                    number = Native.DiskNumber(d.Name);
                }
                catch (Win32Exception) { }
                try
                {
                    id = Native.VolumeId(d.Name);
                }
                catch (Win32Exception) { }
                (string Model, string Bus, string Media) device = ("", "", "");
                if (number is int n && !devices.TryGetValue(n, out device))
                {
                    try
                    {
                        device = Native.StorageDescription(n);
                    }
                    catch (Exception ex)
                        when (ex is IOException or UnauthorizedAccessException or Win32Exception)
                    {
                        device = ("", "", "");
                    }
                    devices.Add(n, device);
                }
                volumes.Add(
                    new(
                        d.Name,
                        d.VolumeLabel,
                        d.DriveFormat,
                        d.TotalSize,
                        d.TotalFreeSpace,
                        number,
                        id,
                        null,
                        device.Model,
                        device.Bus,
                        device.Media
                    )
                );
            }
            catch (Exception ex)
                when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                volumes.Add(new(d.Name, "", "—", 0, 0, null, "", ex.Message));
            }
        }
        return volumes;
    }
}

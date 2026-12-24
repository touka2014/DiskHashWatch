using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;

namespace DiskHashWatch;

internal static class RemovalAudit
{
    internal static string? Match(string xml, string fullPath)
    {
        var data = XElement.Parse(xml).Descendants().Where(x => x.Name.LocalName == "Data").ToArray();
        string? Field(string key) => data.FirstOrDefault(x => (string?)x.Attribute("Name") == key)?.Value;
        if (Field("ObjectType") != "File" || Field("ObjectName") != fullPath ||
            Field("AccessMask") is not { } access || !access.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            || !uint.TryParse(access.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint mask)
            || (mask & 0x10000) == 0) return null;
        return Field("ProcessName") is { Length: > 0 } name ? name : null;
    }

    // Deliberately read-only. No policy changes, subscriptions or persisted process data.
    internal static string[] Read(string fullPath, long seconds)
    {
        if (seconds <= 0) return [];
        DateTime center = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
        string from = center.AddMinutes(-5).ToString("O", CultureInfo.InvariantCulture);
        string until = center.AddMinutes(5).ToString("O", CultureInfo.InvariantCulture);
        var query = new EventLogQuery("Security", PathType.LogName,
            $"*[System[EventID=4663 and TimeCreated[@SystemTime >= '{from}' and @SystemTime <= '{until}']]]");
        using var log = new EventLogReader(query);
        var results = new HashSet<string>();
        while (results.Count < 12 && log.ReadEvent() is { } record)
        {
            using (record)
                if (Match(record.ToXml(), fullPath) is { } process)
                    results.Add($"{record.TimeCreated:yyyy-MM-dd HH:mm:ss}  {process}");
        }
        return results.ToArray();
    }
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DiskHashWatch;

// Optional evidence from the same stable read. No second file open, and no document text in the catalog.
public sealed class ContentSample(Work work)
{
    byte[]? json;
    long boundary;
    internal string? Digest { get; private set; }
    internal string? Prefix { get; private set; }
    internal JsonProfile? Profile { get; private set; }

    internal void Begin(long size)
    {
        Digest = Prefix = null;
        Profile = null;
        boundary = work.Hash != null && work.BaselineBytes > 0 && work.BaselineBytes < size
            ? work.BaselineBytes : -1;
        json = size is > 0 and <= 8388608 && work.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? new byte[size] : null;
    }

    internal void Append(IncrementalHash sha, ReadOnlySpan<byte> bytes, long offset)
    {
        if (json != null) bytes.CopyTo(json.AsSpan((int)offset));
        if (boundary > offset && boundary <= offset + bytes.Length)
        {
            int n = (int)(boundary - offset);
            sha.AppendData(bytes[..n]);
            Prefix = Convert.ToHexStringLower(sha.GetCurrentHash());
            bytes = bytes[n..];
        }
        sha.AppendData(bytes);
    }

    internal void Finish(string digest)
    {
        Digest = digest;
        if (json == null) return;
        try { Profile = JsonProfile.Read(json); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            // Invalid JSON, including invalid Unicode, is still a valid hash input.
        }
        finally { json = null; }
    }
}

internal sealed record JsonProfile(string Kind, byte[] Entries)
{
    const int MaxEntries = 32768;

    public static JsonProfile? Read(byte[] data)
    {
        int skip = data.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        using var doc = JsonDocument.Parse(data.AsMemory(skip));
        var root = doc.RootElement;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        bool Add(string value) => ids.Count < MaxEntries && ids.Add(value);
        string kind;
        if (root.ValueKind == JsonValueKind.Object)
        {
            kind = "keys";
            foreach (var p in root.EnumerateObject())
                if (!Add(p.Name)) return null;
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            kind = "strings";
            foreach (var item in root.EnumerateArray())
                if (item.ValueKind != JsonValueKind.String || !Add(item.GetString()!)) return null;
        }
        else return null;
        var hashes = new byte[ids.Count * 32];
        int offset = 0;
        foreach (string id in ids)
        {
            SHA256.HashData(Encoding.UTF8.GetBytes(id), hashes.AsSpan(offset, 32));
            offset += 32;
        }
        return new(kind, hashes);
    }

    public (int? Added, int? Removed) Compare(string kind, byte[] baseline)
    {
        if (kind != Kind || baseline.Length % 32 != 0 || baseline.Length > MaxEntries * 32) return (null, null);
        var previous = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < baseline.Length; i += 32)
            if (!previous.Add(Convert.ToHexString(baseline, i, 32))) return (null, null);
        int added = 0;
        for (int i = 0; i < Entries.Length; i += 32)
            if (!previous.Remove(Convert.ToHexString(Entries, i, 32))) added++;
        return (added, previous.Count);
    }
}

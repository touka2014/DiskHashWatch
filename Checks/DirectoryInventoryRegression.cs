using System.IO;
using DiskHashWatch;

internal static class DirectoryInventoryRegression
{
    internal static void Run(string parent, Action<bool, string> check)
    {
        var root = Directory.CreateDirectory(Path.Combine(parent, "DHW-refs-prefetch-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            // More than one 64 KiB directory page, with non-ASCII and empty files.
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < 580; i++)
            {
                string name = $"目录项 {i:D4} — {new string('x', 40)}.dat";
                File.WriteAllBytes(Path.Combine(root, name), i == 0 ? [1, 2, 3] : []);
                names.Add(name);
            }
            Directory.CreateDirectory(Path.Combine(root, "下级目录"));
            var entries = DirectoryInventory.Read(root, true).ToList();
            var files = entries.Where(e => !e.Attributes.HasFlag(FileAttributes.Directory)).ToList();
            check(entries.Count == names.Count + 1 && files.Count == names.Count &&
                names.SetEquals(files.Select(e => Path.GetFileName(e.Path))), "extended directory pages enumerate every name once");
            var first = files.Single(e => e.FolderStamp?.Size == 3);
            using var handle = Native.OpenMetadata(first.Path);
            check(first.Stamp == Native.Stamp(handle) && first.Birth == Native.IdentityGuard(handle)?.Birth,
                "extended directory returns the same 128-bit identity, size and times as the file handle");
            var malformed = new byte[128];
            BitConverter.GetBytes(8).CopyTo(malformed, 0);
            bool rejected = false;
            try { _ = DirectoryInventory.DecodePage(root, "", malformed, malformed.Length).ToArray(); }
            catch (InvalidDataException) { rejected = true; }
            check(rejected, "invalid extended directory offset cannot truncate an inventory silently");
        }
        finally { Directory.Delete(root, true); }
    }
}

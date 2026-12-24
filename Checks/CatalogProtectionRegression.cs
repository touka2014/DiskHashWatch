using System.IO;
using DiskHashWatch;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    static async Task CatalogGuards()
    {
        var (options, home) = Sample("storage-guards");
        var selected = options.Database(home);
        await Inspect(home, "unavailable");
        Check(!File.Exists(selected), "inspecting an absent saved catalog never creates a replacement");
        string incomplete = Path.Combine(home, "incomplete.db");
        using (var raw = new SqliteConnection(Catalog.ConnectionString(incomplete, SqliteOpenMode.ReadWriteCreate)))
        {
            raw.Open();
            using var command = raw.CreateCommand();
            command.CommandText = "PRAGMA application_id=0x44485731; PRAGMA user_version=1; CREATE TABLE meta(k TEXT PRIMARY KEY,v TEXT);";
            command.ExecuteNonQuery();
        }
        byte[] prior = File.ReadAllBytes(incomplete);
        bool refused = false;
        try { using var broken = new Catalog(incomplete); }
        catch (InvalidDataException) { refused = true; }
        Check(refused && File.ReadAllBytes(incomplete).SequenceEqual(prior),
            "a catalog header without its baseline table cannot be repaired into an empty catalog");
        var failed = new List<string>();
        foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            string file = Path.Combine(home, "held" + suffix + ".db");
            byte[] bytes = suffix.Length == 0 ? [] : [9, 8, 7, 6];
            File.WriteAllBytes(file + suffix, bytes);
            try { using var db = new Catalog(file); failed.Add("opened " + file); }
            catch (InvalidDataException) { }
            if (!File.Exists(file + suffix) || !File.ReadAllBytes(file + suffix).SequenceEqual(bytes)
                || (suffix.Length > 0 && File.Exists(file))) failed.Add("altered " + file);
        }
        Check(failed.Count == 0, "refuse zero-length databases and orphan SQLite sidecars without altering them"
            + (failed.Count == 0 ? "" : " " + string.Join(", ", failed)));
        try { Catalog.LongPathVfs(false); throw new Exception("expected a missing long-path provider"); }
        catch (NotSupportedException e) { Check(e.Message == CatalogFault.LongPath, "no unsupported VFS fallback to a different database"); }

        using var catalog = new Catalog(selected);
        catalog.Discover(["protected"], 0);
        catalog.Record(catalog.Next(false)!, "ok", "", Sha("trusted"), 7);
        var before = await Inspect(home);
        // Limit just this SQLite connection, without filling the host volume.
        using (var tx = catalog.Batch())
        using (var limit = tx.Connection!.CreateCommand())
        {
            limit.Transaction = tx;
            limit.CommandText = "PRAGMA max_page_count=1";
            limit.ExecuteScalar();
            tx.Commit();
        }
        try { catalog.SetMeta("large", new string('x', 1024 * 1024)); throw new Exception("expected SQLITE_FULL"); }
        catch (SqliteException error) when (error.SqliteErrorCode == 13)
        {
            Check(CatalogFault.Describe(error) == CatalogFault.Full, "SQLite storage exhaustion has actionable catalog guidance");
        }
        var after = await Inspect(home);
        Check(catalog.Meta("large") == null && before.GetRawText() == after.GetRawText(),
            "an out-of-space rollback preserves audited baselines, pending tasks and counters");
        string savedLanguage = CoreText.Language;
        try
        {
            foreach (string message in new[] { CatalogFault.LongPath, CatalogFault.Access, CatalogFault.Missing,
                CatalogFault.Full, CatalogFault.Empty, CatalogFault.Invalid, CatalogFault.Orphan,
                CatalogFault.Busy, CatalogFault.Unavailable })
            {
                var translations = new HashSet<string>();
                foreach (var language in new[] { "zh-Hans", "en", "ja" })
                {
                    CoreText.Language = language;
                    translations.Add(CoreText.Display(message));
                }
                if (translations.Count != 3) throw new Exception("Missing catalog translation: " + message);
            }
            Check(true, "all catalog recovery instructions follow Chinese, English and Japanese");
        }
        finally { CoreText.Language = savedLanguage; }
    }
}

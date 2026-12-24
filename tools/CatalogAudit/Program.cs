using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DiskHashWatch;
using Microsoft.Data.Sqlite;

internal static class Program
{
    sealed record Audit(string QuickCheck, long Paths, long Baselines, long Bytes, long Queued,
        long ActiveBaselines, long ActiveBytes, long Faults, long Rounds, long ActiveRounds, long RoundJobs, string? Paused,
        string BaselineFingerprint, string StateFingerprint, string QueueFingerprint, string RoundFingerprint, string JobFingerprint);

    static SqliteConnection OpenReadOnly(string file)
    {
        var db = new SqliteConnection(Catalog.ConnectionString(file, SqliteOpenMode.ReadOnly));
        try
        {
            db.Open();
            db.CreateFunction<string, string>("dhw_fold", value => value.ToUpperInvariant(), isDeterministic: true);
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA query_only=ON";
            command.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    static SqliteCommand Query(SqliteTransaction tx, string sql)
    {
        var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    // Each value has a four-byte little-endian UTF-8 length (-1 for NULL).
    // Column order and row order are fixed explicitly, including path collation.
    static string Fingerprint(SqliteTransaction tx, string sql)
    {
        using var cmd = Query(tx, sql);
        using var rows = cmd.ExecuteReader();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[4];
        while (rows.Read())
            for (int column = 0; column < rows.FieldCount; column++)
            {
                byte[]? bytes = rows.IsDBNull(column) ? null
                    : Encoding.UTF8.GetBytes(Convert.ToString(rows.GetValue(column), CultureInfo.InvariantCulture)!);
                BinaryPrimitives.WriteInt32LittleEndian(length, bytes?.Length ?? -1);
                hash.AppendData(length);
                if (bytes != null) hash.AppendData(bytes);
            }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    static Audit Read(SqliteTransaction tx)
    {
        using (var check = Query(tx, "PRAGMA quick_check"))
        using (var rows = check.ExecuteReader())
            if (!rows.Read() || rows.GetString(0) != "ok" || rows.Read())
                throw new InvalidDataException("SQLite quick_check failed.");
        long Count(string sql)
        {
            using var cmd = Query(tx, sql);
            return (long)cmd.ExecuteScalar()!;
        }
        if (Count("PRAGMA application_id") != 0x44485731 || Count("PRAGMA user_version") != 1)
            throw new InvalidDataException("Unrecognized catalog.");
        // Identical fingerprints before and after an upgrade cannot by themselves
        // identify a corrupt starting point. Retired references also have to survive.
        if (Count("""
            SELECT EXISTS(SELECT 1 FROM files WHERE
              (hash IS NULL AND state IN ('ok','changed','removed','excluded','reference'))
              OR (hash IS NOT NULL AND (typeof(hash)!='text' OR length(hash)!=64
                  OR instr(hash,char(0))>0 OR hash GLOB '*[^0-9a-fA-F]*')))
            """) != 0)
            throw new InvalidDataException("Invalid SHA-256 baseline in catalog.");
        long files = Count("SELECT count(hash) FROM files");
        long bytes = Count("SELECT coalesce(sum(bytes),0) FROM files WHERE hash IS NOT NULL");
        long active = Count("SELECT count(hash) FROM files WHERE state!='removed'");
        long activeBytes = Count("SELECT coalesce(sum(bytes),0) FROM files WHERE hash IS NOT NULL AND state!='removed'");
        long faults = Count("SELECT count(*) FROM files WHERE state IN ('changed','missing','error','unstable')");
        if (active != Count("SELECT files FROM metrics WHERE id=1") || activeBytes != Count("SELECT bytes FROM metrics WHERE id=1")
            || faults != Count("SELECT faults FROM alert_state WHERE id=1"))
            throw new InvalidDataException("A stored summary disagrees with its file rows.");
        using var pause = Query(tx, "SELECT v FROM meta WHERE k='paused'");
        return new("ok", Count("SELECT count(*) FROM files"), files, bytes,
            Count("SELECT count(*) FROM files WHERE due IS NOT NULL"), active, activeBytes, faults, Count("SELECT count(*) FROM rounds"),
            Count("SELECT count(*) FROM rounds WHERE ended=0"), Count("SELECT count(*) FROM jobs"), pause.ExecuteScalar() as string,
            Fingerprint(tx, "SELECT path,hash FROM files WHERE hash IS NOT NULL ORDER BY path COLLATE BINARY"),
            Fingerprint(tx, "SELECT path,state,bytes,actual,approved,gen FROM files ORDER BY path COLLATE BINARY"),
            Fingerprint(tx, "SELECT path,due,gen,approved FROM files WHERE due IS NOT NULL ORDER BY path COLLATE BINARY"),
            Fingerprint(tx, "SELECT id,started,ended,total,done,faults,unregistered,inventoryNote,deferred FROM rounds ORDER BY id"),
            Fingerprint(tx, "SELECT round,path FROM jobs ORDER BY round,path COLLATE BINARY"));
    }

    static Audit Inspect(string file)
    {
        using var source = OpenReadOnly(file);
        using var tx = source.BeginTransaction(deferred: true);
        return Read(tx);
    }

    static bool Inside(string root, string path) => Paths.Inside(Path.GetFullPath(root), Path.GetFullPath(path));

    static void Run(string[] args)
    {
        if (args is not ["inspect", _])
            throw new ArgumentException("Use inspect <state-home>.");
        RuntimeHelpers.RunClassConstructor(typeof(Catalog).TypeHandle);
        string sourceHome = Path.GetFullPath(args[1]);
        string settingsFile = Path.Combine(sourceHome, "settings.json");
        var saved = Settings.Load(sourceHome);
        if (!saved.Enabled || !File.Exists(settingsFile))
            throw new InvalidDataException("The selected settings do not identify an enabled monitor.");
        string sourceFile = saved.Database(sourceHome);
        if (!Inside(sourceHome, sourceFile) || !File.Exists(sourceFile))
            throw new FileNotFoundException("The configured catalog is unavailable.");
        Print(new { Catalog = sourceFile, saved.Root, saved.Volume, saved.RootFileId, State = Inspect(sourceFile) });
    }

    static void Print(object value) => Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
    public static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + ": " + e.Message); return 1; }
    }
}

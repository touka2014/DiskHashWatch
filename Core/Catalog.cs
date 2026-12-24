using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DiskHashWatch;

public sealed record Work(string Path, string? Hash, string? Approved, long Generation, long Round)
{
    internal long BaselineBytes { get; init; }
}

public sealed record Finding(
    string Path,
    string State,
    string Detail,
    string? Expected,
    string? Actual,
    long Seen,
    [property: System.Text.Json.Serialization.JsonIgnore] long Generation = 0
)
{
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<Finding>? Members { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? Evidence { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public long Observed { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? Candidate { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool IsPathChange { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool ReviewRecycle { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool ApprovalPending { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool ReadPending { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public bool CanApprove =>
        State == "changed" && Expected is { Length: 64 } && Actual is { Length: 64 } && Expected != Actual
        && Members == null && !ApprovalPending && !ReadPending;
    public string Kind => Detail == Catalog.SuspectedDamage ? CoreText.Display("疑似损坏")
        : Detail == Catalog.AppendNote ? CoreText.Display("内容追加") : Candidate != null ? CoreText.Display("疑似移动")
        : IsPathChange ? CoreText.Display(ReviewRecycle ? "移入回收站" : "路径变动")
        : ReviewRecycle && State == "missing" ? CoreText.Display("回收站待确认") : Catalog.Label(State);
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayPath => Members == null ? Path : "▸  " + Path + "   ·   " + CoreText.Format("{0:N0} 项", Members.Count);
    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayDetail => CoreText.Display(Detail);
    public string When => Paths.Time(Seen);
}

public sealed record Round(
    long Id,
    long Started,
    long Ended,
    long Total,
    long Done,
    long Faults,
    long Unregistered,
    string InventoryNote,
    long Deferred = 0
)
{
    public long Appends { get; init; }
    public long PathDeferrals { get; init; }
    public long Incomplete => Deferred - PathDeferrals;
    public long Risks => Faults - Appends;
    public string Verified => Done.ToString("N0");
    public string Duration => Ended == 0 ? "—" : $"{(Ended - Started) / 3600:00}:{(Ended - Started) / 60 % 60:00}:{(Ended - Started) % 60:00}";
    public string When => Paths.Time(Started);
    public string Result =>
        CoreText.Display(Ended == 0 ? "进行中"
        : Faults > Appends ? "有异常"
        : Incomplete > 0 ? (Done > 0 ? "部分未验证" : "本轮未验证")
        : InventoryNote.Length > 0 ? "目录覆盖不全"
        : Done == 0 && Deferred > 0 ? "本轮未验证"
        : Appends > 0 ? "内容追加"
        : Total == 0 ? "无已建档文件"
        : "已核对项通过");
    public string Coverage =>
        CoreText.Format("本轮开始时另有 {0:N0} 项尚未建档", Unregistered)
        + (Deferred == 0 ? "" : " · " + DeferredSummary)
        + (InventoryNote.Length == 0 ? "" : CoreText.Display("；目录枚举异常  ") + CoreText.Display(InventoryNote));
    public string DeferredSummary => Deferred == 0 ? "" : CoreText.Format("本轮未验证 {0:N0} 项", Deferred);
    public long DetailCount => Faults + Deferred;
    public string Progress => $"{Done:N0} / {Total:N0}";
}

public sealed record Summary(long Files, long Bytes, long Pending, long Faults, Round? Latest, long PathChanges = 0, long Unreadable = 0, long Appends = 0);

public sealed partial class Catalog : IDisposable
{
    static Catalog() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    public string Filename { get; }
    internal string FileSystem { get; set; } = "";
    readonly SqliteConnection db;
    readonly string? monitoredRoot;
    readonly string? monitoredVolume;
    readonly int settleSeconds;

    public Catalog(string filename, string? monitoredRoot = null, int settleSeconds = 300, string? monitoredVolume = null,
        bool separateChanges = false, ReviewMode? review = null, bool requireExisting = false)
    {
        Filename = filename;
        policy = review;
        this.separateChanges = ContentPolicy || separateChanges;
        this.monitoredRoot = monitoredRoot;
        this.monitoredVolume = monitoredVolume;
        this.settleSeconds = Math.Clamp(settleSeconds, 1, 86400);
        if (NeedsCreation(filename, requireExisting))
        {
            // Build the initial schema beside its destination. A failed first write
            // must never publish a blank replacement or touch an existing catalog.
            string folder = Path.GetDirectoryName(filename)!;
            Directory.CreateDirectory(folder);
            string staging = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".new");
            _ = ConnectionString(filename, SqliteOpenMode.ReadWrite);
            using (File.OpenHandle(staging, FileMode.CreateNew, FileAccess.Write)) { }
            try
            {
                using (db = Connect(staging)) InitializeSchema(fresh: true);
                if (Exists(staging + "-wal") || Exists(staging + "-journal"))
                    throw new IOException(CatalogFault.Unavailable);
                CheckSidecars(filename);
                File.Move(staging, filename, overwrite: false);
            }
            finally
            {
                try { File.Delete(staging); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        for (int attempt = 0; ; attempt++)
        {
            db = Connect();
            try
            {
                InitializeSchema(fresh: false);
                break;
            }
            catch (SqliteException error) when (attempt < 4 && error.SqliteErrorCode == 10
                && LastSystemError(db.Handle!) is 32 or 33)
            {
                // A Windows sharing or byte-range lock can outlive a crashed writer.
                // Reopen the WAL on a fresh handle after SQLite has released its locks.
                db.Dispose();
                Thread.Sleep(50 << attempt);
            }
            catch
            {
                db.Dispose();
                throw;
            }
        }
        try
        {
            InitializeEvents();
            InitializeIdentity();
            InitializeAlerts();
            InitializeResolutions();
            InitializeReview();
            InitializePathChanges();
            InitializeAnalysis();
            InitializeIntegrity();
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    [System.Runtime.InteropServices.DllImport("winsqlite3.dll", EntryPoint = "sqlite3_system_errno",
        CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    static extern int LastSystemError(SQLitePCL.sqlite3 handle);

    void InitializeSchema(bool fresh)
    {
        const long applicationId = 0x44485731; // "DHW1" in the SQLite header
        using var tx = db.BeginTransaction();
        using var header = Cmd(db, "PRAGMA user_version");
        long version = (long)header.ExecuteScalar()!;
        using var owner = Cmd(db, "PRAGMA application_id");
        long id = (long)owner.ExecuteScalar()!;
        if (fresh)
        {
            using var occupied = Cmd(db, "SELECT EXISTS(SELECT 1 FROM sqlite_master)");
            if (version != 0 || id != 0 || (long)occupied.ExecuteScalar()! != 0)
                throw new InvalidDataException(CatalogFault.Invalid);
        }
        else
        {
            using var baseline = Cmd(db, "SELECT 1 FROM sqlite_master WHERE type='table' AND name='files'");
            if (version != 1 || id != applicationId || baseline.ExecuteScalar() == null)
                throw new InvalidDataException(CatalogFault.Invalid);
        }
        Exec("""
            CREATE TABLE IF NOT EXISTS files(
              path TEXT PRIMARY KEY, hash TEXT, bytes INTEGER NOT NULL DEFAULT 0,
              state TEXT NOT NULL DEFAULT 'new', actual TEXT, detail TEXT NOT NULL DEFAULT '',
              seen INTEGER NOT NULL DEFAULT 0, due INTEGER, gen INTEGER NOT NULL DEFAULT 0, approved TEXT, pathFold TEXT);
            CREATE INDEX IF NOT EXISTS pending ON files(due,path) WHERE due IS NOT NULL;
            CREATE INDEX IF NOT EXISTS problems ON files(seen DESC) WHERE state IN ('changed','missing','error','unstable');
            CREATE TABLE IF NOT EXISTS metrics(id INTEGER PRIMARY KEY, files INTEGER NOT NULL, bytes INTEGER NOT NULL);
            INSERT OR IGNORE INTO metrics VALUES(1,0,0);
            CREATE TRIGGER IF NOT EXISTS stats_update AFTER UPDATE OF hash,bytes ON files
            WHEN NEW.hash IS NOT OLD.hash OR NEW.bytes!=OLD.bytes BEGIN
              UPDATE metrics SET files=files+(NEW.hash IS NOT NULL)-(OLD.hash IS NOT NULL),
                bytes=bytes+NEW.bytes-OLD.bytes WHERE id=1; END;
            CREATE TABLE IF NOT EXISTS rounds(id INTEGER PRIMARY KEY, started INTEGER NOT NULL, ended INTEGER NOT NULL DEFAULT 0,
              total INTEGER NOT NULL DEFAULT 0, done INTEGER NOT NULL DEFAULT 0, faults INTEGER NOT NULL DEFAULT 0,
              unregistered INTEGER NOT NULL DEFAULT 0, inventoryNote TEXT NOT NULL DEFAULT '', deferred INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS jobs(round INTEGER NOT NULL,path TEXT NOT NULL, PRIMARY KEY(round,path)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS exceptions(id INTEGER PRIMARY KEY,round INTEGER NOT NULL,path TEXT NOT NULL,state TEXT,detail TEXT,expected TEXT,actual TEXT);
            CREATE TABLE IF NOT EXISTS meta(k TEXT PRIMARY KEY, v TEXT);
            CREATE TABLE IF NOT EXISTS history(id INTEGER PRIMARY KEY,time INTEGER,path TEXT,action TEXT,oldhash TEXT,newhash TEXT);
            CREATE INDEX IF NOT EXISTS exceptions_by_round ON exceptions(round,path,id);
            CREATE INDEX IF NOT EXISTS file_spelling ON files(pathFold);
            CREATE INDEX IF NOT EXISTS file_digest ON files(hash,path) WHERE hash IS NOT NULL;
            CREATE INDEX IF NOT EXISTS absent_paths ON files(seen DESC) WHERE state='missing';
            CREATE INDEX IF NOT EXISTS open_rounds ON rounds(id) WHERE ended=0;
            """);
        if (version == 0) Exec($"PRAGMA application_id={applicationId}; PRAGMA user_version=1");
        tx.Commit();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL");
    }

    public static string ConnectionString(string filename, SqliteOpenMode mode)
    {
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = filename,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = 15,
        };
        if (FolderAccess.HasDriveLetter(filename))
        {
            var full = Path.GetFullPath(filename);
            // A fresh catalog uses "-journal" before WAL. The Windows prefix
            // handles long paths, and the long-path VFS allows longer UTF-8 names.
            if (full.Length + "-journal".Length >= 260)
            {
                options.DataSource = FolderAccess.ExtendedPath(full);
                options.Vfs = LongPathVfs(LongPathSupported.Value);
            }
        }
        return options.ToString();
    }

    SqliteConnection Connect() => Connect(Filename);

    static SqliteConnection Connect(string filename)
    {
        var c = new SqliteConnection(ConnectionString(filename, SqliteOpenMode.ReadWrite));
        try
        {
            c.Open();
            c.CreateFunction<string, string>("dhw_fold", s => s.ToUpperInvariant(), isDeterministic: true);
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    static SqliteCommand Cmd(SqliteConnection c, string sql, params (string, object?)[] args)
    {
        var q = c.CreateCommand();
        q.CommandText = sql;
        foreach (var (key, value) in args)
            q.Parameters.AddWithValue("$" + key, value ?? DBNull.Value);
        return q;
    }

    void Exec(string sql, params (string, object?)[] args)
    {
        using var q = Cmd(db, sql, args);
        q.ExecuteNonQuery();
    }

    public string? Meta(string key)
    {
        using var q = Cmd(db, "SELECT v FROM meta WHERE k=$k", ("k", key));
        return q.ExecuteScalar() as string;
    }

    public void SetMeta(string key, string value) =>
        Exec("INSERT OR REPLACE INTO meta VALUES($k,$v)", ("k", key), ("v", value));

    internal string MatchObservedPath(string path) => MatchObservedPath(db, path);

    string MatchObservedPath(SqliteConnection connection, string path)
    {
        if (monitoredRoot == null)
            return path;
        using var observedSpelling = Cmd(connection, """
            SELECT path FROM files WHERE pathFold=$fold
            AND NOT EXISTS(SELECT 1 FROM files WHERE path=$path)
            """, ("fold", ""), ("path", ""));
        observedSpelling.Parameters["$fold"].Value = path.ToUpperInvariant();
        observedSpelling.Parameters["$path"].Value = path;
        using var rows = observedSpelling.ExecuteReader();
        PathSpelling? names = null;
        string? unresolved = null;
        while (rows.Read())
        {
            var candidate = rows.GetString(0);
            names ??= new(monitoredRoot);
            var equivalent = names.Compare(candidate, path);
            if (equivalent == true)
                return candidate;
            if (equivalent == null) unresolved ??= candidate;
        }
        // If directory permissions are insufficient, queue an existing baseline
        // for a read rather than minting a second one or blocking unrelated files.
        return unresolved ?? path;
    }

    public void Discover(IEnumerable<string> paths, long due)
    {
        using var tx = db.BeginTransaction();
        using var q = Cmd(
            db,
            "INSERT OR IGNORE INTO files(path,due,pathFold) VALUES($p,$d,dhw_fold($p))",
            ("p", ""),
            ("d", due)
        );
        foreach (var path in paths)
        {
            q.Parameters["$p"].Value = MatchObservedPath(path);
            q.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void Touch(string path, long due, bool onlyKnown)
    {
        path = MatchObservedPath(path);
        const string update = "UPDATE files SET due=$d,gen=gen+1 WHERE path=$p AND state!='removed'";
        Exec(
            onlyKnown
                ? update
                : """
                INSERT INTO files(path,due,pathFold) VALUES($p,$d,dhw_fold($p)) ON CONFLICT(path) DO UPDATE SET due=$d,gen=gen+1
                """,
            ("p", path),
            ("d", due)
        );
    }

    public long StartRound(string? slot = null)
    {
        using var tx = db.BeginTransaction();
        using var current = Cmd(db, "SELECT id FROM rounds WHERE ended=0 LIMIT 1");
        if (current.ExecuteScalar() is long active)
        {
            tx.Commit();
            return active;
        }
        if (slot != null && Meta("slot") == slot)
        {
            tx.Commit();
            return 0;
        }
        Exec(
            "INSERT INTO rounds(started,unregistered,inventoryNote) SELECT $t,(SELECT count(*) FROM files WHERE hash IS NULL),$note",
            ("t", Paths.Now),
            ("note", Meta("inventoryNote") ?? "")
        );
        using var last = Cmd(db, "SELECT last_insert_rowid()");
        var id = (long)last.ExecuteScalar()!;
        Exec("INSERT INTO jobs SELECT $r,f.path FROM files f WHERE hash IS NOT NULL AND state NOT IN ('removed','excluded')"
            + (ContentPolicy ? " AND f.state!='missing'" : separateChanges ? " AND NOT " + IsChange : ""), ("r", id));
        Exec(
            "UPDATE rounds SET total=(SELECT COUNT(*) FROM jobs WHERE round=$r) WHERE id=$r",
            ("r", id)
        );
        Exec("UPDATE rounds SET ended=$t WHERE id=$r AND total=0", ("t", Paths.Now), ("r", id));
        if (slot != null)
            SetMeta("slot", slot);
        tx.Commit();
        return id;
    }

    public Work? Next(bool preferRound)
    {
        const string roundSql = """
            SELECT f.path,f.hash,f.approved,f.gen,j.round,f.bytes FROM jobs j JOIN files f ON f.path=j.path
            WHERE f.due IS NULL OR f.due<=$t ORDER BY j.round,j.path LIMIT 1
            """;
        const string pendingSql = """
            SELECT f.path,f.hash,f.approved,f.gen,COALESCE((SELECT j.round FROM jobs j WHERE j.round=
              (SELECT MAX(id) FROM rounds WHERE ended=0) AND j.path=f.path),0),f.bytes
            FROM files f WHERE f.due<=$t ORDER BY f.due,f.path LIMIT 1
            """;
        Work? Read(string sql)
        {
            using var q = Cmd(db, sql, ("t", Paths.Now));
            using var r = q.ExecuteReader();
            return r.Read()
                ? new(
                    r.GetString(0),
                    r.IsDBNull(1) ? null : r.GetString(1),
                    r.IsDBNull(2) ? null : r.GetString(2),
                    r.GetInt64(3),
                    r.GetInt64(4)
                ) { BaselineBytes = r.GetInt64(5) }
                : null;
        }
        if (!preferRound && Read(pendingSql) is { } pending)
            return pending;
        if (Read(roundSql) is { } round)
            return round;
        FinishDeferredRound();
        return preferRound ? Read(pendingSql) : null;
    }

    // A path may stay above the quiet-time threshold indefinitely. Once only
    // deferred paths remain, store their disposition without consuming their pending work.
    void FinishDeferredRound()
    {
        // Include two seconds for timestamp granularity and event batching.
        // The limit is anchored to the run, so repeated writes cannot extend it.
        const string stranded = """
            SELECT r.id FROM rounds r WHERE r.ended=0
              AND NOT EXISTS (SELECT 1 FROM jobs j JOIN files f ON f.path=j.path
                WHERE j.round=r.id AND (f.due IS NULL OR f.due<=max($now,r.started+$grace))) LIMIT 1
            """;
        using var current = Cmd(db, stranded, ("now", Paths.Now), ("grace", settleSeconds + 2));
        if (current.ExecuteScalar() is not long round)
            return;
        using var tx = db.BeginTransaction();
        current.Transaction = tx;
        current.Parameters["$now"].Value = Paths.Now;
        if (!Equals(current.ExecuteScalar(), round))
            return;
        using var skipped = Cmd(db, """
            INSERT INTO exceptions(round,path,state,detail,expected,actual)
            SELECT j.round,j.path,'deferred',$detail,f.hash,NULL
            FROM jobs j JOIN files f ON f.path=j.path WHERE j.round=$r
            """, ("r", round), ("detail", "文件尚未到达稳定读取或重试时间，已保留后台复核任务"));
        int count = skipped.ExecuteNonQuery();
        Exec("DELETE FROM jobs WHERE round=$r", ("r", round));
        Exec("UPDATE rounds SET deferred=deferred+$n,ended=$t WHERE id=$r", ("n", count), ("t", Paths.Now), ("r", round));
        tx.Commit();
    }

    public void Defer(Work item, long until) =>
        Exec(
            "UPDATE files SET due=$d WHERE path=$p AND gen=$g",
            ("d", until),
            ("p", item.Path),
            ("g", item.Generation)
        );

    public bool Approve(Finding finding) => ApproveBatch([finding]);

    public bool ApproveBatch(IEnumerable<Finding> findings)
    {
        var rows = findings.ToArray();
        if (rows.Length == 0 || rows.Any(x => !x.CanApprove)
            || rows.DistinctBy(x => x.Path, StringComparer.Ordinal).Count() != rows.Length) return false;
        using var connection = Connect();
        using var tx = connection.BeginTransaction();
        using var approval = Cmd(connection, """
            UPDATE files SET approved=$a,due=0,gen=gen+1
            WHERE path=$p AND hash=$h AND actual=$a AND state='changed' AND gen=$g AND seen=$seen
            AND due IS NULL AND approved IS NULL
            """, ("p", ""), ("a", ""), ("h", ""), ("g", 0L), ("seen", 0L));
        foreach (var row in rows)
        {
            approval.Parameters["$p"].Value = row.Path;
            approval.Parameters["$a"].Value = row.Actual!;
            approval.Parameters["$h"].Value = row.Expected!;
            approval.Parameters["$g"].Value = row.Generation;
            approval.Parameters["$seen"].Value = row.Seen;
            if (approval.ExecuteNonQuery() != 1) return false;
        }
        tx.Commit();
        return true;
    }

    public void Record(Work w, string state, string detail, string? actual, long size,
        (long Change, long Size, string Id)? verifiedStamp = null,
        (long Birth, uint Links)? verifiedIdentity = null, long? verifiedLastWrite = null, ContentSample? sample = null)
    {
        using var tx = db.BeginTransaction();
        // A file can return and disappear during the quiet period. Its removal
        // remains acknowledged until the worker actually observes a file there.
        if (state == "missing")
        {
            using var absent = Cmd(db, "UPDATE files SET due=NULL WHERE path=$p AND gen=$g AND state='removed'",
                ("p", w.Path), ("g", w.Generation));
            if (absent.ExecuteNonQuery() == 1) { tx.Commit(); return; }
        }
        bool accepted = state == "changed" && actual != null && actual == w.Approved;
        bool first = w.Hash == null && state == "ok" && actual != null;
        if (accepted)
        {
            state = "ok";
            detail = "已确认新版并复读通过";
        }
        bool problem = state != "ok";
        using var q = Cmd(
            db,
            """
            UPDATE files SET state=$s,detail=$d,actual=$a,seen=$t,approved=NULL,
            hash=CASE WHEN $replace THEN $a ELSE hash END,bytes=CASE WHEN $s='ok' THEN $b ELSE bytes END,
            due=CASE WHEN $retry THEN $t+3600 ELSE NULL END WHERE path=$p AND gen=$g
              AND hash IS $expected AND approved IS $approval
            """,
            ("s", state),
            ("d", detail),
            ("a", actual),
            ("t", Paths.Now),
            ("expected", w.Hash),
            ("approval", w.Approved),
            ("replace", first || accepted),
            ("b", size),
            ("retry", state == "error" || state == "unstable"),
            ("p", w.Path),
            ("g", w.Generation)
        );
        if (q.ExecuteNonQuery() != 1)
        {
            tx.Rollback();
            return;
        }
        CompleteRelink(w.Path, state, actual, verifiedStamp);
        SaveAnalysis(w, state, actual, size, sample);
        bool append = state == "changed" && w.Hash != null && sample?.Digest == actual
            && sample?.Prefix == w.Hash && IsLog(w.Path);
        if (state == "changed" && actual != null && w.Hash != null)
            TrackDifference(w, actual, append);
        if (verifiedStamp.HasValue)
            SaveObservation(w.Path, verifiedStamp.Value, verifiedIdentity, verifiedLastWrite);
        if (accepted)
            Exec(
                "INSERT INTO history(time,path,action,oldhash,newhash) VALUES($t,$p,'accept',$old,$new)",
                ("t", Paths.Now),
                ("p", w.Path),
                ("old", w.Hash),
                ("new", actual)
            );
        if (ContentPolicy && state is "error" or "unstable")
        {
            SettleOldJob(db, w.Path, detail);
        }
        else if (state == "missing" && (ContentPolicy || IsRecordedChange(w.Path)))
        {
            // A deletion in the middle of a run is neither a checksum failure nor a verified read.
            SettleOldJob(db, w.Path, "已记录路径变动，未读取文件");
        }
        else if (w.Round != 0)
        {
            using var remove = Cmd(
                db,
                "DELETE FROM jobs WHERE round=$r AND path=$p",
                ("r", w.Round),
                ("p", w.Path)
            );
            if (remove.ExecuteNonQuery() == 1)
            {
                if (problem)
                    Exec(
                        "INSERT INTO exceptions(round,path,state,detail,expected,actual) VALUES($r,$p,$s,$d,$e,$a)",
                        ("r", w.Round),
                        ("p", w.Path),
                        ("s", state),
                        ("d", ContentPolicy && append ? AppendNote : detail),
                        ("e", w.Hash),
                        ("a", actual)
                    );
                Exec(
                    """
                    UPDATE rounds SET done=done+1,faults=faults+$bad,
                    ended=CASE WHEN done+1+deferred=total THEN $t ELSE 0 END WHERE id=$r
                    """,
                    ("bad", problem ? 1 : 0),
                    ("t", Paths.Now),
                    ("r", w.Round)
                );
            }
        }
        tx.Commit();
    }

    public bool Known(string path)
    {
        using var q = Cmd(db, "SELECT 1 FROM files WHERE path=$p", ("p", path));
        return q.ExecuteScalar() != null;
    }

    internal SqliteTransaction Batch() => db.BeginTransaction();

    internal void Rename(string oldPath, string newPath, long due, string action = "rename")
    {
        if (oldPath == newPath)
            return;
        using var q = Cmd(
            db,
            "UPDATE OR IGNORE files SET path=$new,pathFold=dhw_fold($new),due=$due,gen=gen+1 WHERE path=$old",
            ("old", oldPath),
            ("new", newPath),
            ("due", due)
        );
        if (q.ExecuteNonQuery() != 1)
            return;
        Exec("UPDATE jobs SET path=$new WHERE path=$old", ("old", oldPath), ("new", newPath));
        Exec(
            "INSERT INTO history(time,path,action,oldhash,newhash) VALUES($t,$old,$action,NULL,$new)",
            ("t", Paths.Now),
            ("action", action),
            ("old", oldPath),
            ("new", newPath)
        );
    }

    public void DropUnregistered(Work w) =>
        Exec("DELETE FROM files WHERE path=$p AND hash IS NULL AND gen=$g", ("p", w.Path), ("g", w.Generation));

    Round ToRound(SqliteDataReader r)
    {
        // Old runs counted missing and failed reads as completed faults. Project
        // them as unverified without editing the original audit or hiding coverage.
        long unread = ContentPolicy ? r.GetInt64(10) : 0;
        return new(
            r.GetInt64(0),
            r.GetInt64(1),
            r.GetInt64(2),
            r.GetInt64(3),
            r.GetInt64(4) - unread,
            r.GetInt64(5) - unread,
            r.GetInt64(6),
            r.GetString(7),
            r.GetInt64(8) + unread
        ) { Appends = r.GetInt64(9), PathDeferrals = ContentPolicy ? r.GetInt64(11) : 0 };
    }

    const string roundCols = """
        id,started,ended,total,done,faults,unregistered,inventoryNote,deferred,
        (SELECT count(*) FROM exceptions e WHERE e.round=rounds.id AND e.state='changed' AND e.detail='仅追加日志内容'),
        (SELECT count(*) FROM exceptions e WHERE e.round=rounds.id AND e.state IN ('missing','unstable','error')),
        (SELECT count(*) FROM exceptions e WHERE e.round=rounds.id AND (e.state='missing'
           OR (e.state='deferred' AND e.detail IN ('已记录路径变动，未读取文件','已在新位置核对原基准','用户已确认移除，文件返回时将与原基准复核'))))
        """;

    public Summary ReadSummary()
    {
        using var c = Connect();
        using var q = Cmd(
            c,
            ContentPolicy ? IntegritySummary : """
            SELECT files,bytes,(SELECT count(*) FROM files WHERE due IS NOT NULL),
            (SELECT faults FROM alert_state WHERE id=1),
            CASE WHEN $separate THEN (SELECT count(*) FROM pathChanges) ELSE 0 END FROM metrics
            """, ("separate", separateChanges), ("strict", policy == ReviewMode.Strict)
        );
        using var r = q.ExecuteReader();
        r.Read();
        using var q2 = Cmd(c, "SELECT " + roundCols + " FROM rounds ORDER BY id DESC LIMIT 1");
        using var r2 = q2.ExecuteReader();
        return new(
            r.GetInt64(0),
            r.GetInt64(1),
            r.GetInt64(2),
            r.GetInt64(3) - (ContentPolicy ? 0 : r.GetInt64(4)),
            r2.Read() ? ToRound(r2) : null,
            r.GetInt64(4),
            ContentPolicy ? r.GetInt64(5) : 0,
            ContentPolicy ? r.GetInt64(6) : 0
        );
    }

    public List<Finding> Findings(string search = "")
    {
        using var c = Connect();
        using var q = Cmd(
            c,
            $"SELECT f.path,{ReportColumns},f.seen,f.gen,f.due IS NOT NULL,f.approved IS NOT NULL FROM files f {ReportJoin} WHERE {ActiveIssues} AND ($find='' OR instr(lower(f.path),lower($find))>0) ORDER BY f.seen DESC LIMIT 500",
            ("find", search)
        );
        using var r = q.ExecuteReader();
        var a = new List<Finding>();
        while (r.Read())
            a.Add(
                new(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetInt64(5),
                    r.GetInt64(6)
                ) {
                    ReadPending = r.GetString(1) == "changed" && r.GetBoolean(7),
                    ApprovalPending = r.GetString(1) == "changed" && r.GetBoolean(8)
                }
            );
        return a;
    }

    public List<Round> Rounds()
    {
        using var c = Connect();
        using var q = Cmd(c, "SELECT " + roundCols + " FROM rounds ORDER BY id DESC LIMIT 100");
        using var r = q.ExecuteReader();
        var a = new List<Round>();
        while (r.Read())
            a.Add(ToRound(r));
        return a;
    }

    public int ImportReference(string manifest, string root)
    {
        using var c = Connect();
        using var tx = c.BeginTransaction();
        var names = new PathSpelling(root);
        using var aliases = Cmd(c, "SELECT path,hash FROM files WHERE pathFold=$fold", ("fold", ""));
        using var add = Cmd(c, "INSERT OR IGNORE INTO files(path,pathFold) VALUES($p,dhw_fold($p))", ("p", ""));
        using var seed = Cmd(
            c,
            "UPDATE files SET hash=$h,due=0,gen=gen+1,state='reference' WHERE path=$p AND hash IS NULL",
            ("p", ""),
            ("h", "")
        );
        int line = 0,
            added = 0;
        foreach (var text in File.ReadLines(manifest, new UTF8Encoding(false, true)))
        {
            line++;
            if (text.Length == 0 || text.StartsWith('#'))
                continue;
            if (
                text.Length < 67
                || text[64] != ' '
                || text[65] is not (' ' or '*')
                || !text.AsSpan(0, 64).ToArray().All(char.IsAsciiHexDigit)
            )
                throw new InvalidDataException(CoreText.Format("清单第 {0} 行不是标准 SHA-256 记录。", line));
            var hash = text[..64].ToLowerInvariant();
            var raw = text[66..].Replace('/', '\\');
            if (raw.StartsWith(".\\"))
                raw = raw[2..];
            if (
                raw.Length == 0
                || Path.IsPathRooted(raw)
                || raw.Split('\\')
                    .Any(s =>
                        s is "" or "." or ".."
                        || s.EndsWith('.')
                        || s.EndsWith(' ')
                        || s.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    )
                || !Paths.Inside(root, Path.GetFullPath(raw, root))
                || Paths.Ignored(raw, root, FileSystem)
            )
                throw new InvalidDataException(CoreText.Format("清单第 {0} 行路径无效或超出监控范围。", line));
            // Check every matching spelling before admitting a manifest entry.
            string canonical = names.OnDiskSpelling(raw);
            string? matched = null;
            bool hasBaseline = false;
            aliases.Parameters["$fold"].Value = canonical.ToUpperInvariant();
            using (var matches = aliases.ExecuteReader())
            {
                while (matches.Read())
                {
                    string candidate = matches.GetString(0);
                    bool same = names.Compare(candidate, canonical)
                        ?? throw new IOException(CoreText.Display("无法确认目录如何区分大小写。请连接原卷并确认对目录的读取权限后重试。"));
                    if (!same)
                        continue;
                    if (matched == null || candidate == canonical)
                        matched = candidate;
                    if (matches.IsDBNull(1)) continue;
                    if (matches.GetString(1) != hash)
                        throw new InvalidDataException(CoreText.Format(
                            "第 {0} 行与已有基准冲突，整次导入已撤销。\n{1}", line, raw));
                    hasBaseline = true;
                }
            }
            if (hasBaseline) continue;
            string target = matched ?? canonical;
            add.Parameters["$p"].Value = target;
            add.ExecuteNonQuery();
            seed.Parameters["$p"].Value = target;
            seed.Parameters["$h"].Value = hash;
            if (seed.ExecuteNonQuery() > 0)
            {
                added++;
                continue;
            }
        }
        tx.Commit();
        return added;
    }

    public void Export(string destination, long round = 0, bool issues = false)
    {
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var c = Connect())
            using (var snapshot = c.BeginTransaction(deferred: true))
            using (
                var q = Cmd(
                    c,
                    round != 0
                            ? $"SELECT path,state,detail,expected,actual FROM exceptions WHERE round=$r {RoundFilter} ORDER BY path,id"
                        : issues
                            ? $"SELECT f.path,{ReportColumns} FROM files f {ReportJoin} WHERE {ActiveIssues} ORDER BY f.path"
                        : "SELECT path,hash FROM files WHERE hash IS NOT NULL AND state!='removed' ORDER BY path",
                    ("r", round)
                )
            )
            using (var r = q.ExecuteReader())
            using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false)))
            {
                if (round != 0)
                {
                    using var s = Cmd(
                        c,
                        "SELECT " + roundCols + " FROM rounds WHERE id=$r",
                        ("r", round)
                    );
                    using var sr = s.ExecuteReader();
                    if (sr.Read())
                        writer.WriteLine(JsonSerializer.Serialize(ToRound(sr)));
                }
                while (r.Read())
                {
                    var path = r.GetString(0);
                    if (!issues && round == 0)
                        writer.WriteLine(r.GetString(1) + "  " + path.Replace('\\', '/'));
                    else
                        writer.WriteLine(
                            JsonSerializer.Serialize(
                                new
                                {
                                    path,
                                    state = r.GetString(1),
                                    detail = CoreText.Display(r.GetString(2)),
                                    expected = r.IsDBNull(3) ? null : r.GetString(3),
                                    actual = r.IsDBNull(4) ? null : r.GetString(4),
                                }
                            )
                        );
                }
            }
            File.Move(temp, destination, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    public static string Label(string state) =>
        CoreText.Display(state switch
        {
            "changed" => "内容不符",
            "unresolved" => "未解决的内容差异",
            "missing" => "文件缺失",
            "removed" => "已确认移除",
            "excluded" => "暂停核对",
            "error" => "读取失败",
            "unstable" => "写入未结束",
            "deferred" => "本轮未验证",
            _ => "通过",
        });

    public void Dispose() => db.Dispose();
}

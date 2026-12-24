namespace DiskHashWatch;

public sealed record PathEvent(long Time, string Action, string Path, string? OldValue, string? NewValue)
{
    public string Description
    {
        get
        {
            string clock = Paths.Time(Time) + "  ·  ";
            if (Action == "rotation-id")
                return clock + CoreText.Display("原路径已被另一文件占用，两处均按原基准复核")
                    + " (NTFS)  ·  " + Path + " → " + NewValue;
            if (Action is "rename" or "rename-id" or "relink" or "journal-relink" or "identity-relink" && NewValue != null)
            {
                string kind = Action == "relink" ? "关联新位置"
                    : System.IO.Path.GetDirectoryName(Path) == System.IO.Path.GetDirectoryName(NewValue) ? "改名"
                    : System.IO.Path.GetFileName(Path) == System.IO.Path.GetFileName(NewValue) ? "移动" : "移动并改名";
                string source = Action switch { "rename" => "监听通知", "rename-id" => "NTFS 文件标识",
                    "identity-relink" => "文件标识与 SHA-256",
                    "journal-relink" => "NTFS 日志与 SHA-256", _ => "用户指定与 SHA-256" };
                return clock + CoreText.Display(kind) + " (" + CoreText.Display(source) + ")  ·  " + Path + " → " + NewValue;
            }
            return clock + CoreText.Display(Action switch {
                "exclude" => "暂停核对",
                "resume" => "恢复核对",
                "undo-removal" => "撤销移除确认",
                "confirm-removal" => "已确认移除",
                "absent" => "原路径已不存在，可能已移动或删除",
                "recycled" => "已观察到该路径移入 Windows 回收站",
                "returned" when OldValue == NewValue => "文件回到原路径，原基准复核通过",
                "returned" => "文件回到原路径，内容与原基准不符",
                _ => Action
            });
        }
    }
}

public sealed record FileEntry(
    string RelativePath,
    string State,
    long Bytes,
    long Seen,
    string? Expected,
    string? Actual,
    string Detail,
    bool Pending = false,
    PathEvent? LastPathEvent = null,
    long Generation = 0,
    bool IsPathChange = false
)
{
    public string Name => Path.GetFileName(RelativePath);
    public string Folder => Path.GetDirectoryName(RelativePath) is { Length: > 0 } dir ? dir : @"\";
    public string Size => Seen == 0 && Bytes == 0 ? "—" : Paths.Size(Bytes);
    public string When => Paths.Time(Seen);
    public string DisplayDetail => CoreText.Display(Detail);
    public string Kind =>
        State switch
        {
            "changed" when Detail == Catalog.AppendNote => CoreText.Display("内容追加"),
            "changed" when Detail == Catalog.SuspectedDamage => CoreText.Display("疑似损坏"),
            "missing" when IsPathChange => CoreText.Display("路径变动"),
            "new" => CoreText.Display("等待建档"),
            "reference" => CoreText.Display("等待核对"),
            "ok" => CoreText.Display(Pending ? "等待核对" : "通过"),
            _ => Catalog.Label(State),
        };
}

public sealed partial class Catalog
{
    public const int ViewPageSize = 150;

    public List<FileEntry> ReadFiles(string filter, string after)
    {
        using var c = Connect();
        using var q = Cmd(
            c,
            $"""
            SELECT f.path,f.state,f.bytes,f.seen,f.hash,f.actual,{FileDetail},f.due IS NOT NULL,
              h.time,h.action,h.path,h.oldhash,h.newhash,f.gen,{IsChange} FROM files f
            {ReportJoin}
            LEFT JOIN history h ON h.id={LastPathEvent("f")}
            WHERE f.path>$after {(policy == ReviewMode.Standard ? "AND f.state NOT IN ('missing','removed')" : "")} AND ($query='' OR instr(lower(f.path),lower($query))>0)
            ORDER BY f.path LIMIT $limit
            """,
            ("after", after),
            ("query", filter),
            ("limit", ViewPageSize + 1)
        );
        using var r = q.ExecuteReader();
        var entries = new List<FileEntry>();
        while (r.Read())
            entries.Add(
                new(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetInt64(2),
                    r.GetInt64(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetString(5),
                    r.GetString(6),
                    r.GetBoolean(7),
                    policy == ReviewMode.Standard || r.IsDBNull(8) ? null : new PathEvent(r.GetInt64(8), r.GetString(9), r.GetString(10),
                        r.IsDBNull(11) ? null : r.GetString(11), r.IsDBNull(12) ? null : r.GetString(12)), r.GetInt64(13), separateChanges && r.GetBoolean(14)
                )
            );
        return entries;
    }

    public List<Finding> RoundFindings(long round)
    {
        using var c = Connect();
        using var q = Cmd(
            c,
            $"""
            SELECT path,state,detail,expected,actual FROM exceptions WHERE round=$r {RoundFilter} ORDER BY path,id LIMIT 500
            """,
            ("r", round)
        );
        using var r = q.ExecuteReader();
        var rows = new List<Finding>();
        while (r.Read())
            rows.Add(
                new(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    0
                )
            );
        return rows;
    }
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DiskHashWatch;

// Numeric values are stored in user profiles. Smart is the pre-standard policy.
public enum ReviewMode { Strict = 0, Smart = 1, Custom = 2, Standard = 3 }

public sealed record Settings
{
    public string Root { get; init; } = "";
    public string Volume { get; init; } = "";
    public string RootFileId { get; init; } = "";
    public bool Enabled { get; init; }
    public int QuietSeconds { get; init; } = 300;
    public int IdleSeconds { get; init; } = 120;
    public int BusyLimit { get; init; } = 20;
    public DayOfWeek Weekday { get; init; } = DayOfWeek.Sunday;
    public int MinuteOfDay { get; init; } = 2 * 60;
    public long ScheduleFrom { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    public bool Weekly { get; init; } = true;
    public ReviewMode Review { get; init; } = ReviewMode.Standard;
    public bool GroupMissing { get; init; } = true;
    public bool QuietPathChanges { get; init; }
    public bool ReviewRecycleBin { get; init; } = true;
    public bool FindMoves { get; init; } = true;
    public bool LookupAuditEvents { get; init; }
    public string[] NewFileExclusions { get; init; } = [];

    internal bool IsSmart(bool option) => Review == ReviewMode.Smart || Review == ReviewMode.Custom && option;
    public bool SeparateFileChanges() => Review is ReviewMode.Standard or ReviewMode.Strict || IsSmart(QuietPathChanges);
    public bool ShowFileChanges() => Review != ReviewMode.Standard && SeparateFileChanges();
    public bool GroupByDirectory() => Review == ReviewMode.Strict ? GroupMissing : IsSmart(GroupMissing);
    public bool MarkRecycled() => Review == ReviewMode.Strict ? ReviewRecycleBin : IsSmart(ReviewRecycleBin);
    public bool IdentifyMoves() => Review == ReviewMode.Strict ? FindMoves : IsSmart(FindMoves);

    public static string Home =>
        ProfilePaths.StateHome(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    public static Settings Load() => Load(Home);

    public static Settings Load(string stateHome)
    {
        Settings value;
        try
        {
            using var file = File.OpenRead(Path.Combine(stateHome, "settings.json"));
            using var json = JsonDocument.Parse(file);
            value = json.Deserialize<Settings>() ?? throw new InvalidDataException("设置文件为空");
            // An unversioned profile predates Smart and requested full path visibility.
            if (!json.RootElement.TryGetProperty(nameof(Review), out _)) value = value with { Review = ReviewMode.Strict };
            else if (value.Review == ReviewMode.Smart) value = value with { Review = ReviewMode.Standard };
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
        if (value.Root == null || value.Volume == null || value.RootFileId == null
            || value.RootFileId.Length != 0 && !Native.ValidRootId(value.RootFileId)
            || value.Enabled && (string.IsNullOrWhiteSpace(value.Volume) || !Path.IsPathFullyQualified(value.Root))
            || value.QuietSeconds is < 1 or > 86400 || value.IdleSeconds is < 1 or > 3600
            || value.BusyLimit is < 1 or > 95 || !Enum.IsDefined(value.Weekday)
            || value.MinuteOfDay is < 0 or >= 1440)
            throw new InvalidDataException("设置文件包含无效的监控选项。");
        if (!Enum.IsDefined(value.Review) || value.NewFileExclusions == null || value.NewFileExclusions.Any(x => x == null))
            throw new InvalidDataException(CoreText.Display("设置文件包含无效的监控选项。"));
        value = value with { NewFileExclusions = ExclusionRules.Validate(value.NewFileExclusions) };
        if (value.Enabled) FolderAccess.RequireWindowsBinding(value.Root, value.Volume);
        return value;
    }

    public void Save() => Save(Home);

    public void Save(string stateHome)
    {
        Directory.CreateDirectory(stateHome);
        var configFile = Path.Combine(stateHome, "settings.json");
        var temp = configFile + "." + Guid.NewGuid().ToString("N") + ".new";
        try
        {
            File.WriteAllText(
                temp,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true })
            );
            File.Move(temp, configFile, true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    public string Database(string home)
    {
        FolderAccess.RequireWindowsBinding(Root, Volume);
        var scope = RootFileId.Length != 0
            ? "root-id|" + Volume.ToUpperInvariant() + "|" + RootFileId.ToUpperInvariant()
            : "volume-path|" + Volume.ToUpperInvariant() + "|" + Root[2..].ToUpperInvariant();
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        return Path.Combine(home, "collections", key + ".sqlite3");
    }

    internal string? ConnectedFormat()
    {
        FolderAccess.RequireWindowsBinding(Root, Volume);
        var format = FolderAccess.ConnectedFormat(Root, Volume);
        if (format != null && FolderAccess.HasStableIdentity(format) && RootFileId.Length == 0)
            throw new IOException(CoreText.Display("无法确认监控根目录身份。"));
        return format;
    }

    public DateTime LatestSlot(DateTime now)
    {
        var slot = now.Date.AddDays(-((7 + now.DayOfWeek - Weekday) % 7)).AddMinutes(MinuteOfDay);
        return slot > now ? slot.AddDays(-7) : slot;
    }

    public static string SlotKey(DateTime slot) =>
        slot.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static Settings Bind(string root, Settings options)
    {
        root = root.Trim();
        string format = FolderAccess.SupportedFormat(root);
        if (!Directory.Exists(root))
            throw new IOException("请选择在线的本机磁盘目录。");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (Paths.Inside(root, Home) || Paths.Inside(Home, root))
            throw new IOException("监控目录与校验数据库目录必须分开。");
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("请选择实际目录，避免通过链接或挂载目录跨盘读取。");
        string volume = Native.VolumeId(root);
        string id = FolderAccess.HasStableIdentity(format) ? Native.RootFileId(root, volume) : "";
        return options with { Root = root, Volume = volume, RootFileId = id, Enabled = true };
    }

    // Applying ordinary preferences to the active path keeps its existing baselines,
    // including after a live folder replacement. Explicitly selecting a case-sensitive
    // sibling still binds the other object.
    public Settings BindPreferences(string root)
    {
        var next = Bind(root, this);
        if (!Enabled || next.RootFileId.Length == 0 || !Volume.Equals(next.Volume, StringComparison.OrdinalIgnoreCase)
            || !Root.Equals(next.Root, StringComparison.OrdinalIgnoreCase)) return next;
        if (Root != next.Root && (!Directory.Exists(Root) || Native.RootFileId(Root, Volume) != next.RootFileId))
            return next;
        return RootFileId.Length == 0 ? next : next with { RootFileId = RootFileId };
    }
}

public static class Paths
{
    public static bool Inside(string root, string path)
    {
        var rel = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(rel)
            && rel != ".."
            && !rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    // A plain removal notification cannot establish a move to the per-user Recycle Bin.
    internal static bool IsRecycleItem(string absolute)
    {
        string root = Path.GetPathRoot(absolute)!;
        var parts = absolute[root.Length..].Split(Path.DirectorySeparatorChar);
        return parts.Length == 3 && parts[0].Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)
            && parts[1].StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
            && parts[2].StartsWith("$R", StringComparison.OrdinalIgnoreCase);
    }

    // MS-FSCC 5.3 reserves these names in the NTFS volume root. $Extend
    // contains the transaction manager, journal and other system namespaces.
    static readonly HashSet<string> NtfsRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Mft", "$MftMirr", "$LogFile", "$Volume", "$AttrDef", "$Bitmap",
        "$Boot", "$BadClus", "$Secure", "$UpCase", "$Extend"
    };

    internal static bool IsVolumeRoot(string root) =>
        Path.IsPathFullyQualified(root) && Path.GetPathRoot(root.AsSpan()).Length == root.Length;

    internal static bool Ignored(string relative, string root, string format)
    {
        if (!IsVolumeRoot(root)) return false;
        ReadOnlySpan<char> top = relative;
        int separator = top.IndexOfAny('\\', '/');
        if (separator >= 0) top = top[..separator];
        return top.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)
            || top.Equals("$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)
            || (top.StartsWith("$", StringComparison.Ordinal) && format.Equals("NTFS", StringComparison.OrdinalIgnoreCase)
                && NtfsRootNames.GetAlternateLookup<ReadOnlySpan<char>>().Contains(top));
    }

    public static string Size(long bytes) =>
        bytes < 1024 ? $"{bytes} B"
        : bytes < 1L << 20 ? $"{bytes / 1024d:0.0} KiB"
        : bytes < 1L << 30 ? $"{bytes / (double)(1L << 20):0.0} MiB"
        : bytes < 1L << 40 ? $"{bytes / (double)(1L << 30):0.0} GiB"
        : $"{bytes / (double)(1L << 40):0.00} TiB";

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public static string Time(long v) =>
        v <= 0
            ? "—"
            : DateTimeOffset.FromUnixTimeSeconds(v).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
}

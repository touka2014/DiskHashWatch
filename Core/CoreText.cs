using System.Globalization;

namespace DiskHashWatch;

// The catalog and worker keep their original diagnostics. Translate known application
// messages at display time so that existing databases work in every UI language.
public static class CoreText
{
    public static string Language { get => language; set => language = value; }
    static volatile string language = "zh-Hans";

    static readonly Dictionary<string, (string English, string Japanese)> Messages = new(StringComparer.Ordinal)
    {
        [CatalogFault.Missing] = ("The saved catalog is missing. Check its location. If necessary, restore a complete matching backup before retrying.", "元の検証データベースが見つかりません。保存場所を確認し、必要に応じて同じ時点の完全なバックアップを復元してから再試行してください。"),
        [CatalogFault.Empty] = ("The catalog is empty. Keep the existing files and check your backup before restoring.", "検証データベースが空です。既存のファイルを保管し、バックアップを確認してから復元してください。"),
        [CatalogFault.Orphan] = ("Only companion files remain. Keep all catalog and journal files together and check your backup before restoring.", "検証データベースの関連ファイルだけが残っています。データベースとログを保管し、バックアップを確認してから復元してください。"),
        [CatalogFault.Invalid] = ("The catalog is unrecognized or inconsistent. Keep the original files and check your backup before restoring.", "検証データベースの形式または内容に問題があります。元のファイルを保管し、バックアップを確認してから復元してください。"),
        [CatalogFault.Access] = ("The catalog is not writable. Check the read-only attribute and folder permissions.", "検証データベースに書き込めません。読み取り専用属性とフォルダーのアクセス権限を確認してください。"),
        [CatalogFault.Full] = ("Catalog storage is full. Free space on the drive containing the database and retry.", "検証データベースの保存先の容量が不足しています。保存先の空き容量を増やして再試行してください。"),
        [CatalogFault.LongPath] = ("System SQLite cannot use this long catalog path. Check the Windows version and catalog location.", "システムの SQLite はこの長いパスを使用できません。Windows のバージョンと検証データベースの保存場所を確認してください。"),
        [CatalogFault.Busy] = ("The catalog is busy. Wait for other operations to finish and retry.", "検証データベースは使用中です。他の操作が完了してから再試行してください。"),
        [CatalogFault.Unavailable] = ("Catalog unavailable. Check the path, drive connection, free space and permissions.", "検証データベースを利用できません。パス、ドライブの接続、空き容量、権限を確認してください。"),
        [Catalog.RepeatedMismatch] = ("Two stable reads differ from the baseline. Check a trusted copy.", "安定した2回の読み取りで基準値と不一致です。信頼できるコピーと比較してください。"),
        [Catalog.SuspectedDamage] = ("Potential corruption. Two reads disagree with the baseline despite unchanged identity, size and change time.", "2回とも不一致です。ファイル ID、サイズ、変更日時が同じため、破損の可能性があります。"),
        ["疑似损坏"] = ("Potential corruption", "破損の疑い"),
        ["内容追加"] = ("Appended", "追記あり"),
        ["仅追加日志内容"] = ("Log append only", "ログへの追記のみ"),
        ["未解决的内容差异"] = ("Unresolved mismatch", "未解決の不一致"),
        ["上次检测到内容不符，尚未重新验证"] = ("Earlier mismatch, not yet reverified", "前回の不一致を再検証できていません"),
        ["排除规则无效。请检查 {0}"] = ("Invalid exclusion rule. Check {0}", "除外ルールを確認してください。{0}"),
        ["暂停核对"] = ("Excluded", "検証対象外"),
        ["恢复核对"] = ("Verification resumed", "検証再開"),
        ["用户已暂停此文件的核对"] = ("The user excluded this file from verification.", "ユーザーがこのファイルを検証対象から除外しました。"),
        ["撤销移除确认"] = ("Removal confirmation undone", "削除確認を取り消しました"),
        ["此目录下有多项文件缺失"] = ("Multiple files are missing under this folder.", "このフォルダー内で複数のファイルが見つかりません。"),
        ["疑似移动"] = ("Possible move", "移動候補"),
        ["回收站待确认"] = ("Recycle Bin review", "ごみ箱・要確認"),
        ["文件标识与 SHA-256"] = ("file ID and SHA-256", "ファイル ID と SHA-256"),
        ["{0:N0} 项"] = ("{0:N0} items", "{0:N0} 件"),
        ["等待建档"] = ("Awaiting baseline", "基準値の登録待ち"),
        ["等待核对"] = ("Awaiting verification", "検証待ち"),
        ["通过"] = ("Verified", "一致"),
        ["内容不符"] = ("Hash mismatch", "ハッシュ不一致"),
        ["路径变动"] = ("Path changed", "パスの変更"),
        ["移入回收站"] = ("Recycled", "ごみ箱へ移動"),
        ["已记录路径变动，未读取文件"] = ("Path change recorded. File not read.", "パスの変更を記録しました。ファイルは未検証です。"),
        ["文件缺失"] = ("File missing", "ファイル欠落"),
        ["已确认移除"] = ("Removal confirmed", "削除確認済み"),
        ["改名"] = ("Renamed", "名前変更"),
        ["移动"] = ("Moved", "移動"),
        ["移动并改名"] = ("Moved and renamed", "移動と名前変更"),
        ["关联新位置"] = ("New location linked", "新しい場所に関連付け"),
        ["原路径已被另一文件占用，两处均按原基准复核"] = ("Another file now occupies the original path. Both locations are checked against the original baseline.", "元のパスは別のファイルが使用しています。両方の場所を元の基準値で検証します。"),
        ["监听通知"] = ("file notification", "変更通知"),
        ["NTFS 文件标识"] = ("NTFS file ID", "NTFS ファイル ID"),
        ["NTFS 日志与 SHA-256"] = ("NTFS journal and SHA-256", "NTFS ジャーナルと SHA-256"),
        ["用户指定与 SHA-256"] = ("user-selected, SHA-256 verified", "ユーザー指定、SHA-256 検証済み"),
        ["文件回到原路径，原基准复核通过"] = ("The file returned to its original path and matched its baseline.", "元のパスにファイルが戻り、元の基準値と一致しました。"),
        ["文件回到原路径，内容与原基准不符"] = ("The file returned to its original path with different content.", "元のパスにファイルが戻りましたが、内容が元の基準値と一致しません。"),
        ["用户已确认移除，文件返回时将与原基准复核"] = ("Removal confirmed. A returning file will be checked against the original baseline.", "削除確認済み。ファイルが戻った場合は元の基準値で再検証します。"),
        ["记录已变化，请刷新后重试"] = ("The file or record has changed. Refresh and try again.", "ファイルまたは記録が変化しました。更新してから再度お試しください。"),
        ["请选择监控目录内的普通文件"] = ("Choose a regular file inside the monitored folder.", "監視フォルダー内の通常のファイルを選択してください。"),
        ["所选位置已有不同的基准"] = ("The selected location already has a different baseline.", "選択した場所には異なる基準値が登録されています。"),
        ["所选位置已在复核另一条记录"] = ("The selected location is being checked for another missing file.", "選択した場所は別の欠落ファイルの移動先として検証中です。"),
        ["等待复核新位置的内容"] = ("Waiting to verify the file at its new location.", "移動先のファイルの検証待ちです。"),
        ["新位置未通过复核，已保留原路径和基准"] = ("The new location could not be confirmed. The original path and baseline were kept.", "移動先を確認できなかったため、元のパスと基準値を保持しました。"),
        ["已在新位置核对原基准"] = ("The original baseline was verified at the new location.", "移動先で元の基準値との一致を確認しました。"),
        ["读取失败"] = ("Read error", "読み取りエラー"),
        ["写入未结束"] = ("Still being written", "書き込み中"),
        ["进行中"] = ("In progress", "実行中"),
        ["有异常"] = ("Issues found", "異常あり"),
        ["目录覆盖不全"] = ("Incomplete directory coverage", "一部のフォルダーを列挙できません"),
        ["本轮未验证"] = ("Not verified in this run", "この回は未検証"),
        ["部分未验证"] = ("Partially verified", "一部未検証"),
        ["本轮未验证 {0:N0} 项"] = ("{0:N0} items not verified in this run", "今回未検証の項目は {0:N0} 件"),
        ["文件尚未到达稳定读取或重试时间，已保留后台复核任务"] = ("The file is waiting to settle or retry. Its background check remains queued.", "ファイルの安定または再試行を待っています。バックグラウンド検証は待機中です。"),
        ["无已建档文件"] = ("No files with baselines", "基準値の登録なし"),
        ["已核对项通过"] = ("Verified files passed", "検証したファイルはすべて一致"),
        ["本轮开始时另有 {0:N0} 项尚未建档"] = ("{0:N0} items had no baseline when this run started", "開始時点で基準値が未登録の項目は {0:N0} 件"),
        ["；目录枚举异常  "] = (". Directory enumeration error: ", "。フォルダー列挙エラー："),
        ["校验库格式无法识别。"] = ("Unrecognized catalog format.", "検証データベースの形式を認識できません。"),
        ["启动中"] = ("Starting", "起動中"),
        ["无法确认监控根目录身份。"] = ("Could not verify the monitored root directory identity.", "監視ルートフォルダーの識別情報を確認できません。"),
        ["发现文件"] = ("Finding files", "ファイルを検出中"),
        ["监听通知中断，正在重新核对监控范围"] = ("File notifications were interrupted. Rechecking the monitored folder.", "変更通知が中断したため、監視フォルダーを再確認しています。"),
        ["已暂停"] = ("Paused", "一時停止中"),
        ["监听中"] = ("Watching", "監視中"),
        ["等待恢复"] = ("Waiting to resume", "再開待ち"),
        ["等待磁盘空闲"] = ("Waiting for disk idle", "ディスクのアイドル待ち"),
        ["逐文件复核"] = ("Verifying files", "ファイルを検証中"),
        ["建立校验记录"] = ("Recording baseline", "基準値を登録中"),
        ["核对变动"] = ("Checking changes", "変更を確認中"),
        ["等待原监控卷重新连接"] = ("Waiting for the monitored volume to reconnect", "監視対象ボリュームの再接続待ち"),
        ["原卷已离线，进度已保留"] = ("The volume went offline. Progress was saved.", "ボリュームがオフラインになりました。進捗は保存済みです。"),
        ["无法读取物理盘活动率 · "] = ("Could not read physical disk activity · ", "物理ディスクの使用率を取得できません · "),
        ["磁盘负载暂不可用 · "] = ("Disk load is temporarily unavailable · ", "ディスクの負荷を一時的に取得できません · "),
        ["已确认新版并复读通过"] = ("New version accepted and verified by rereading", "新しい版を承認し、再読み取りで一致を確認しました"),
        ["实测 SHA-256 与已保存的校验值不同"] = ("The observed SHA-256 differs from the stored baseline.", "実測の SHA-256 が保存済みの基準値と一致しません。"),
        ["文件仍在写入，稍后重试"] = ("The file is still being written. It will be retried.", "ファイルへの書き込みが続いています。後ほど再試行します。"),
        ["原路径已不存在，可能已移动或删除"] = ("The original path no longer exists. The file may have been moved or deleted.", "元のパスが見つかりません。移動または削除された可能性があります。"),
        ["上级目录已移动或删除"] = ("The parent folder was moved or deleted.", "親フォルダーが移動または削除されました。"),
        ["已观察到该路径移入 Windows 回收站"] = ("A move to the Windows Recycle Bin was observed.", "Windows のごみ箱への移動を検出しました。"),
        ["磁盘计数器采样无效。"] = ("The disk counter sample was invalid.", "ディスクカウンターのサンプルが無効です。"),
        ["无缓存读取不可用 · "] = ("Unbuffered file reads are unavailable · ", "非バッファー読み取りを利用できません · "),
        ["Windows 性能计数器不可用 ("] = ("Windows performance counter unavailable (", "Windows パフォーマンスカウンターを利用できません ("),
        ["物理盘性能数据为空。"] = ("No physical disk performance data was returned.", "物理ディスクのパフォーマンスデータを取得できません。"),
        ["无法定位监控卷对应的物理盘性能实例。"] = ("No physical disk performance counter instance was found for the monitored volume.", "監視対象の物理ディスクに対応するカウンターが見つかりません。"),
        ["路径指向其他位置或卷，已跳过读取。"] = ("Skipped a path that points to a different location or volume.", "別の場所またはボリュームを指すパスの読み取りをスキップしました。"),
        ["仅支持本机 NTFS、ReFS、exFAT 和 FAT32 卷。请选择这些卷上的目录。"] = ("Choose a folder on a local NTFS, ReFS, exFAT, or FAT32 volume.", "ローカルの NTFS、ReFS、exFAT、FAT32 ボリューム上のフォルダーを選択してください。"),
        ["虚拟设备"] = ("Virtual device", "仮想デバイス"),
        ["虚拟磁盘"] = ("Virtual disk", "仮想ディスク"),
        ["存储空间"] = ("Storage Spaces", "記憶域スペース"),
        ["设置文件为空"] = ("The settings file is empty.", "設定ファイルが空です。"),
        ["设置文件包含无效的监控选项。"] = ("The settings file contains invalid monitoring options.", "設定ファイルに無効な監視オプションがあります。"),
        ["无法确认目录如何区分大小写。请连接原卷并确认对目录的读取权限后重试。"] = ("Could not determine the folder’s case-sensitivity rules. Reconnect the original volume and check your access to the folder.", "フォルダーで大文字と小文字を区別するか確認できません。元のボリュームの接続とフォルダーのアクセス権を確認してください。"),
        ["请选择在线的本机磁盘目录。"] = ("Choose a folder on a connected local drive.", "接続中のローカルディスクにあるフォルダーを選択してください。"),
        ["监控目录与校验数据库目录必须分开。"] = ("The monitored folder and catalog folder must be separate.", "監視フォルダーとデータベースのフォルダーは別々に指定してください。"),
        ["请选择实际目录，避免通过链接或挂载目录跨盘读取。"] = ("Choose a folder directly on the disk, outside links and mount points.", "リンク先やマウント先を避け、ディスク上のフォルダーを直接選択してください。"),
        ["清单第 {0} 行不是标准 SHA-256 记录。"] = ("Manifest line {0} is not a valid SHA-256 entry.", "マニフェストの {0} 行目は有効な SHA-256 レコードではありません。"),
        ["清单第 {0} 行路径无效或超出监控范围。"] = ("Manifest line {0} contains an invalid path or a path outside the monitored folder.", "マニフェストの {0} 行目のパスが無効か、監視対象の範囲外です。"),
        ["第 {0} 行与已有基准冲突，整次导入已撤销。\n{1}"] = ("Line {0} conflicts with an existing baseline. The entire import was rolled back.\n{1}", "{0} 行目が既存の基準値と競合するため、インポート全体を取り消しました。\n{1}"),
    };
    static readonly string[] DiagnosticPrefixes =
        ["无法读取物理盘活动率 · ", "磁盘负载暂不可用 · ", "Windows 性能计数器不可用 (", "无缓存读取不可用 · "];

    public static string Display(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var code = Language;
        if (code == "zh-Hans") return raw;
        if (Messages.TryGetValue(raw, out var entry))
            return code == "ja" ? entry.Japanese : entry.English;
        foreach (var prefix in DiagnosticPrefixes)
            if (raw.StartsWith(prefix, StringComparison.Ordinal))
                return Display(prefix) + Display(raw[prefix.Length..]);
        return raw;
    }

    public static string Format(string template, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Display(template), args);
}

namespace DiskHashWatch;

internal static class DynamicUiStrings
{
    internal static void Add(Action<string, string, string, string> add)
    {
        add("UI.SameHashLocations", "已记录相同 SHA-256 的位置（最多 4 个）", "Locations with the same recorded SHA-256 (up to 4)", "記録済み SHA-256 が一致する場所（最大 4 件）");
        add("View.Disk", "磁盘 {0}", "Disk {0}", "ディスク {0}");
        add("View.Unreadable", "无法读取", "Unreadable", "読み取り不可");
        add("View.Apply", "应用设置", "Apply settings", "設定を適用");
        add("View.StartupRecovery",
            "未能启动监控。请检查监控目录和校验库后重新应用设置。\n{0}",
            "Monitoring could not start. Check the monitored folder and catalog, then apply the settings again.\n{0}",
            "監視を開始できませんでした。監視フォルダーと検証データベースを確認し、設定を再度適用してください。\n{0}");
        add("View.SaveFailed", "无法应用设置。\n{0}", "Could not apply settings.\n{0}", "設定を適用できませんでした。\n{0}");
        add("View.RetireError",
            "新设置已生效。先前的监控任务在退出时报告了错误。\n{0}",
            "The new settings are active. The previous monitor reported an error while stopping.\n{0}",
            "新しい設定を適用しました。以前の監視タスクは終了時にエラーを報告しました。\n{0}");
        add(
            "View.Offline",
            "尚未连接校验数据库",
            "No integrity database connected",
            "検証データベースに未接続"
        );
        add(
            "View.WaitingSetup",
            "等待设置监控目录",
            "Waiting for a monitored folder",
            "監視フォルダーの設定待ち"
        );
        add("View.Load", "物理盘活动率  {0}", "Disk activity  {0}", "ディスク稼働率  {0}");
        add("View.JournalMode", "{0} · USN 变更日志", "{0} · USN change journal", "{0} · USN 変更ジャーナル");
        add("View.NotifyMode", "{0} · 目录通知与盘点", "{0} · Folder notifications and scans", "{0} · フォルダー通知と再走査");
        add("View.ScanMode", "{0} · 定期目录盘点", "{0} · Scheduled folder scans", "{0} · 定期フォルダースキャン");
        add("View.FolderMode", "文件夹", "Folder", "フォルダー");
        add("View.NoSchedule", "周复核  —", "Weekly verification  —", "週次検証  —");
        add(
            "View.FilesSetup",
            "选择监控目录后将在这里显示文件记录。",
            "Choose a monitored folder to see file records here.",
            "監視フォルダーを選択すると、ここにファイルが表示されます。"
        );
        add("View.IssueCount", "共 {0:N0} 项", "Issues: {0:N0}", "異常 {0:N0} 件");
        add(
            "View.NoHistory",
            "暂无复核计划记录",
            "No verification history",
            "検証履歴はありません"
        );
        add("View.NoRecords", "0 条记录", "0 records", "0 件");
        add("View.Paused", "已暂停", "Paused", "一時停止中");
        add(
            "View.Waiting",
            "等待文件变动或计划任务",
            "Waiting for file changes or a scheduled verification",
            "ファイルの変更または定期検証を待機中"
        );
        add(
            "View.Weekly",
            "{0}  {1}  完整复核",
            "Full verification · {0} at {1}",
            "完全検証 · {0} {1}"
        );
        add("View.WeeklyOff", "每周复核已关闭", "Weekly verification is off", "週次検証は無効です");
        add("View.Resume", "继续", "Resume", "再開");
        add(
            "View.ResumeTasks",
            "继续后台任务",
            "Resume background tasks",
            "バックグラウンド処理を再開"
        );
        add(
            "View.InventoryError",
            "目录枚举异常  ·  {0}",
            "Folder enumeration issue  ·  {0}",
            "フォルダー一覧の取得エラー  ·  {0}"
        );
        add(
            "View.TotalBytes",
            "SHA-256    ·    已建档大小  {0}",
            "SHA-256    ·    Indexed size  {0}",
            "SHA-256    ·    登録済み容量  {0}"
        );
        add(
            "View.Alert",
            "发现待核实文件 {0:N0} 个。",
            "Files requiring review: {0:N0}.",
            "確認が必要なファイルが {0:N0} 件あります。"
        );
        add(
            "View.IssuesFiltered",
            "没有匹配的校验记录",
            "No matching results",
            "条件に一致する異常はありません"
        );
        add(
            "View.IssuesClear",
            "没有待核实的异常文件",
            "No files require review",
            "確認が必要なファイルはありません"
        );
        add("View.First500", "显示前 500 项", "Showing the first 500", "最初の 500 件を表示");
        add("View.HistoryCount", "最近 {0:N0} 轮", "Recent runs: {0:N0}", "最近の検証 {0:N0} 回");
        add(
            "View.FilesFiltered",
            "没有匹配的文件记录",
            "No matching file records",
            "条件に一致するファイルはありません"
        );
        add(
            "View.FilesEmpty",
            "尚无文件记录，空闲建档后会自动更新。",
            "File records will appear after indexing during idle time.",
            "ディスクのアイドル時に登録されたファイルが表示されます。"
        );
        add(
            "View.Page",
            "第 {0:N0} 页    ·    本页 {1:N0} 条",
            "Page {0:N0}    ·    Records on this page: {1:N0}",
            "{0:N0} ページ    ·    このページに {1:N0} 件"
        );
        add(
            "View.StatusError",
            "读取监控状态失败  ·  {0}",
            "Could not read monitoring status  ·  {0}",
            "監視状態を取得できません  ·  {0}"
        );
        add(
            "View.RoundHeading",
            "第 {0:N0} 轮   ·   {1}   ·   异常 {2:N0} 项",
            "Run {0:N0}   ·   {1}   ·   Issues: {2:N0}",
            "第 {0:N0} 回   ·   {1}   ·   異常 {2:N0} 件"
        );
        add(
            "View.NoIssuesYet",
            "当前已核对项未发现异常",
            "No issues found so far",
            "これまでの検証で異常はありません"
        );
        add(
            "View.NoRoundIssues",
            "本轮没有异常记录",
            "No issues in this run",
            "この検証で異常はありません"
        );
        add("View.Loading", "正在读取…", "Loading…", "読み込み中…");
        add(
            "View.NoRoundDetail",
            "本轮没有异常明细",
            "No issue details are available for this run",
            "この検証の異常の詳細はありません"
        );
        add(
            "View.AboutBody",
            "DiskHashWatch {0}\n磁盘文件完整性监控\n\nSHA-256  ·  SQLite  ·  Windows x64",
            "DiskHashWatch {0}\nDisk file integrity monitoring\n\nSHA-256  ·  SQLite  ·  Windows x64",
            "DiskHashWatch {0}\nディスク上のファイルの整合性を監視\n\nSHA-256  ·  SQLite  ·  Windows x64"
        );
        add(
            "View.SelectFolder",
            "选择监控目录",
            "Choose a folder to monitor",
            "監視フォルダーを選択"
        );
        add(
            "View.Range",
            "{0}应在 {1}–{2} 之间。",
            "{0} must be between {1} and {2}.",
            "{0}には {1} ～ {2} の値を指定してください。"
        );
        add(
            "View.TimeFormat",
            "请输入 24 小时制时间，例如 02:00。",
            "Enter a time in 24-hour format, such as 02:00.",
            "時刻は 02:00 のように 24 時間形式で入力してください。"
        );
        add(
            "View.ChangeVolumeBody",
            "此路径现在属于另一块卷。要为新卷建立独立的监控记录吗？",
            "This path now points to a different volume. Create a separate monitoring record for the new volume?",
            "このパスは別のボリュームを指しています。新しいボリューム用に監視記録を作成しますか？"
        );
        add("View.ChangeVolume", "变更监控卷", "Change monitored volume", "監視ボリュームの変更");
        add(
            "View.AcceptBody",
            "确认这是你主动修改并核实过的版本？\n\n{0}\n\n软件会重读该文件，仅在实测值与本次选中的版本一致时替换基准。",
            "Have you checked that this change was intentional?\n\n{0}\n\nDiskHashWatch will read the file again and replace its baseline only if the hash matches the selected version.",
            "意図した変更であることを確認しましたか？\n\n{0}\n\nファイルを再度読み取り、ハッシュが選択したバージョンと一致する場合のみ基準値を更新します。"
        );
        add("View.Accept", "接受新版本", "Accept new version", "新しいバージョンを承認");
        add("View.ConfirmRemovalBody", "确认此文件是有意移除的吗？\n\n{0}\n\n将保留原 SHA-256 和历史，并从异常列表及后续复核中移除该项。文件回到原路径后会自动按原基准复核。",
            "Was this file intentionally removed?\n\n{0}\n\nIts SHA-256 and history will be kept. The issue will be cleared and future runs will skip the absent file. If it returns, it will be checked against the original baseline.",
            "このファイルは意図して削除されましたか？\n\n{0}\n\n元の SHA-256 と履歴を保持し、異常一覧と今後の検証対象から外します。元のパスに戻った場合は元の基準値で再検証します。");
        add("View.RelinkBody", "原路径：{0}\n新位置：{1}\n\n将在磁盘空闲时重新读取所选文件。只有 SHA-256 与原基准一致且原路径仍然缺失时，才会将两条记录合并。",
            "Original path: {0}\nSelected location: {1}\n\nThe selected file will be reread when the disk is idle. The records will be merged only if its SHA-256 matches the original baseline and the original path is still absent.",
            "元のパス：{0}\n選択した場所：{1}\n\nディスクがアイドルのときに選択したファイルを読み直します。SHA-256 が元の基準値と一致し、元のパスが引き続き存在しない場合にのみ記録を統合します。");
        add(
            "View.EnableFirst",
            "请先启用监控。",
            "Enable monitoring first.",
            "先に監視を有効にしてください。"
        );
        add(
            "View.ImportFilter",
            "SHA-256 校验清单|*.sha256;*.sha256sum;*.txt|所有文件|*.*",
            "SHA-256 manifests|*.sha256;*.sha256sum;*.txt|All files|*.*",
            "SHA-256 マニフェスト|*.sha256;*.sha256sum;*.txt|すべてのファイル|*.*"
        );
        add(
            "View.ImportBody",
            "将所选清单作为可信原件的记录。文件路径应相对于监控目录。如有记录与现有基准冲突，整次导入将撤销。继续吗？",
            "Trust the hashes in this manifest as reference values? Paths must be relative to the monitored folder. If any entry conflicts with an existing baseline, the entire import will be rolled back.",
            "このマニフェストのハッシュを信頼済みの基準値として登録しますか？ パスは監視フォルダーからの相対パスで指定してください。既存の基準値と競合すると、インポート全体が取り消されます。"
        );
        add(
            "View.Import",
            "导入可信清单",
            "Import a trusted manifest",
            "信頼済みマニフェストのインポート"
        );
        add(
            "View.ImportResult",
            "已登记 {0:N0} 条可信基准，空闲时将核对对应文件。",
            "Trusted baselines registered: {0:N0}. The files will be verified during idle time.",
            "信頼済みの基準値を {0:N0} 件登録しました。アイドル時に対応するファイルを検証します。"
        );
        add("View.ImportDone", "导入完成", "Import complete", "インポート完了");
        add(
            "View.SelectRound",
            "请先选择一轮复核记录。",
            "Select a verification run first.",
            "先に検証履歴を選択してください。"
        );
        add("View.IssuesFilename", "异常文件.jsonl", "File issues.jsonl", "異常ファイル.jsonl");
        add("View.RoundFilename", "复核-{0}.jsonl", "Verification-{0}.jsonl", "検証-{0}.jsonl");
        add(
            "View.HashFilter",
            "SHA-256 校验清单|*.sha256",
            "SHA-256 manifests|*.sha256",
            "SHA-256 マニフェスト|*.sha256"
        );
        add(
            "View.ReportFilter",
            "JSON Lines 报告|*.jsonl",
            "JSON Lines reports|*.jsonl",
            "JSON Lines レポート|*.jsonl"
        );
        add(
            "View.ExportLocation",
            "请选择监控目录和内部数据库目录之外的报告文件夹。",
            "Choose a reports folder outside both the monitored folder and the internal database folder.",
            "監視フォルダーと内部データベースのフォルダーの外にあるレポートフォルダーを選択してください。"
        );
        add(
            "View.ExportManifest",
            "导出 SHA-256 校验清单",
            "Export SHA-256 manifest",
            "SHA-256 マニフェストのエクスポート"
        );
        add("View.ExportReport", "导出报告", "Export report", "レポートのエクスポート");
        add("View.ExportResult", "已导出到\n{0}", "Exported to\n{0}", "エクスポート先\n{0}");
        add("View.ExportDone", "导出完成", "Export complete", "エクスポート完了");
        add(
            "View.NoVolumes",
            "没有可显示的本机卷",
            "No local volumes to display",
            "表示するローカルボリュームがありません"
        );
        add("View.Machine", "本机磁盘", "Local disks", "ローカルディスク");
        add("View.OtherDevices", "其他设备", "Other devices", "その他のデバイス");
        add("View.LocalVolume", "本地卷", "Local volume", "ローカルボリューム");
        add(
            "View.Usage",
            "已用 {0}    ·    可用 {1}    ·    容量 {2}",
            "Used {0}    ·    Free {1}    ·    Capacity {2}",
            "使用済み {0}    ·    空き {1}    ·    容量 {2}"
        );
        add("View.NoFolder",
            "此卷未设置监控目录",
            "No monitored folder on this volume",
            "このボリュームには監視フォルダーが設定されていません"
        );
        add("View.Disconnected", "未连接", "Disconnected", "未接続");
        add("View.Copied", "已复制", "Copied", "コピー済み");
        add("View.VolumesCount", "共 {0} 卷", "{0} volumes", "{0} ボリューム");
        add("View.VolumesHint", "双击磁盘卷或按 Enter 查看详情，按 Esc 返回", "Double-click a volume or press Enter for details. Press Esc to return.", "ダブルクリックまたは Enter で詳細を開き、Esc で戻ります");
        add("View.MonitoringActive", "正在监控", "Monitoring", "監視中");
        add("View.MonitoringInactive", "此卷尚未启用完整性监控", "Integrity monitoring is not active on this volume.", "このボリュームでは整合性監視が有効になっていません。");
        add("View.HddGuidance", "机械硬盘非常适合长期归档守护：启用后按空闲门控顺序无缓存读取，物理盘忙时自动让行。", "Ideal for long-term archival protection: sequential unbuffered reads yield automatically when the disk is busy.", "長期アーカイブの保護に適しています。空き時間にシーケンシャル非キャッシュ読み取りを行い、高負荷時は自動待機します。");
        add("View.SsdGuidance", "支持对此卷上的重要归档目录建立不可自动覆盖的 SHA-256 基准，按空闲条件在后台持续守护。", "Protect important archive folders on this volume with immutable SHA-256 baselines and background idle checks.", "重要なアーカイブフォルダーに自動上書きされない SHA-256 基準を作成し、バックグラウンドで継続検証します。");
        add("View.TrackingNtfs", "实时目录通知 · 支持 USN 变更日志与文件 ID 移动跟踪", "Live directory notifications · USN change journal & file-ID move tracking", "リアルタイム通知 · USN 変更ジャーナルとファイル ID 移動追跡に対応");
        add("View.TrackingPortable", "实时目录通知 · 定期目录元数据盘点", "Live directory notifications · periodic metadata scans", "リアルタイム通知 · 定期メタデータ走査");
        add("View.TrackingUnsupported", "当前文件系统不支持监控（仅支持 NTFS、ReFS、exFAT、FAT32）", "Unsupported filesystem (requires NTFS, ReFS, exFAT, or FAT32)", "未対応のファイルシステムです（NTFS、ReFS、exFAT、FAT32 のみ対応）");
        add("View.VolumeIndexedSummary", "已建档 {0:N0} 个文件 · {1} · 当前异常 {2:N0} 项", "Files indexed {0:N0} · {1} · Active issues {2:N0}", "登録済み {0:N0} 件 · {1} · 異常 {2:N0} 件");
    }
}

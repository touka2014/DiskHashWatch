namespace DiskHashWatch;

internal static class ReviewStrings
{
    internal static void Add(Action<string, string, string, string> add)
    {
        add("Review.Title", "结果与通知", "Results and notifications", "結果と通知");
        add("Review.Mode", "校验模式", "Review mode", "検証モード");
        add("Review.Strict", "严格模式", "Strict", "厳格モード");
        add("Review.Smart", "智能模式（旧）", "Smart (legacy)", "スマート（旧）");
        add("Review.Activity", "文件变动", "File activity", "ファイルの変動");
        add("Review.ActivityInfo", "变动单独统计，文件返回后按原基准校验。", "Activity is separate. Returning files are checked against their original baseline.", "変動は別集計です。元の場所に戻ると元の基準値で検証します。");
        add("Review.AllChanges", "全部变动", "All activity", "すべての変動");
        add("Review.FilterChanges", "筛选文件变动", "Filter file activity", "ファイルの変動を絞り込む");
        add("Review.ActivityEmpty", "没有符合条件的文件变动", "No matching file activity", "該当するファイルの変動はありません");
        add("Review.ChangeDetails", "变动详情", "Activity details", "変動の詳細");
        add("Review.FindChanges", "搜索文件变动", "Search file activity", "ファイルの変動を検索");
        add("Review.Quiet", "观察到的删除和移动仅记入文件变动", "Log observed deletions and moves without alerts", "検出した削除と移動は通知せずに記録する");
        add("Review.GroupInfo", "此目录下的变动已记录。双击或按 Enter 查看文件。", "Changes in this folder are recorded. Double-click or press Enter to view the files.", "このフォルダーの変動を記録しました。ダブルクリックまたは Enter でファイルを表示します。");
        add("Review.Custom", "自定义（高级）", "Custom (advanced)", "カスタム（詳細）");
        add("Review.Help", "标准模式仅提醒内容风险。删除、移动或原因不明的缺失均不提醒。严格模式会单独列出文件变动。两种模式都保留原 SHA-256。", "Standard only notifies of content risks. Deletions, moves and unexplained absences are silent. Strict also lists file activity. Both retain original digests.", "標準では内容のリスクのみ通知し、削除・移動・原因不明の欠落は通知しません。厳格では変動を別に表示します。元の SHA-256 は保持されます。");
        add("Review.Group", "合并同一目录下的缺失记录", "Group missing files by folder", "欠落したファイルをフォルダー単位でまとめる");
        add("Review.Recycle", "标记移入回收站的文件", "Label moves to the Recycle Bin", "ごみ箱に移動されたファイルを示す");
        add("Review.Moves", "标出文件标识和摘要都匹配的移动候选", "Highlight moves matching both ID and digest", "ファイル ID とハッシュが一致する移動候補を表示");
        add("Review.Audit", "允许按需查询现有 Windows 安全日志", "Allow on-demand Windows Security log lookup", "必要に応じて Windows セキュリティログを参照");
        add("Review.AuditHelp", "仅在单击“查询来源”时读取已有记录，不更改系统审计策略。", "Only “Look up source” reads existing events. Audit policy is unchanged.", "「操作元を検索」でのみ既存のイベントを読み取ります。監査ポリシーは変更しません。");
        add("Review.Rules", "新文件排除规则", "New file exclusions", "新規ファイルの除外");
        add("Review.RulesHelp", "每行一条，例如 *.tmp、cache\\ 或 notes.txt。相对路径区分大小写。规则只跳过新建档，已有基准请在文件记录中单独管理。", "One per line, such as *.tmp, cache\\ or notes.txt. Relative paths are case-sensitive. Manage existing baselines separately in Files.", "1 行に 1 件。例 *.tmp、cache\\、notes.txt。相対パスは大文字と小文字を区別します。既存の基準値はファイル一覧で個別に管理してください。");
        add("Review.AddFile", "添加文件…", "Add file…", "ファイルを追加…");
        add("Review.AddFolder", "添加目录…", "Add folder…", "フォルダーを追加…");
        add("Review.Clear", "清空规则", "Clear rules", "ルールをクリア");
        add("Review.RuleChange", "监控位置已更改。要将这些新文件排除规则也应用到 {0} 吗？", "Apply these new-file exclusions to the new location {0}?", "新しい監視先 {0} にも新規ファイルの除外ルールを適用しますか？");
        add("Review.RuleScope", "请在所选监控目录内选择文件或子目录。", "Choose a file or subfolder inside the monitored folder.", "監視フォルダー内のファイルまたはサブフォルダーを選択してください。");
        add("Review.Filter", "筛选记录", "Filter records", "記録を絞り込む");
        add("Review.all", "全部结果", "All results", "すべての結果");
        add("Review.changed", "内容不符", "Hash mismatches", "ハッシュ不一致");
        add("Review.missing", "文件缺失", "Missing files", "欠落ファイル");
        add("Review.moves", "疑似移动", "Possible moves", "移動候補");
        add("Review.recycled", "移入回收站", "Recycle Bin", "ごみ箱への移動");
        add("Review.errors", "读取异常", "Read problems", "読み取りの問題");
        add("Review.removed", "已确认移除", "Confirmed removals", "削除確認済み");
        add("Review.excluded", "已暂停核对", "Excluded files", "検証対象外");
        add("Review.Flat", "逐条显示", "Show individually", "個別表示");
        add("Review.All", "全选结果", "Select results", "結果を全選択");
        add("Review.Count", "共 {0:N0} 项", "Total {0:N0}", "計 {0:N0} 件");
        add("Review.Selected", "已选 {0:N0} 项", "{0:N0} selected", "{0:N0} 件選択");
        add("Review.Open", "展开目录", "Open group", "展開");
        add("Review.Undo", "撤销确认…", "Undo removal…", "確認を取り消す…");
        add("Review.Confirm", "确认移除 {0:N0} 项…", "Confirm {0:N0} removals…", "{0:N0} 件の削除を確認…");
        add("Review.RemovalBody", "请核对以下 {0:N0} 条缺失记录。确认后将停止复核这些路径，保留原基准。若文件返回，程序会重新核对。此操作不会删除磁盘文件。", "Review all {0:N0} missing paths. Confirmation stops checks and retains each baseline for returning files. This does not delete files from disk.", "欠落した {0:N0} 件を確認してください。確認後は検証を停止し、ファイルが戻ると元の基準値で再検証します。ディスク上のファイルは削除しません。");
        add("Review.UndoBody", "将以下 {0:N0} 条记录重新加入复核。仍然缺失的文件将再次报告异常。", "Recheck these {0:N0} paths. Files still missing will be reported again.", "以下の {0:N0} 件を再検証します。見つからない場合は再び異常として報告します。");
        add("Review.Cancel", "取消", "Cancel", "キャンセル");
        add("Review.Apply", "确认", "Confirm", "確認");
        add("Review.Pause", "暂停此文件核对…", "Exclude file…", "検証から除外…");
        add("Review.Resume", "恢复核对…", "Resume checks…", "検証を再開…");
        add("Review.PauseBody", "暂停核对以下文件，保留 SHA-256。恢复前程序不会报告其后续内容变化或缺失。", "Keep the SHA-256 but stop checking this file. Changes or absence will not be reported until you resume checks.", "SHA-256 を保持して検証を停止します。再開するまで変更や欠落は報告されません。");
        add("Review.ResumeBody", "用原始基准重新核对以下文件。", "Recheck this file against its retained baseline.", "元の基準値でファイルを再検証します。");
        add("Review.Candidate", "复核并关联…", "Verify and link…", "検証して関連付け…");
        add("Review.Proof", "标识和摘要匹配 · {0}", "Matching ID and digest · {0}", "ID とハッシュが一致 · {0}");
        add("Review.watch", "目录通知记录了路径消失", "Removal notification", "パスの消失を検出");
        add("Review.delete", "USN 记录了删除", "USN deletion", "USN 削除");
        add("Review.rename", "USN 记录了旧名称", "USN old name", "USN 旧名");
        add("Review.none", "首次观察到缺失", "Missing first observed", "欠落を初めて検出");
        add("Review.LookUp", "查询来源", "Look up source", "操作元を検索");
        add("Review.NoAudit", "未找到对应的删除访问记录。日志可能未启用或已过期。", "No matching delete access was found. Logging may be disabled or the record expired.", "対応する削除アクセスが見つかりません。監査が無効か、記録の期限が切れています。");
        add("Review.AuditResult", "以下进程使用过删除权限，移动或重命名也可能产生该记录。无法据此判断用户意图。", "These processes used delete access. Moves and renames can also cause this event. User intent is unknown.", "以下のプロセスは削除権限を使用しました。移動や名前変更でも記録されるため、操作の意図は不明です。");
        add("Review.AuditDenied", "无法读取 Windows 安全日志。请检查读取权限。", "Windows Security log unavailable. Check read access.", "Windows セキュリティログを読み取れません。権限を確認してください。");
        add("Review.Idle", "还需连续空闲 {0} 秒", "Needs {0} more idle seconds", "あと {0} 秒のアイドル待ち");
        add("Review.Round", "本轮剩余 {0:N0} / {1:N0}", "Run · {0:N0} of {1:N0} left", "今回の残り {0:N0} / {1:N0}");
        add("Review.Progress", "已读取 {0} / {1}", "Read {0} / {1}", "読み取り {0} / {1}");
        add("Review.Single", "此类记录需要逐项查看。", "Review these records individually.", "これらの記録は個別に確認してください。");
        add("Review.Mixed", "请选择同一类型的记录进行处理。", "Select records of the same type to continue.", "同じ種類の記録を選択してください。");
        add("Review.ExpandHint", "双击目录或按 Enter 查看其中的文件。", "Double-click a group or press Enter to view its files.", "ダブルクリックまたは Enter でグループを表示します。");
    }
}

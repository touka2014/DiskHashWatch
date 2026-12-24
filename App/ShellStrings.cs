namespace DiskHashWatch;

internal static class ShellStrings
{
    internal static void Add(Action<string, string, string, string> add)
    {
        add("Shell.Standard", "标准模式", "Standard", "標準モード");
        add("Shell.Home", "校验概览", "Overview", "検証の概要");
        add("Shell.View", "视图(_V)", "_View", "表示(_V)");
        add("Shell.Baseline", "基准(_B)", "_Baselines", "基準値(_B)");
        add("Shell.Tools", "工具(_T)", "_Tools", "ツール(_T)");
        add("Shell.Exit", "退出并停止监控…", "Exit and stop monitoring…", "監視を停止して終了…");
        add("Shell.ExitAsk", "退出后将停止后台监控和定期校验。是否退出？", "Exit and stop monitoring and scheduled verification?", "終了すると監視と定期検証が停止します。終了しますか？");
        add("Shell.Guide", "校验结果说明", "Understanding results", "検証結果の見方");
        add("Shell.GuideText", "内容不符表示文件与可信基准有差异，正常编辑也可能导致差异。请先核对可信副本。未完成表示部分内容尚未得到可靠验证。标准模式不报告删除或移动。", "A mismatch may also be an intentional edit. Check a trusted copy before accepting changes. Incomplete means some data could not be verified. Standard mode does not report deletions or moves.", "編集によっても不一致は発生します。承認前に信頼できるコピーと照合してください。未完了は検証できない項目がある状態です。標準モードでは削除と移動は通知しません。");
        add("Shell.Keys", "键盘快捷键", "Keyboard shortcuts", "キーボード操作");
        add("Shell.KeysText", "Ctrl+O　选择监控位置\nCtrl+F　查找当前列表\nCtrl+,　设置\nF5　刷新视图\nEsc　收起详情或返回磁盘卷列表\nAlt+F4　关闭窗口", "Ctrl+O　Select location\nCtrl+F　Find in current list\nCtrl+,　Settings\nF5　Refresh\nEsc　Close details or return to volumes\nAlt+F4　Close window", "Ctrl+O　監視場所を選択\nCtrl+F　リスト内検索\nCtrl+,　設定\nF5　更新\nEsc　詳細を閉じるかボリューム一覧に戻る\nAlt+F4　ウィンドウを閉じる");
        add("Shell.Plan", "校验计划", "Schedule", "検証スケジュール");
        add("Shell.Results", "查看校验报告", "View report", "レポートを見る");
        add("Shell.Recent", "近期复核", "Recent checks", "最近の検証");
        add("Shell.AllHistory", "查看历史", "View history", "履歴を表示");
        add("Shell.Latest", "导出最近一轮报告…", "Export latest report…", "最新のレポートを出力…");
        add("Shell.Review", "审阅内容差异", "Review changes", "内容の差分を確認");
        add("Shell.Vault", "保留的基准", "Retained baselines", "保持中の基準値");
        add("Shell.VaultInfo", "已建档 {0:N0} 项，共 {1}。保留的基准数与每轮实际核对数可能不同。导出 SHA-256 清单可备份在档摘要。", "Files indexed {0:N0} · {1}. Retained baselines and verified files can differ. Export a SHA-256 manifest to back up active digests.", "登録済み {0:N0} 件、合計 {1}。保持中の基準値と各回の照合件数は異なる場合があります。SHA-256 一覧で登録済みの値を保存できます。");
        add("Shell.Find", "在当前列表中查找", "Find in list", "リスト内検索");
        add("Shell.Compact", "紧凑行高", "Compact rows", "行を狭くする");
        add("Shell.Details", "显示或收起详情", "Toggle details", "詳細の表示切替");
        add("Shell.Runtime", "运行详情", "Monitor details", "動作の詳細");
        add("Shell.Pass", "本轮未发现内容异常", "No mismatch in this check", "今回の検証で不一致なし");
        add("Shell.Nothing", "尚无可核对的文件", "No files to verify yet", "検証対象がありません");
        add("Shell.First", "尚未完成首次复核", "Waiting for the first completed check", "初回検証はまだ完了していません");
        add("Shell.Risk", "{0:N0} 个文件存在内容差异", "Content mismatch in {0:N0} file(s)", "{0:N0} 件の内容が不一致です");
        add("Shell.Check", "正在复核", "Verification in progress", "検証中");
        add("Shell.Partial", "校验未完成", "Verification incomplete", "検証未完了");
        add("Shell.Complete", "本轮校验已完成", "Check complete", "検証が完了しました");
        add("Shell.Progress", "已核对 {0:N0} 个文件，共 {1:N0} 个", "Files verified {0:N0} of {1:N0}", "{1:N0} 件中 {0:N0} 件を検証");
        add("Shell.Verified", "已核对 {0:N0} 个文件", "Files verified {0:N0}", "{0:N0} 件を照合");
        add("Shell.NoData", "文件稳定后自动建档，首次复核将按计划进行。", "Stable files are indexed automatically. The first check follows the schedule.", "安定したファイルを登録し、予定に従って検証します。");
        add("Shell.Pending", "{0:N0} 项尚未完成", "{0:N0} unverified", "未検証 {0:N0} 件");
        add("Shell.Covered", "已核对", "Verified", "検証済み");
        add("Shell.Elapsed", "用时", "Duration", "所要時間");
        add("Shell.ShowDetails", "查看详情", "Details", "詳細を表示");
        add("Shell.Sections", "设置分类", "Settings categories", "設定項目");
        add("Shell.Storage", "数据与诊断", "Data & diagnostics", "データと診断");
        add("Shell.Appearance", "外观与语言", "Appearance & language", "外観と言語");
        add("Shell.General", "监控范围", "Monitoring scope", "監視範囲");
        add("Shell.Changes", "结果与通知", "Results & notifications", "結果と通知");
        add("Shell.Load", "读取与负载", "Reading & load", "読み取り負荷");
        add("Shell.Now", "外观和语言立即生效", "Appearance and language apply immediately", "外観と言語はすぐに反映されます");
        add("Shell.Draft", "有未应用的设置", "Unapplied settings", "未適用の設定");
        add("Shell.Filter", "搜索文件名或路径", "File name or path", "ファイル名またはパス");
        add("Shell.ResizeNav", "调整侧栏宽度", "Resize sidebar", "サイドバーの幅を変更");
        add("Shell.ResizeDetails", "调整详情区域大小", "Resize details", "詳細領域のサイズを変更");
        add("Shell.ReadProgress", "当前文件读取进度", "Current file read progress", "現在のファイルの読み取り進捗");
        add("Shell.CopyVolume", "复制卷标识", "Copy volume ID", "ボリューム ID をコピー");
        add("Shell.CopyStorage", "复制数据库存储位置", "Copy database location", "データベースの保存場所をコピー");
        add("Shell.CopyBaseline", "复制基准 SHA-256", "Copy baseline SHA-256", "基準 SHA-256 をコピー");
        add("Shell.CopyMeasured", "复制实测 SHA-256", "Copy measured SHA-256", "実測 SHA-256 をコピー");
        add("Shell.CopyPrevious", "复制上次实测值", "Copy last measured hash", "前回の実測ハッシュをコピー");
        add("Shell.Reset", "清除搜索", "Clear search", "検索をクリア");
        add("Shell.More", "更多操作", "More actions", "その他の操作");
        add("Shell.Groups", "{0:N0} 个文件，{1:N0} 组", "Files {0:N0} · Groups {1:N0}", "{0:N0} 件、{1:N0} グループ");
        add("Shell.Hide", "收起详情", "Hide details", "詳細を閉じる");
        add("Shell.Mode", "切换校验模式", "Switch review mode", "検証モードを変更");
        add("Shell.Last", "最近完成于 {0}", "Last completed {0}", "前回完了 {0}");
        add("Shell.Active", "当前监控位置", "Monitored location", "監視中の場所");
        add("Shell.ReadGap", "有 {0:N0} 个文件暂时无法读取，将自动重试。", "Cannot read {0:N0} file(s). Will retry automatically.", "{0:N0} 件を読み取れません。自動的に再試行します。");
        add("Shell.Offline", "监控位置不可用", "Location unavailable", "監視場所を利用できません");
        add("Shell.LatestRisk", "本轮有内容差异，详见复核历史", "Mismatches in the last check. See history.", "前回の検証に不一致があります。履歴をご確認ください。");
    }
}

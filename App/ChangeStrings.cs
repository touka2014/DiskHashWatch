namespace DiskHashWatch;

internal static class ChangeStrings
{
    internal static void Add(Action<string,string,string,string> add)
    {
        add("Changes.Batch", "批量审阅 {0:N0} 项…", "Review all ({0:N0})…", "{0:N0} 件をまとめて確認…");
        add("Changes.BatchHint", "仅包含当前结果中可审阅的内容不符项。", "Includes only eligible mismatches in these results.", "現在の結果から確認可能な内容不一致のみを表示します。");
        add("Changes.Review", "审阅更改…", "Review change…", "変更を確認…");
        add("Changes.Selected", "审阅所选 {0:N0} 项…", "Review selected ({0:N0})…", "選択した {0:N0} 件を確認…");
        add("Changes.Title", "审阅内容变化", "Review content changes", "内容の変更を確認");
        add("Changes.Help", "只勾选你认可的版本。确认后会逐项复读，只有 SHA-256 与本次预览一致的文件才会更新基准。",
            "Select only versions you trust. Each file will be read again. Its baseline will be updated only if its SHA-256 matches this preview.",
            "信頼できる版だけを選択してください。確認後に各ファイルを再読し、SHA-256 が今回の表示と一致した場合のみ基準を更新します。");
        add("Changes.Summary", "可在审阅时查看变化线索、比较 SHA-256 并取消勾选。", "Review evidence, compare SHA-256 values and uncheck individual files.", "変更の手掛かりと SHA-256 を確認し、個別に選択を解除できます。");
        add("Changes.Pending", "已确认，等待复读。通过后才会更新基准。", "Approved. The baseline will change only after a matching reread.", "承認済み。再読で一致した場合のみ基準を更新します。");
        add("Changes.Queued", "等待复读", "Recheck queued", "再読待ち");
        add("Changes.Wait", "文件正在等待重新检查，请在检查后审阅。", "A new check is pending. Review after it finishes.", "再検証待ちです。完了後に確認してください。");
        add("Changes.Stale", "所选记录已变化，本批未提交。请刷新后重新审阅。", "The selection changed. Nothing was queued. Refresh and review again.", "記録が変わったため、処理を開始しませんでした。更新して再度確認してください。");
        add("Changes.Apply", "确认并复读 {0:N0} 项", "Approve and recheck ({0:N0})", "{0:N0} 件を承認して再読");
        add("Changes.Files", "文件", "Files", "ファイル");
        add("Changes.Toggle", "全选或取消全选", "Select or clear all", "すべて選択または解除");
        add("Changes.Count", "已选 {0:N0} / {1:N0} 项", "{0:N0} of {1:N0} selected", "{1:N0} 件中 {0:N0} 件選択");
        add("Changes.Clues", "变化线索", "Evidence", "変更の手掛かり");
        add("Changes.Unknown", "暂无线索", "No evidence yet", "手掛かりなし");
        add("Changes.Append", "仅追加 {0:N0} 字节", "Appended {0:N0} bytes", "{0:N0} バイト追記");
        add("Changes.Prefix", "原长度范围内的 SHA-256 与基准一致。", "The original-length prefix matches the saved SHA-256.", "元の長さまでの SHA-256 が基準と一致します。");
        add("Changes.Keys", "JSON 键  +{0:N0}  −{1:N0}", "JSON keys  +{0:N0}  −{1:N0}", "JSON キー  +{0:N0}  −{1:N0}");
        add("Changes.List", "列表项  +{0:N0}  −{1:N0}", "List entries  +{0:N0}  −{1:N0}", "リスト項目  +{0:N0}  −{1:N0}");
        add("Changes.Scope", "仅比较顶层键或字符串项，不判断值与顺序。", "Only top-level keys or string entries are compared. Values and order are not checked.", "最上位のキーまたは文字列の項目のみを比較し、値や順序は判定しません。");
        add("Changes.NoProfile", "缺少可比较的清单快照。", "No comparable manifest snapshot.", "比較可能な一覧の記録がありません。");
        add("Changes.Overwrite", "USN 覆盖写入", "USN overwrite", "USN 上書き");
        add("Changes.Truncate", "USN 截断", "USN truncation", "USN 切り詰め");
        add("Changes.Both", "USN 截断及覆盖写入", "USN truncation and overwrite", "USN 切り詰めと上書き");
        add("Changes.Streak", "连续 {0} 次复核结果相同", "Same result in {0} consecutive checks", "直近 {0} 回の検証結果が一致");
        add("Changes.Delta", "大小变化 {0:+#,0;-#,0;0} 字节", "Size change {0:+#,0;-#,0;0} bytes", "サイズ変化 {0:+#,0;-#,0;0} バイト");
        add("Changes.Note", "线索无法证明修改来源或文件完好。", "Evidence cannot establish who changed a file or rule out damage.", "変更者や破損の有無は手掛かりだけでは判断できません。");
        add("Changes.OK", "知道了", "OK", "閉じる");
    }
}

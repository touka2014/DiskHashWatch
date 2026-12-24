using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using Microsoft.Win32;

namespace DiskHashWatch;

public partial class MainWindow
{
    bool bindingIssues, changePage;

    void SetChangePage(bool changes)
    {
        if (changes == changePage) return;
        changePage = changes;
        expandedPaths = null;
        IssueTitle.SetResourceReference(TextBlock.TextProperty, changes ? "Review.Activity" : "UI.Issues");
        IssueSubheading.SetResourceReference(TextBlock.TextProperty, changes ? "Review.ChangeDetails" : "UI.DifferenceDetails");
        string search = changes ? "Review.FindChanges" : "UI.FindIssues";
        IssueSearch.SetResourceReference(AutomationProperties.NameProperty, search);
        IssueSearch.SetResourceReference(ToolTipProperty, search);
        ActivityInfo.Visibility = ActivityFilter.Visibility = changes ? Visibility.Visible : Visibility.Collapsed;
        ExportIssuesAction.Visibility = IssueFilter.Visibility = changes ? Visibility.Collapsed : Visibility.Visible;
        ShowEach.IsChecked = false;
        IssueSearch.Clear();
        IssueFilter.SelectedIndex = 0;
        ActivityFilter.SelectedIndex = 0;
        ResetIssues();
    }
    HashSet<string>? expandedPaths;

    static List<Finding> VisibleIssues(Catalog catalog, string query, string filter, Settings review, HashSet<string>? expanded)
    {
        var rows = catalog.ReviewItems(query, filter, review);
        if (expanded != null) rows.RemoveAll(x => !expanded.Contains(x.Path));
        return rows;
    }

    static void ProgressText(TextBlock label, string? value)
    {
        label.Text = value ?? "";
        label.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
    }

    static int CountItems(Finding f) => f.Members?.Count ?? 1;
    static bool SameFinding(Finding left, Finding right) =>
        left with { Members = null } == right with { Members = null }
        && (left.Members == null ? right.Members == null
            : right.Members != null && left.Members.SequenceEqual(right.Members));

    void BindIssues(List<Finding> rows)
    {
        int available = rows.Count(x => x.CanApprove);
        BatchAction.Visibility = !changePage && available > 1 ? Visibility.Visible : Visibility.Collapsed;
        BatchAction.Content = L.T("Changes.Batch", available);
        ShowEach.Visibility = settings.GroupByDirectory() &&
            (ShowEach.IsChecked == true || rows.Any(x => x.Members != null)) ? Visibility.Visible : Visibility.Collapsed;
        SelectResults.Visibility = !changePage && rows.Count > 1 && rows.All(x => !x.IsPathChange)
            && (rows.All(x => x.State == "missing") || rows.All(x => x.State == "removed"))
            ? Visibility.Visible : Visibility.Collapsed;
        if (IssueTable.ItemsSource is List<Finding> prior && prior.Count == rows.Count &&
            prior.Zip(rows).All(x => SameFinding(x.First, x.Second))) return;
        var selected = IssueTable.SelectedItems.Cast<Finding>().ToLookup(x => (x.Path, x.State));
        bindingIssues = true;
        try
        {
            IssueTable.ItemsSource = rows;
            if (selected.Count == 0) IssueTable.SelectedItem = settings.Review is ReviewMode.Standard or ReviewMode.Strict ? null : rows.FirstOrDefault();
            else
                foreach (var row in rows)
                    if (selected[(row.Path, row.State)].Any(old => SameFinding(old, row)))
                        IssueTable.SelectedItems.Add(row);
        }
        finally { bindingIssues = false; }
        ShowIssueDetails();
    }

    void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        expandedPaths = null;
        ResetIssues();
    }

    void ResetIssues()
    {
        BatchAction.Visibility = Visibility.Collapsed;
        SelectResults.Visibility = Visibility.Collapsed;
        IssueTable.ItemsSource = null;
        ShowIssueDetails();
        InvalidateView();
    }

    void ChangeGrouping(object sender, RoutedEventArgs e)
    {
        expandedPaths = null;
        ResetIssues();
    }

    void SelectResultsClick(object sender, RoutedEventArgs e) => IssueTable.SelectAll();

    void IssueKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || IssueTable.SelectedItems.Count != 1
            || IssueTable.SelectedItem is not Finding { Members: not null }) return;
        e.Handled = true;
        GroupClick(sender, e);
    }

    void IssueDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject item &&
            ItemsControl.ContainerFromElement(IssueTable, item) is DataGridRow { Item: Finding { Members: not null } })
            GroupClick(sender, e);
    }

    void GroupClick(object sender, RoutedEventArgs e)
    {
        if (IssueTable.SelectedItem is not Finding { Members: not null } group) return;
        ShowEach.IsChecked = true;
        expandedPaths = group.Members.Select(x => x.Path).ToHashSet(StringComparer.Ordinal);
        ResetIssues();
    }

    void ShowIssueDetails()
    {
        if (bindingIssues) return;
        var selected = IssueTable.SelectedItems.Cast<Finding>().ToArray();
        var f = selected.Length == 1 ? selected[0] : null;
        DetailVisibility(Issues, selected.Length > 0);
        bool missing = f is { State: "missing", Expected: not null, Members: null };
        int count = selected.Sum(CountItems);
        string? state = selected.Length > 0 && selected.All(x => x.State == selected[0].State) ? selected[0].State : null;
        bool informational = changePage && state != "removed" || selected.Any(x => x.IsPathChange);
        SelectedCount.Text = count <= 1 || informational ? "" : L.T("Review.Selected", count);
        // Zero-height rows still expose the text boxes and copy buttons to keyboard navigation.
        SetDigestRow(IssueExpected, f?.Expected);
        SetDigestRow(IssueActual, f?.Actual);
        AcceptAction.Content = state switch
        {
            "changed" => count == 1 ? L.T("Changes.Review") : L.T("Changes.Selected", count),
            "missing" => L.T("Review.Confirm", count),
            "removed" => L.T("Review.Undo"),
            "excluded" => L.T("Review.Resume"),
            _ => L.T("UI.AcceptVersion")
        };
        AcceptAction.Visibility = !informational && (state is "missing" or "removed" or "changed" || f?.State == "excluded")
            ? Visibility.Visible : Visibility.Collapsed;
        AcceptAction.IsEnabled = !informational && (state == "removed" || state == "missing" &&
            selected.All(x => x.Members?.All(m => m.Expected != null) ?? x.Expected != null) ||
            state == "changed" && selected.All(x => x.CanApprove) || f?.State == "excluded");
        MoreAction.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        CandidateAction.Visibility = Visibility.Collapsed;
        AuditAction.Visibility = missing && settings.LookupAuditEvents ? Visibility.Visible : Visibility.Collapsed;
        GroupAction.Visibility = f?.Members != null ? Visibility.Visible : Visibility.Collapsed;
        string? detail = f?.DisplayDetail;
        if (state == "changed" && !AcceptAction.IsEnabled)
            detail = L.T(selected.All(x => x.ApprovalPending) ? "Changes.Pending" : "Changes.Wait");
        else if (state == "changed" && count > 1) detail = L.T("Changes.Summary");
        else if (f?.Members != null) detail = informational ? L.T("Review.GroupInfo") : detail + "  ·  " + L.T("Review.ExpandHint");
        else if (missing)
        {
            detail += "  ·  " + L.T("Review." + (f!.Evidence is "watch" or "delete" or "rename" or "recycled" ? f.Evidence : "none"));
            if (f.Observed > 0) detail += "  " + Paths.Time(f.Observed);
        }
        else if (selected.Length > 1)
            detail = informational ? L.T("Review.ActivityInfo")
                : state is "missing" or "removed" ? SelectedCount.Text : L.T(state == null ? "Review.Mixed" : "Review.Single");
        TextValue(IssuePath, state == "changed" && count > 1 ? SelectedCount.Text : f?.DisplayPath);
        TextValue(IssueDetail, detail);
        _ = UpdateLocationHints();
    }

    static void SetDigestRow(TextBox box, string? digest)
    {
        TextValue(box, digest);
        var visibility = digest == null ? Visibility.Collapsed : Visibility.Visible;
        foreach (UIElement child in ((Grid)box.Parent).Children)
            if (Grid.GetRow(child) == Grid.GetRow(box)) child.Visibility = visibility;
    }

    internal ReviewWindow ReviewDialog(string action, string body, IEnumerable<string> paths) =>
        new(this, action.TrimEnd('…'), body, paths: paths);

    bool Ask(string title, string body) => new ReviewWindow(this, title, body).ShowDialog() == true;

    void Inform(string title, string body)
    {
        if (!closing) new ReviewWindow(this, title, body, question: false).ShowDialog();
    }

    bool reviewing;

    async void BatchClick(object sender, RoutedEventArgs e)
    {
        if (engine is { } current)
            await PreviewChanges(current, IssueTable.Items.OfType<Finding>().Where(f => f.CanApprove).ToArray());
    }

    async Task PreviewChanges(MonitorEngine current, Finding[] items)
    {
        if (reviewing || saving || closing || changePage || items.Length == 0 || items.Any(x => !x.CanApprove)) return;
        reviewing = true;
        BatchAction.IsEnabled = false;
        var revision = viewRevision;
        try
        {
            var facts = await Task.Run(() => current.Data.Analyze(items));
            if (closing || saving || engine != current || revision != viewRevision || changePage) return;
            if (facts.Count != items.Length)
            {
                InvalidateView();
                Error(L.T("Changes.Stale"));
                return;
            }
            var dialog = new ReviewWindow(this, items, facts);
            if (dialog.ShowDialog() != true) return;
            var approved = dialog.Selected;
            await ApplyReview(current, () =>
            {
                if (!current.Data.ApproveBatch(approved)) throw new IOException(L.T("Changes.Stale"));
            });
        }
        catch (Exception ex) { if (!closing) Error(CatalogFault.Describe(ex)); }
        finally
        {
            BatchAction.IsEnabled = true;
            reviewing = false;
        }
    }

    async Task ApplyReview(MonitorEngine current, Action action)
    {
        if (closing || current != engine || !lifecycle.Wait(0)) return;
        try { await Task.Run(action); }
        catch (Exception ex) { if (!closing) Error(CatalogFault.Describe(ex)); }
        finally
        {
            lifecycle.Release();
            if (!closing) InvalidateView();
        }
    }

    async void AcceptClick(object sender, RoutedEventArgs e)
    {
        var current = engine;
        if (saving || closing || current == null || !AcceptAction.IsEnabled) return;
        var items = IssueTable.SelectedItems.Cast<Finding>().SelectMany(x => x.Members ?? [x]).ToArray();
        if (changePage && items.Any(x => x.State != "removed")) return;
        if (items.Length > 0 && items.All(x => x.State == "changed"))
        {
            await PreviewChanges(current, items);
            return;
        }
        if (items is [{ State: "excluded" } paused])
        {
            await SetExclusion(current, new(paused.Path, paused.State, 0, paused.Seen,
                paused.Expected, paused.Actual, paused.Detail, Generation: paused.Generation));
            return;
        }
        if (items.Length == 0 || items.Any(x => x.State != items[0].State || x.State is not ("missing" or "removed"))) return;
        bool undo = items[0].State == "removed";
        string volume = settings.Volume;
        if (ReviewDialog(undo ? L.T("Review.Undo") : L.T("Review.Confirm", items.Length),
            L.T(undo ? "Review.UndoBody" : "Review.RemovalBody", items.Length),
            items.Select(x => x.Candidate == null ? x.Path : x.Path + "  →  " + x.Candidate)).ShowDialog() != true) return;
        await ApplyReview(current, () =>
        {
            if (undo) current.Data.UndoRemovals(items);
            else current.Data.ConfirmRemovals(items, volume);
        });
    }

    async void ExcludeClick(object sender, RoutedEventArgs e)
    {
        if (!saving && !closing && engine is { } current && FileTable.SelectedItem is FileEntry file)
            await SetExclusion(current, file);
    }

    async Task SetExclusion(MonitorEngine current, FileEntry file)
    {
        bool pause = file.State == "ok";
        if (ReviewDialog(L.T(pause ? "Review.Pause" : "Review.Resume"),
            L.T(pause ? "Review.PauseBody" : "Review.ResumeBody"), [file.RelativePath]).ShowDialog() == true)
            await ApplyReview(current, () => current.Data.SetExcluded(file, pause));
    }

    async void CandidateClick(object sender, RoutedEventArgs e)
    {
        if (!saving && !closing && engine is { } current && IssueTable.SelectedItems.Count == 1 &&
            IssueTable.SelectedItem is Finding { Candidate: { } target } file)
            await RequestLink(current, file, target);
    }

    async Task RequestLink(MonitorEngine current, Finding file, string target)
    {
        string volume = settings.Volume;
        if (Ask(L.T("UI.LocateFile"), L.T("View.RelinkBody", file.Path, target)))
            await ApplyReview(current, () => current.Data.QueueRelink(file, target, volume));
    }

    async void AuditClick(object sender, RoutedEventArgs e)
    {
        if (!settings.LookupAuditEvents || IssueTable.SelectedItem is not Finding { State: "missing", Members: null } file) return;
        var current = engine;
        var full = Path.Combine(settings.Root, file.Path);
        AuditAction.IsEnabled = false;
        try
        {
            string[] results = await Task.Run(() => RemovalAudit.Read(full, file.Observed > 0 ? file.Observed : file.Seen));
            if (!closing && current == engine && Equals(IssueTable.SelectedItem, file))
                Inform(L.T("Review.LookUp"), file.Path + Environment.NewLine + (results.Length == 0 ? L.T("Review.NoAudit") :
                    L.T("Review.AuditResult") + Environment.NewLine + string.Join(Environment.NewLine, results)));
        }
        catch (Exception) { if (!closing) Error(L.T("Review.AuditDenied")); }
        finally { AuditAction.IsEnabled = true; }
    }

    void ClearRulesClick(object sender, RoutedEventArgs e) => ExclusionsBox.Clear();

    void AddRuleClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string root = RootBox.Text;
            if (!FolderAccess.IsLocalDrivePath(root) || !Directory.Exists(root))
            {
                Error(L.T("Review.RuleScope"));
                return;
            }
            bool folder = ((Button)sender).Tag as string == "folder";
            CommonItemDialog dialog = folder ? new OpenFolderDialog() : new OpenFileDialog();
            dialog.InitialDirectory = root;
            if (dialog.ShowDialog(this) != true) return;
            var full = dialog is OpenFolderDialog directory ? directory.FolderName : ((OpenFileDialog)dialog).FileName;
            var relative = Path.GetRelativePath(root, full);
            if (relative == "." || !Paths.Inside(root, full)) { Error(L.T("Review.RuleScope")); return; }
            var lines = ExclusionsBox.Text.Split('\n').Append(relative + (folder ? @"\" : ""));
            ExclusionsBox.Text = string.Join(Environment.NewLine, ExclusionRules.Validate(lines));
        }
        catch (Exception ex) { Error(CatalogFault.Describe(ex)); }
    }
}

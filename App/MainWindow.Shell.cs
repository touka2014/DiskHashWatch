using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DiskHashWatch;

public partial class MainWindow
{
    long? requestedRound;
    object?[] savedForm = [];
    readonly Dictionary<Grid, GridLength> detailSizes = new();

    void SetModeControls()
    {
        bool active = engine != null;
        SideChanges.Visibility = ActivityMenu.Visibility = active && settings.ShowFileChanges()
            ? Visibility.Visible : Visibility.Collapsed;
        SideHome.IsEnabled = SideNav0.IsEnabled = SideNav1.IsEnabled = SideNav2.IsEnabled = active;
        StandardMenu.IsChecked = settings.Review == ReviewMode.Standard;
        StrictMenu.IsChecked = settings.Review == ReviewMode.Strict;
        ModeLabel.SetResourceReference(TextBlock.TextProperty, settings.Review == ReviewMode.Standard
            ? "Shell.Standard" : "Review." + settings.Review);
        foreach (ComboBoxItem option in IssueFilter.Items)
        {
            if (option.Tag is "missing" or "moves" or "recycled" or "removed")
                option.Visibility = settings.Review is ReviewMode.Standard or ReviewMode.Strict
                    ? Visibility.Collapsed : Visibility.Visible;
        }
        FileLocation.Visibility = LocationLabel.Visibility = settings.ShowFileChanges() || settings.Review == ReviewMode.Custom
            ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateHome(MonitorEngine current, Summary data) =>
        RenderHome(data, current.Activity, current.InventoryNotice, current.Paused);

    internal void RenderHome(Summary data, Activity activity, string inventoryNotice, bool paused)
    {
        var r = data.Latest;
        bool waiting = activity.Stage == "等待恢复";
        bool gap = waiting || summaryReadError != null || inventoryNotice.Length > 0 || data.Unreadable > 0;
        bool partial = r is { Incomplete: > 0 } or { InventoryNote.Length: > 0 };
        bool running = r is { Ended: 0 };
        bool historical = r is { Risks: > 0 } && !running;
        string title = data.Faults > 0 ? L.T("Shell.Risk", data.Faults)
            : gap ? L.T("Shell.Partial")
            : running ? L.T(paused ? "View.Paused" : "Shell.Check")
            : r == null ? L.T("Shell.First")
            : partial ? L.T("Shell.Partial")
            : historical ? L.T("Shell.LatestRisk")
            : r.Done == 0 ? L.T("Shell.Nothing")
            : r.Appends > 0 || data.Appends > 0 ? L.T("Shell.Complete") : L.T("Shell.Pass");
        HomeResult.Text = title;
        bool warning = gap || partial || historical;
        bool neutral = running || r == null || r.Done == 0 || data.Appends > 0 || r.Appends > 0;
        HomeSymbol.Text = data.Faults > 0 ? "\uEA39" : warning ? "\uE7BA" : neutral ? "\uE823" : "\uE73E";
        HomeSymbol.SetResourceReference(TextBlock.ForegroundProperty, data.Faults > 0 ? "SystemFillColorCriticalBrush"
            : warning ? "SystemFillColorCautionBrush" : neutral ? "AccentTextFillColorPrimaryBrush" : "SystemFillColorSuccessBrush");
        HomeCoverage.Text = r == null ? L.T("Shell.NoData")
            : running ? L.T("Shell.Progress", r.Done, r.Total)
            : L.T("Shell.Verified", r.Done) + "   ·   " + L.T("Shell.Last", Paths.Time(r.Ended));
        var reasons = new List<string>();
        if (summaryReadError != null) reasons.Add(CoreText.Display(summaryReadError));
        if (waiting && activity.Note != summaryReadError)
            reasons.Add(activity.Note switch
            {
                "等待原监控卷重新连接" => L.T("Shell.Offline"),
                "" => CoreText.Display(activity.Stage),
                _ => CoreText.Display(activity.Note)
            });
        if (data.Unreadable > 0) reasons.Add(L.T("Shell.ReadGap", data.Unreadable));
        if (r is { Incomplete: > 0 }) reasons.Add(L.T("Shell.Pending", r.Incomplete));
        string inventory = inventoryNotice.Length > 0 ? inventoryNotice : r?.InventoryNote ?? "";
        if (inventory.Length > 0) reasons.Add(CoreText.Display(inventory));
        ProgressText(HomeWarning, string.Join("   ·   ", reasons));
        ReportLink.Visibility = data.Faults + data.Unreadable + data.Appends > 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeActivity.Visibility = settings.ShowFileChanges() && data.PathChanges > 0 ? Visibility.Visible : Visibility.Collapsed;
        ActivityCount.Text = L.T("Review.Activity") + "   ·   " + L.T("Review.Count", data.PathChanges);
    }

    void HomeNavigate(object sender, RoutedEventArgs e) => Tab(int.Parse((string)((Button)sender).Tag));
    void OpenActivity(object sender, RoutedEventArgs e) => Tab(1, true);
    void GuideClick(object sender, RoutedEventArgs e) => Inform(L.T("Shell.Guide"), L.T("Shell.GuideText"));
    void KeysClick(object sender, RoutedEventArgs e) => Inform(L.T("Shell.Keys"), L.T("Shell.KeysText"));

    async void ExitRequested(object sender, RoutedEventArgs e)
    {
        if (Application.Current is Desktop desktop && !saving && !closing && Ask(L.T("Tray.Exit"), L.T("Shell.ExitAsk")))
            await desktop.ExitApp();
    }

    void ShowBaselines(object sender, RoutedEventArgs e)
    {
        if (summary is { } data)
            Inform(L.T("Shell.Vault"), L.T("Shell.VaultInfo", data.Files, Paths.Size(data.Bytes)));
    }

    void ExportLatest(object sender, RoutedEventArgs e)
    {
        if (summary?.Latest is { } r) _ = Export(r.Id, false);
    }

    void ReviewContent(object sender, RoutedEventArgs e)
    {
        Tab(1);
        IssueSearch.Clear();
        IssueFilter.SelectedValue = "changed";
    }

    void SizeRecentColumns(object sender, SizeChangedEventArgs e)
    {
        // The surrounding ScrollViewer can retain the initial star widths on a DPI change.
        var cols = RecentRounds.Columns;
        if (cols.Count != 4 || !e.WidthChanged) return;
        double space = Math.Max(0, e.NewSize.Width - 4);
        double count = Math.Min(110, Math.Floor(space * .19));
        double duration = Math.Min(104, Math.Floor(space * .18));
        double start = Math.Floor((space - duration - count) * .46);
        cols[0].Width = start;
        cols[1].Width = space - start - count - duration;
        cols[2].Width = count;
        cols[3].Width = duration;
    }

    void RecentKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OpenRecent(sender, e);
    }

    void OpenRecent(object sender, RoutedEventArgs e)
    {
        if (RecentRounds.SelectedItem is not RoundRow r) return;
        requestedRound = r.Id;
        Tab(2);
    }

    internal bool CanVerify => !closing && !saving && summaryReadError == null
        && engine is { Paused: false } && engine.Activity.Stage != "等待恢复" &&
        summary is { Files: > 0 } && summary.Latest?.Ended != 0;
    internal async Task<bool> CanVerifyFromTrayAsync()
    {
        if (IsVisible || closing || saving || engine is not { Paused: false } current) return CanVerify;
        // A tray-only launch has no visible window timer to populate the summary.
        try
        {
            var latest = await Task.Run(current.Data.ReadSummary);
            if (closing || engine != current) return false;
            if (!IsVisible)
            {
                summaryReadError = null;
                summary = latest;
            }
            return CanVerify;
        }
        catch (Exception e)
        {
            diagnostics.Error("tray.summaryError", e);
            return false;
        }
    }

    internal void VerifyFromTray()
    {
        if (CanVerify) engine?.Verify();
        InvalidateView();
    }

    void DensityClick(object sender, RoutedEventArgs e)
    {
        foreach (var table in new[] { FileTable, IssueTable, VolumeTable, RoundTable, RoundIssueTable, RecentRounds })
            table.RowHeight = CompactMenu.IsChecked ? 32 : 42;
    }

    void MoreClick(object sender, RoutedEventArgs e)
    {
        var menu = MoreAction.ContextMenu!;
        menu.PlacementTarget = MoreAction;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void ResizeDetails(object sender, SizeChangedEventArgs e)
    {
        if (!ready || !e.WidthChanged || sender is not Grid panel) return;
        bool selected = panel == Issues ? IssueTable.SelectedItems.Count > 0 : FileTable.SelectedItem != null;
        DetailVisibility(panel, selected);
    }

    void DetailVisibility(Grid panel, bool show)
    {
        bool wide = panel != History && panel.ActualWidth >= 1120;
        var splitter = panel.Children.OfType<GridSplitter>().Single();
        var card = panel == Issues ? IssueDetails : panel == Overview ? FileDetails : RoundDetails;
        var rows = panel.RowDefinitions;
        var detail = rows[3];
        if (detail.Height.Value > 0) detailSizes[panel] = detail.Height;
        rows[2].Height = new GridLength(show && !wide ? 8 : 0);
        detail.MinHeight = show && !wide ? 120 : 0;
        detail.Height = show && !wide ? detailSizes.GetValueOrDefault(panel, new GridLength(210)) : new GridLength(0);
        if (panel != History)
        {
            var cols = panel.ColumnDefinitions;
            cols[0].MinWidth = wide ? 540 : 0;
            cols[1].Width = new GridLength(wide && show ? 8 : 0);
            cols[2].MinWidth = wide && show ? 390 : 0;
            cols[2].Width = new GridLength(wide && show ? Math.Min(570, panel.ActualWidth * .44) : 0);
            Grid.SetColumn(card, wide ? 2 : 0);
            Grid.SetRow(card, wide ? 1 : 3);
            Grid.SetColumn(splitter, wide ? 1 : 0);
            Grid.SetRow(splitter, wide ? 1 : 2);
            splitter.ResizeDirection = wide ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        }
        card.Visibility = splitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    DataGrid? ActiveTable => page switch { 0 => FileTable, 1 => IssueTable, 2 => RoundTable, _ => null };
    void CloseDetails(object sender, RoutedEventArgs e) => ActiveTable?.UnselectAll();

    void ToggleDetails(object sender, RoutedEventArgs e)
    {
        if (ActiveTable is not { Items.Count: > 0 } table) return;
        if (table.SelectedIndex < 0) table.SelectedIndex = 0;
        else table.UnselectAll();
    }

    object?[] FormSnapshot() =>
    [
        RootBox.Text, WeeklyBox.IsChecked, DayBox.SelectedIndex, HourBox.Text, QuietBox.Text,
        IdleBox.Text, BusyBox.Text, LoginBox.IsChecked, ReviewBox.SelectedValue, QuietChangesBox.IsChecked,
        GroupBoxOption.IsChecked, RecycleBox.IsChecked, MovesBox.IsChecked, AuditBox.IsChecked, ExclusionsBox.Text
    ];

    async void SelectMode(object sender, RoutedEventArgs e)
    {
        var mode = Enum.Parse<ReviewMode>((string)((MenuItem)sender).Tag);
        if (mode == settings.Review || saving || closing) return;
        if (!savedForm.SequenceEqual(FormSnapshot()) || engine == null)
        {
            SelectSection("changes");
            ReviewBox.SelectedValue = mode.ToString();
            return;
        }
        await ApplySettings(mode);
    }

    void OpenSection(object sender, RoutedEventArgs e) => SelectSection((string)((FrameworkElement)sender).Tag);
    void SelectSection(string name)
    {
        Tab(3);
        SectionBox.SelectedValue = name;
    }

    void SectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SectionBox.SelectedValue is not string name || Sections == null) return;
        foreach (FrameworkElement group in Sections.Children)
            group.Visibility = Equals(group.Tag, name) ? Visibility.Visible : Visibility.Collapsed;
        SettingsScroll.ScrollToTop();
    }

    void ClearQuery(object sender, RoutedEventArgs e)
    {
        var input = page == 0 ? FileSearch : IssueSearch;
        input.Clear();
        input.Focus();
    }
}

// Keep the native button style so an open window picks up live Fluent theme changes.
public sealed class HasCopyValue : System.Windows.Data.IValueConverter
{
    internal static bool CanCopy(string? text) => !string.IsNullOrWhiteSpace(text) && text.Trim() != "—";

    public object Convert(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
        CanCopy(value as string);

    public object ConvertBack(object value, Type type, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}

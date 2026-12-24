using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using DiskHashWatch;
using System.Windows.Automation.Peers;

internal static partial class VisualChecks
{
    static string Spoken(UIElement element) =>
        UIElementAutomationPeer.CreatePeerForElement(element)?.GetName() ?? "";

    // Probe WPF's automation peers as a client would, including templated rows and icon buttons.
    static readonly HashSet<string> accessibilityFailures = new();

    static void ExpectUi(bool ok, string name)
    {
        if (!ok && accessibilityFailures.Add(name)) Console.WriteLine("UI mismatch: " + name);
    }

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    static bool TestKey(UIElement element, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(element)!,
            Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        element.RaiseEvent(args);
        return args.Handled;
    }

    static void CheckGridNames(DataGrid table)
    {
        if (!table.IsVisible || table.Items.Count == 0) return;
        var peer = UIElementAutomationPeer.CreatePeerForElement(table)!;
        var row = peer.GetChildren()?.OfType<DataGridItemAutomationPeer>().FirstOrDefault();
        var name = row?.GetName() ?? "";
        ExpectUi(name.Length != 0 && !name.Contains(" { ") && !name.Contains("Generation ="),
            table.Name + " row has a readable summary");
        var cells = row?.GetChildren()?.OfType<DataGridCellItemAutomationPeer>().ToArray() ?? [];
        ExpectUi(cells.Length > 0 && cells.All(cell => !cell.GetName().Contains(" { ")),
            table.Name + " cells omit record dumps");
    }

    static void CheckQueuedStatus(DataGrid table, Finding queued)
    {
        var row = (DataGridRow)table.ItemContainerGenerator.ContainerFromItem(queued);
        var label = L.T("Changes.Queued");
        var badge = Descendants<TextBlock>(row).Single(t => t.Text == label);
        var peer = UIElementAutomationPeer.CreatePeerForElement(table)!;
        var entry = peer.GetChildren().OfType<DataGridItemAutomationPeer>().First(x => Equals(x.Item, queued));
        ExpectUi(entry.GetName().Contains(label) && entry.GetChildren().OfType<DataGridCellItemAutomationPeer>()
            .Any(cell => cell.GetName() == label), "queued badge and automation state agree");
        ExpectUi(Equals(badge.ToolTip, label), "queued badge and tooltip agree");
    }

    static void CheckLabels(MainWindow window)
    {
        var fields = new (string Box, string Label)[]
        {
            ("VolDisk", "UI.PhysicalDevice"), ("VolMediaDetail", "UI.MediaAndBus"),
            ("VolLabel", "UI.LabelAndFileSystem"), ("VolTracking", "UI.ChangeTracking"),
            ("VolId", "UI.VolumeId"), ("VolScope", "UI.MonitoredFolder"), ("SettingsDb", "UI.Location"),
            ("FilePath", "UI.RelativePath"), ("FileDigest", "UI.BaselineHash"), ("FileActual", "UI.LastMeasured"),
            ("FileResult", "UI.CheckResult"), ("FileLocation", "UI.LastLocation"), ("IssuePath", "UI.RelativePath"),
            ("IssueDetail", "UI.Reason"), ("IssueExpected", "UI.BaselineHash"), ("IssueActual", "UI.MeasuredHash"),
            ("LocationPaths", "UI.SameHashLocations")
        };
        foreach (var (box, label) in fields)
            ExpectUi(Spoken(Element<TextBox>(window, box)) == L.T(label), box + " label");
        foreach (var (tag, label) in fields.Where(p => p.Box is "VolId" or "FileDigest" or "FileActual" or "IssueExpected" or "IssueActual" or "SettingsDb"))
        {
            var panel = (Panel)Element<TextBox>(window, tag).Parent;
            var copy = panel.Children.OfType<Button>().Single(b => b.Tag == window.FindName(tag));
            ExpectUi(Spoken(copy).Contains(L.T(label), StringComparison.OrdinalIgnoreCase) && Spoken(copy).Contains(L.T("UI.Copy")), tag + " copy target");
        }
        ExpectUi(Spoken(window.ModeButton) == window.ModeLabel.Text, "mode button announces current mode");
        var release = MainWindow.ReleaseName;
        ExpectUi(release.StartsWith(typeof(MainWindow).Assembly.GetName().Version!.ToString(3), StringComparison.Ordinal)
            && release.Contains(" — ") && L.T("View.AboutBody", release).Contains(release),
            "localized About includes the build version and codename");
        ExpectUi(Spoken(window.OpenVolumeExplorerAction) == L.T("UI.OpenInExplorer"), "volume explorer button");
        ExpectUi(Spoken(window.MapFill) == L.T("UI.UsedSpace") && Spoken(window.FileBar).Length > 0, "progress names");
        ExpectUi(Descendants<GridSplitter>(window).All(s => Spoken(s).Length > 0), "splitters have names");
        ExpectUi(AutomationProperties.GetHelpText(window.QuietBox) == L.T("UI.SettleHelp")
            && AutomationProperties.GetHelpText(window.IdleBox) == window.IdleHint.Text
            && AutomationProperties.GetHelpText(window.BusyBox) == window.BusyHint.Text, "reading threshold units and help");
        var menu = new TrayMenuWindow(window, () => { }, () => { }, () => Task.CompletedTask);
        try
        {
            foreach (var (button, expected) in new[] { (menu.OpenButton, L.T("Tray.Open")),
                (menu.VerifyButton, L.T("UI.StartRound")), (menu.PauseButton, menu.PauseLabel.Text),
                (menu.ExitButton, L.T("Tray.Exit")) })
                ExpectUi(Spoken(button) == expected, "tray " + button.Name);
        }
        finally { menu.Close(); }
    }

    static async Task CheckOverviewNavigation(string workspace, Action<bool, string> check)
    {
        var fixture = CreateArchive(System.IO.Path.Combine(workspace, "automation"));
        var settings = fixture.Settings with { Review = ReviewMode.Standard };
        // Keep the same layout root as the desktop window. Do not create any
        // child peers directly before the UI Automation client enumerates them.
        var window = new MainWindow(settings, fixture.Home, startMonitoring: false)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Width = 1050,
            Height = 740,
            Left = -30000,
            Top = -30000,
        };
        try
        {
            window.Show();
            await Until(() => window.RecentRounds.Items.Count > 0, "initial overview");
            await CheckOverviewTree(window, check, "standard startup");
            // A reader can keep the original cell providers alive across page switches.
            var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            var readers = await Task.Run(() => GetRecentRows(handle).SelectMany(Cells).ToArray());
            foreach (string language in new[] { "zh-Hans", "en", "ja" })
            {
                L.SetLanguage(language);
                window.SideNav1.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await CheckOverviewTree(window, check, language + " report", report: true);
                if (language == "en")
                {
                    await Until(() => window.IssueTable.Items.Count == 1, "one English report entry");
                    check(window.IssueCount.Text == "Total 1" && L.T("Review.Count", 0) == "Total 0"
                        && L.T("Shell.Groups", 2, 1) == "Files 2 · Groups 1"
                        && L.T("Shell.Verified", 1) == "Files verified 1",
                        "English report and overview counts handle a single entry or group");
                }
                window.SideHome.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await CheckOverviewTree(window, check, language + " return from report");
            }
            window.SideNav1.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.StrictMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => window.NavHome.IsSelected && window.SideChanges.IsVisible
                && window.RecentRounds.Items.Count > 0, "strict overview");
            await CheckOverviewTree(window, check, "strict mode from report");
            window.SideChanges.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => window.IssueTable.Items.Count > 0, "strict file activity");
            await CheckOverviewTree(window, check, "strict activity", report: true);
            window.StandardMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => window.NavHome.IsSelected && !window.SideChanges.IsVisible
                && window.RecentRounds.Items.Count > 0, "restored standard overview");
            window.RunInfo.IsExpanded = true;
            await Until(() => window.TrackingLabel.IsVisible, "runtime tracking label");
            await CheckOverviewTree(window, check, "standard mode from strict activity");
            window.RunInfo.IsExpanded = false;
            await Until(() => !window.Stage.IsVisible, "runtime details collapsed");
            await CheckOverviewTree(window, check, "collapsed runtime details");
            GC.KeepAlive(readers);
        }
        finally
        {
            await window.StopAsync();
            window.Close();
        }
    }

    // Inspect the tree from the HWND on an MTA. A detached WPF peer can still
    // return the correct name when accessed directly from the UI thread.
    static async Task CheckOverviewTree(MainWindow window, Action<bool, string> check, string step, bool report = false)
    {
        await Idle(window);
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        var nodes = await Task.Run(() =>
        {
            var root = AutomationElement.FromHandle(handle);
            var workspace = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "WorkTabs"))
                ?? throw new InvalidOperationException("Missing workspace in UI Automation: " + step);
            var cache = new CacheRequest();
            cache.Add(AutomationElement.AutomationIdProperty);
            cache.Add(AutomationElement.NameProperty);
            using (cache.Activate())
                return workspace.FindAll(TreeScope.Descendants, Automation.ControlViewCondition)
                    .Cast<AutomationElement>().Select(e => (Id: e.Cached.AutomationId, e.Cached.Name)).ToArray();
        }).WaitAsync(TimeSpan.FromSeconds(15));
        bool Has(string id, string name) => name.Length > 0 && nodes.Count(n => n.Id == id && n.Name == name) == 1;
        if (report)
        {
            check(window.Nav1.IsSelected && Has("IssueTitle", window.IssueTitle.Text) && !nodes.Any(n => n.Id is "HomeResult" or "RunInfo"),
                step + " exposes the active list without overview controls");
            return;
        }
        check(!nodes.Any(n => n.Name.Length == 1 && char.GetUnicodeCategory(n.Name[0]) == System.Globalization.UnicodeCategory.PrivateUse),
            step + " skips decorative icon characters in the screen reader navigation order");
        check(window.NavHome.IsSelected && Has("HomeResult", window.HomeResult.Text)
            && Has("HomeCoverage", window.HomeCoverage.Text)
            && Has("ScheduleLabel", window.ScheduleLabel.Text) && Has("RecentRounds", L.T("Shell.Recent"))
            && Has("RunInfo", L.T("Shell.Runtime")) && !nodes.Any(n => n.Id == "IssueTitle")
            && (window.RunInfo.IsExpanded
                ? Has("Stage", window.Stage.Text) && Has("TrackingLabel", window.TrackingLabel.Text)
                : !nodes.Any(n => n.Id is "Stage" or "TrackingLabel")),
            step + " exposes the localized overview and visible runtime controls through UI Automation");
        await CheckRecentCells(window.RecentRounds, handle, step, check);
    }

    static IEnumerable<AutomationElement> GetRecentRows(nint handle) =>
        AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "RecentRounds"))
            .FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem))
            .Cast<AutomationElement>();

    static IEnumerable<AutomationElement> Cells(AutomationElement row) =>
        row.FindAll(TreeScope.Children, Automation.ControlViewCondition).Cast<AutomationElement>();

    static async Task CheckRecentCells(DataGrid table, nint handle, string step, Action<bool, string> check)
    {
        // WPF holds the old row weakly. Verify the replacement after collection,
        // via the control tree rather than a freshly requested GridPattern item.
        GC.Collect();
        var expected = table.Items.Cast<MainWindow.RoundRow>().Select(row => row.Value)
            .Select(r => new[] { r.When, r.Result, r.Verified, r.Duration }).ToArray();
        var actual = await Task.Run(() =>
        {
            var values = new List<(int Row, int Column, string Name)>();
            foreach (var cell in GetRecentRows(handle).SelectMany(Cells))
            {
                var item = (GridItemPattern)cell.GetCurrentPattern(GridItemPattern.Pattern);
                values.Add((item.Current.Row, item.Current.Column, cell.Current.Name));
            }
            return values;
        }).WaitAsync(TimeSpan.FromSeconds(15));
        bool matches = expected.Length > 1 && actual.Count == expected.Length * 4
            && actual.Select((cell, i) => cell == (i / 4, i % 4, expected[i / 4][i % 4])).All(ok => ok);
        check(matches, step + " recent grid exposes each value with its own row and column"
            + (matches ? "" : " " + string.Join(", ", actual)));
    }

    static async Task VerifyViewNames(MainWindow window, Action<bool, string> check)
    {
        foreach (var language in new[] { "en", "ja", "zh-Hans" })
        {
            L.SetLanguage(language);
            await Idle(window);
            CheckLabels(window);
            foreach (bool activity in new[] { true, false, true })
            {
                (activity ? window.SideChanges : window.SideNav1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Until(() => window.IssueTable.Items.Count > 0, "populated shared grid");
                await Idle(window);
                string title = L.T(activity ? "Review.Activity" : "UI.Issues");
                check(window.IssueTitle.Text == title && Spoken(window.IssueTable) == title
                    && AutomationProperties.GetName(window.Nav1) == title
                    && Spoken(window.IssueSearch) == L.T(activity ? "Review.FindChanges" : "UI.FindIssues")
                    && Spoken(activity ? window.ActivityFilter : window.IssueFilter) == L.T(activity ? "Review.FilterChanges" : "Review.Filter"),
                    language + " shared grid, tab, search and filter follow " + title);
            }
        }
    }
}

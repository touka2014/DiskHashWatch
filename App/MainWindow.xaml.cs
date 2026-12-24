using System.Globalization;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DiskHashWatch;

public partial class MainWindow : Window
{
    Settings settings;
    readonly string home;
    readonly RuntimeDiagnostics diagnostics;
    MonitorEngine? engine;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    readonly DispatcherTimer alertTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly SemaphoreSlim lifecycle = new(1, 1);
    int page,
        viewRevision,
        detailRevision;
    bool reading,
        closing,
        saving,
        ready,
        hasNext,
        switchingLanguage,
        pollingAlerts;
    string? roundError, settingsError, alertReadError, summaryReadError;
    string settingsErrorKey = "View.SaveFailed";
    long lastRead,
        lastFilesRead;
    long? lastAlertTick, deliveredRevision;
    string lastStage = "",
        fileCursor = "";
    readonly Stack<string> previousCursors = new();
    List<FileEntry> fileRows = [];
    Summary? summary;
    public event Action<string>? Alert;
    public bool EnabledMonitor => engine != null;
    internal bool IsPaused => engine?.Paused == true;
    internal string? MonitoredRoot => engine != null ? settings.Root : null;
    internal string TrayStatusText =>
        engine == null ? L.T("UI.MonitorOff")
        : engine.Paused ? L.T("View.Paused")
        : CoreText.Display(engine.Activity.Stage);
    internal bool TrayStatusHealthy =>
        engine != null && !engine.Paused && engine.Activity.Stage != "等待恢复";
    internal bool TrayStatusWarning =>
        engine != null && (engine.Paused || engine.Activity.Stage == "等待恢复");
    internal void StartPreparedMonitoring() => engine?.Start();

    internal void ListenForVolumeChanges()
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).EnsureHandle());
        source?.AddHook(VolumeMessage);
    }

    IntPtr VolumeMessage(IntPtr window, int message, IntPtr reason, IntPtr data, ref bool handled)
    {
        const int deviceChange = 0x219, powerBroadcast = 0x218;
        if ((message == deviceChange && reason.ToInt64() is 0x8000 or 0x8004) ||
            (message == powerBroadcast && reason.ToInt64() is 7 or 18))
            engine?.NotifyVolumeChange();
        return IntPtr.Zero;
    }

    public MainWindow(Settings initial, string stateHome, string? loadError = null, bool startMonitoring = true)
    {
        Theme.Initialize(stateHome);
        L.Initialize(stateHome);
        InitializeComponent();
        settings = initial;
        home = stateHome;
        diagnostics = new RuntimeDiagnostics(home);
        ConfigureLanguage();
        ThemeBox.SelectedValue = Theme.Mode;
        try
        {
            if (settings.Enabled && !string.IsNullOrEmpty(settings.Root))
            {
                var prepared = new MonitorEngine(settings, home, startImmediately: false, diagnostics: diagnostics, requireExisting: true);
                try
                {
                    if (startMonitoring) prepared.Start();
                    engine = prepared;
                }
                catch
                {
                    prepared.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    throw;
                }
            }
        }
        catch (Exception e)
        {
            diagnostics.Error("catalog.openError", e);
            loadError = CatalogFault.Describe(e);
        }
        LoadSettings();
        if (loadError != null)
            ShowSettingsError("View.StartupRecovery", loadError);
        RefreshTraceControls();
        ready = true;
        foreach (var panel in new[] { Issues, History, Overview }) DetailVisibility(panel, false);
        L.Changed += ApplyLanguage;
        Closed += (_, _) => L.Changed -= ApplyLanguage;
        Tab(loadError != null || engine == null ? 3 : 5);
        alertTimer.Tick += async (_, _) => await PollAlerts(Environment.TickCount64);
        alertTimer.Start();
        timer.Tick += async (_, _) =>
        {
            if (IsVisible)
            {
                RefreshTraceControls();
                await Refresh();
            }
        };
        Loaded += async (_, _) =>
        {
            timer.Start();
            _ = RefreshVolumes();
            await Refresh();
        };
    }

    static CultureInfo UiCulture => CultureInfo.GetCultureInfo(L.Language);

    void ConfigureLanguage()
    {
        LanguageBox.SelectedValue = L.Language;
        int day = DayBox.SelectedIndex;
        DayBox.ItemsSource = UiCulture.DateTimeFormat.DayNames;
        DayBox.SelectedIndex = day;
    }

    void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || LanguageBox.SelectedValue is not string code || code == L.Language)
            return;
        try
        {
            L.SetLanguage(code);
        }
        catch (Exception ex)
        {
            LanguageBox.SelectedValue = L.Language;
            Error(CatalogFault.Describe(ex));
        }
    }

    void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || ThemeBox.SelectedValue is not string mode || mode == Theme.Mode)
            return;
        try
        {
            Theme.SetMode(mode);
        }
        catch (Exception ex)
        {
            ThemeBox.SelectedValue = Theme.Mode;
            Error(CatalogFault.Describe(ex));
        }
    }

    void CopyHashClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: TextBox box } button)
            return;
        string value = box.Text.Trim();
        if (!HasCopyValue.CanCopy(value))
            return;
        try
        {
            Clipboard.SetText(value);
            button.Content = L.T("View.Copied");
            var reset = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
            reset.Tick += (_, _) =>
            {
                reset.Stop();
                button.SetResourceReference(ContentControl.ContentProperty, "UI.Copy");
            };
            reset.Start();
        }
        catch (Exception ex)
        {
            Error(CatalogFault.Describe(ex));
        }
    }

    void ApplyLanguage()
    {
        ConfigureLanguage();
        RefreshTraceControls();
        UpdateSettingsError();
        SaveAction.Content = settings.Enabled ? L.T("View.Apply") : L.T("UI.SaveEnable");
        switchingLanguage = true;
        try
        {
            foreach (
                var grid in new[]
                {
                    VolumeTable,
                    FileTable,
                    IssueTable,
                    RecentRounds,
                    RoundTable,
                    RoundIssueTable,
                }
            )
            {
                var selected = grid.SelectedItem;
                grid.Items.Refresh();
                if (selected != null && grid.Items.Contains(selected))
                    grid.SelectedItem = selected;
            }
        }
        finally
        {
            switchingLanguage = false;
        }
        ShowFileDetails();
        ShowIssueDetails();
        UpdateRoundLabels();
        UpdateVolume();
        UpdateVolumeMessage();
        BuildTree();
        SetContext();
        InvalidateView();
    }

    void ShowSettingsError(string key, string? error)
    {
        settingsErrorKey = key;
        settingsError = error;
        UpdateSettingsError();
    }

    void UpdateSettingsError()
    {
        SettingsNotice.Visibility = settingsError == null ? Visibility.Collapsed : Visibility.Visible;
        SettingsNoticeText.Text = settingsError == null ? "" : L.T(settingsErrorKey, CoreText.Display(settingsError));
    }

    void LoadSettings()
    {
        RootBox.Text = settings.Root;
        QuietBox.Text = settings.QuietSeconds.ToString();
        IdleBox.Text = settings.IdleSeconds.ToString();
        BusyBox.Text = settings.BusyLimit.ToString();
        DayBox.SelectedIndex = (int)settings.Weekday;
        HourBox.Text = TimeOnly
            .FromTimeSpan(TimeSpan.FromMinutes(settings.MinuteOfDay))
            .ToString("HH:mm");
        WeeklyBox.IsChecked = settings.Weekly;
        ReviewBox.SelectedValue = settings.Review.ToString();
        QuietChangesBox.IsChecked = settings.QuietPathChanges;
        GroupBoxOption.IsChecked = settings.GroupMissing;
        RecycleBox.IsChecked = settings.ReviewRecycleBin;
        MovesBox.IsChecked = settings.FindMoves;
        AuditBox.IsChecked = settings.LookupAuditEvents;
        ExclusionsBox.Text = string.Join(Environment.NewLine, settings.NewFileExclusions);
        SetModeControls();
        LoginBox.IsChecked = !settings.Enabled || Desktop.StartsAtLogin();
        SettingsDb.Text = engine?.Data.Filename ?? (settings.Enabled ? settings.Database(home) : Path.Combine(home, "collections"));
        SettingsDb.ToolTip = SettingsDb.Text;
        savedForm = FormSnapshot();
        SectionChanged(SectionBox, null!);
        SaveAction.Content = settings.Enabled ? L.T("View.Apply") : L.T("UI.SaveEnable");
    }

    void UndoSettings(object sender, RoutedEventArgs e) => LoadSettings();

    void Tab(int next, bool changes = false)
    {
        if (next == 1) SetChangePage(changes && settings.ShowFileChanges());
        WorkTabs.SelectedItem = next switch
        {
            0 => Nav0,
            1 => Nav1,
            2 => Nav2,
            3 => Nav3,
            5 => NavHome,
            _ => NavVolume,
        };
        SwitchView(next);
    }

    void TabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && e.OriginalSource == WorkTabs && WorkTabs.SelectedItem is TabItem tab)
            SwitchView(int.Parse((string)tab.Tag));
    }

    void SwitchView(int next)
    {
        bool changed = page != next;
        page = next;
        if (next != 1 && changePage) SetChangePage(false);
        SetContext();
        SelectTreePage();
        if (changed || !IsLoaded)
            InvalidateView();
    }

    void InvalidateView()
    {
        viewRevision++;
        lastRead = 0;
        lastFilesRead = 0;
        if (ready && IsLoaded)
            _ = Refresh();
    }

    void ViewClick(object sender, RoutedEventArgs e) =>
        Tab(int.Parse((string)((MenuItem)sender).Tag));

    static void TextValue(TextBox box, string? value)
    {
        box.Text = string.IsNullOrEmpty(value) ? "—" : value;
        box.ToolTip = box.Text;
    }

    void Controls(bool available)
    {
        MainAction.IsEnabled = VerifyMenu.IsEnabled =
            available && CanVerify;
        PauseAction.IsEnabled = PauseMenu.IsEnabled = available;
        ImportMenu.IsEnabled = ExportMenu.IsEnabled = available;
        LatestMenu.IsEnabled = available && summary?.Latest != null;
        ContentMenu.IsEnabled = VaultMenu.IsEnabled = available;
        StandardMenu.IsEnabled = StrictMenu.IsEnabled = available && !saving;
        ExportIssuesAction.IsEnabled = available && summary is { Faults: > 0 } or { Unreadable: > 0 } or { Appends: > 0 };
        ExportRoundAction.IsEnabled = available && RoundTable.SelectedItem != null;
        DetailsMenu.IsEnabled = available && ActiveTable is { HasItems: true };
        PrevFiles.IsEnabled = available && previousCursors.Count > 0;
        NextFiles.IsEnabled = available && hasNext;
    }

    async Task Refresh()
    {
        if (closing || saving || !ready)
            return;
        var current = engine;
        DraftNotice.Visibility = page == 3 && !savedForm.SequenceEqual(FormSnapshot()) ? Visibility.Visible : Visibility.Collapsed;
        Controls(current != null);
        if (current == null)
        {
            Footer.Text = HomeResult.Text = L.T("View.Offline");
            HomeCoverage.Text = L.T("View.WaitingSetup");
            HomeSymbol.Text = "\uE946"; ReportLink.Visibility = Visibility.Collapsed;
            QueueStatus.Visibility = RiskStatus.Visibility = Visibility.Collapsed;
            CurrentFile.Text = L.T("View.WaitingSetup");
            LoadLabel.Text = L.T("View.Load", "—");
            TrackingLabel.Visibility = Visibility.Collapsed;
            ScheduleLabel.Text = L.T("View.NoSchedule");
            FileEmpty.Text = L.T("View.FilesSetup");
            IssueCount.Text = L.T("View.IssueCount", 0);
            SideFileCount.Text = "";
            SideIssueBadge.Visibility = Visibility.Collapsed;
            CountFaults.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            StatusLamp.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextFillColorTertiaryBrush");
            HistoryScope.Text = L.T("View.NoHistory");
            PageLabel.Text = L.T("View.NoRecords");
            return;
        }
        var a = current.Activity;
        ProgressText(ReadProgress, a.Size > 0 ? L.T("Review.Progress", Paths.Size(a.Read), Paths.Size(a.Size)) : null);
        ProgressText(IdleProgress, !current.Paused && a.IdleRemaining is > 0 ? L.T("Review.Idle", a.IdleRemaining) : null);
        Badge.Text = Stage.Text = current.Paused ? L.T("View.Paused") : CoreText.Display(a.Stage);
        StatusLamp.SetResourceReference(
            System.Windows.Shapes.Shape.FillProperty,
            current.Paused || a.Stage == "等待恢复"
                ? "SystemFillColorCautionBrush"
                : "SystemFillColorSuccessBrush"
        );
        PauseActionIcon.Text = current.Paused ? "\uE768" : "\uE769";
        CurrentFile.Text =
            a.Note.Length > 0 ? CoreText.Display(a.Note)
            : a.File.Length > 0 ? a.File
            : L.T("View.Waiting");
        CurrentFile.ToolTip = CurrentFile.Text;
        FileBar.Value = a.Size > 0 ? Math.Clamp(100d * a.Read / a.Size, 0, 100) : 0;
        LoadLabel.Text = L.T("View.Load", a.Load < 0 ? "—" : $"{a.Load}%");
        string format = current.FileSystem.Length > 0 ? current.FileSystem : L.T("View.FolderMode");
        TrackingLabel.Text = L.T(current.JournalActive ? "View.JournalMode" :
            current.WatchingDirectory ? "View.NotifyMode" : "View.ScanMode", format);
        TrackingLabel.Visibility = a.Stage is "等待恢复" or "启动中" ? Visibility.Collapsed : Visibility.Visible;
        ScheduleLabel.Text = settings.Weekly
            ? L.T(
                "View.Weekly",
                UiCulture.DateTimeFormat.GetDayName(settings.Weekday),
                TimeOnly
                    .FromTimeSpan(TimeSpan.FromMinutes(settings.MinuteOfDay))
                    .ToString("HH:mm", CultureInfo.InvariantCulture)
            )
            : L.T("View.WeeklyOff");
        PauseActionLabel.Text = current.Paused ? L.T("View.Resume") : L.T("UI.Pause");
        PauseMenu.Header = current.Paused ? L.T("View.ResumeTasks") : L.T("UI.PauseBackground");
        PauseAction.ToolTip = PauseMenu.Header;
        AutomationProperties.SetName(PauseAction, PauseActionLabel.Text);
        Footer.Text =
            current.InventoryNotice.Length > 0
                ? L.T("View.InventoryError", CoreText.Display(current.InventoryNotice))
                : "SHA-256";
        Footer.ToolTip =
            current.InventoryNotice.Length > 0
                ? CoreText.Display(current.InventoryNotice)
                : current.Data.Filename;
        long now = Environment.TickCount64;
        if (page == 5 && summary != null) UpdateHome(current, summary);
        if (summaryReadError != null) Footer.Text = L.T("View.StatusError", CoreText.Display(summaryReadError));
        if (reading || (lastRead != 0 && now - lastRead < 2600))
            return;
        reading = true;
        lastRead = now;
        int tab = page,
            revision = viewRevision;
        var search = IssueSearch.Text.Trim();
        var expanded = expandedPaths;
        string scope = changePage ? ActivityFilter.SelectedValue as string ?? "activity" : IssueFilter.SelectedValue as string ?? "all";
        var review = ShowEach.IsChecked == true && settings.GroupByDirectory()
            ? settings with { Review = ReviewMode.Custom, GroupMissing = false, QuietPathChanges = settings.SeparateFileChanges(),
                ReviewRecycleBin = settings.MarkRecycled(), FindMoves = settings.IdentifyMoves() }
            : settings;
        var filter = FileSearch.Text.Trim();
        var cursor = fileCursor;
        bool readFiles =
            tab == 0
            && (
                lastFilesRead == 0
                || now - lastFilesRead > (string.IsNullOrEmpty(filter) ? 7000 : 30000)
            );
        try
        {
            var result = await Task.Run(() =>
                (
                    current.Data.ReadSummary(),
                    tab == 1 ? VisibleIssues(current.Data, search, scope, review, expanded) : null,
                    tab is 2 or 5 ? current.Data.Rounds() : null,
                    readFiles ? current.Data.ReadFiles(filter, cursor) : null
                )
            );
            if (engine != current || closing)
                return;
            summaryReadError = null;
            summary = result.Item1;
            RiskStatus.Visibility = summary.Faults > 0 && tab != 5 ? Visibility.Visible : Visibility.Collapsed;
            QueueStatus.Visibility = summary.Pending > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateHome(current, summary);
            CountFiles.Text = summary.Files.ToString("N0", UiCulture);
            CountQueue.Text = summary.Pending.ToString("N0", UiCulture);
            CountFaults.Text = summary.Faults.ToString("N0", UiCulture);
            CountFaults.SetResourceReference(
                TextBlock.ForegroundProperty,
                summary.Faults > 0 ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush"
            );
            SideFileCount.Text = summary.Files > 0 ? summary.Files.ToString("N0", UiCulture) : "";
            SideChangeCount.Text = summary.PathChanges == 0 ? "" : summary.PathChanges.ToString("N0", UiCulture);
            SideIssueCount.Text = summary.Faults.ToString("N0", UiCulture);
            SideIssueBadge.Visibility = summary.Faults > 0 ? Visibility.Visible : Visibility.Collapsed;
            ProgressText(RoundProgress, summary.Latest is { Ended: 0 } r
                ? L.T("Review.Round", Math.Max(0, r.Total - r.Done - r.Deferred), r.Total) : null);
            if (page == 4 && volumeDetailMode && VolumeTable.SelectedItem is LocalVolume selectedVol)
                UpdateVolumeMonitorCard(selectedVol, IsVolumeMonitored(selectedVol));
            if (revision != viewRevision)
                return;
            if (result.Item2 is { } findings)
            {
                BindIssues(findings);
                int count = findings.Sum(CountItems);
                IssueCount.Text = count == findings.Count ? L.T("Review.Count", count) : L.T("Shell.Groups", count, findings.Count);
                IssueEmpty.Text =
                    changePage ? L.T("Review.ActivityEmpty")
                    : expanded != null || search.Length > 0 || scope != "all" ? L.T("View.IssuesFiltered") : L.T("View.IssuesClear");
                ShowEmpty(IssueEmpty, findings.Count == 0);
                ShowEmpty(IssueTable, findings.Count > 0);
            }
            if (tab == 5 && result.Item3 is { } recent)
            {
                BindRounds(RecentRounds, recent.Take(3), selectFirst: false);
                ShowEmpty(RecentRounds, recent.Count > 0);
                ShowEmpty(RecentEmpty, recent.Count == 0);
            }
            else if (result.Item3 is { } rounds)
            {
                BindRounds(RoundTable, rounds, selectFirst: true);
                if (requestedRound is long requested)
                {
                    RoundTable.SelectedItem = RoundTable.Items.Cast<RoundRow>().FirstOrDefault(x => x.Id == requested);
                    requestedRound = null;
                }
                HistoryScope.Text = L.T("View.HistoryCount", rounds.Count);
                ShowEmpty(RoundEmpty, rounds.Count == 0);
                ShowEmpty(RoundTable, rounds.Count > 0);
            }
            if (result.Item4 is { } records)
            {
                lastFilesRead = now;
                hasNext = records.Count > Catalog.ViewPageSize;
                if (hasNext)
                    records.RemoveAt(records.Count - 1);
                fileRows = records;
                BindRows(FileTable, records, x => x.RelativePath, selectFirst: false);
                FileEmpty.Text =
                    filter.Length > 0 ? L.T("View.FilesFiltered") : L.T("View.FilesEmpty");
                ShowEmpty(FileEmpty, records.Count == 0);
                ShowEmpty(FileTable, records.Count > 0);
                PageLabel.Text = L.T("View.Page", previousCursors.Count + 1, records.Count);
            }
            Controls(true);
        }
        catch (Exception ex)
        {
            diagnostics.Error("view.refreshError", ex);
            if (current != engine || closing) return;
            summaryReadError = CatalogFault.Describe(ex);
            Footer.Text = L.T("View.StatusError", CoreText.Display(summaryReadError));
            UpdateHome(current, summary ?? new Summary(0, 0, 0, 0, null));
            Controls(true);
        }
        finally
        {
            reading = false;
            if (!closing && (viewRevision != revision || current != engine))
                _ = Dispatcher.BeginInvoke(() => _ = Refresh());
        }
    }

    internal async Task PollAlerts(long tick)
    {
        var current = engine;
        if (closing || saving || pollingAlerts || current == null || Alert == null)
            return;
        var activity = current.Activity;
        if (activity.Stage == "等待恢复" && lastStage != activity.Stage)
            Alert.Invoke(CoreText.Display(activity.Note));
        lastStage = activity.Stage;

        pollingAlerts = true;
        try
        {
            var (faults, revision) = await Task.Run(current.Data.PendingNotice);
            if (current != engine || closing || saving)
                return;
            alertReadError = null;
            if (faults == 0)
                deliveredRevision = revision;
            else if (deliveredRevision != revision && (lastAlertTick == null || tick - lastAlertTick >= 60_000))
            {
                Alert?.Invoke(L.T("View.Alert", faults));
                deliveredRevision = revision;
                lastAlertTick = tick;
                await Task.Run(() => current.Data.MarkDelivered(revision));
            }
        }
        catch (Exception e)
        {
            if (current == engine && !closing && alertReadError != e.Message)
            {
                diagnostics.Error("alerts.readError", e);
                alertReadError = e.Message;
                Alert?.Invoke(L.T("View.StatusError", CoreText.Display(CatalogFault.Describe(e))));
            }
        }
        finally
        {
            pollingAlerts = false;
        }
    }

    // WPF can reuse a cell provider for an equal record while it still points
    // weakly at the discarded instance. Give each displayed row reference identity.
    internal sealed class RoundRow(Round value)
    {
        public Round Value => value;
        public long Id => value.Id;
        public string When => value.When;
        public string Result => value.Result;
        public string Verified => value.Verified;
        public string Duration => value.Duration;
        public string Progress => value.Progress;
        public long Risks => value.Risks;
        public long Unregistered => value.Unregistered;
    }

    static void BindRounds(DataGrid grid, IEnumerable<Round> rounds, bool selectFirst)
    {
        var existing = grid.Items.Cast<RoundRow>().ToDictionary(row => row.Id);
        var rows = rounds.Select(r => existing.TryGetValue(r.Id, out var row) && row.Value == r
            ? row : new RoundRow(r)).ToList();
        BindRows(grid, rows, row => row.Id, selectFirst);
    }

    static void BindRows<T, TKey>(DataGrid grid, List<T> rows, Func<T, TKey> key, bool selectFirst = true)
        where T : class
    {
        if (grid.ItemsSource is List<T> old && old.SequenceEqual(rows))
            return;
        var prior = grid.SelectedItem as T;
        grid.ItemsSource = rows;
        grid.SelectedItem = (
            prior == null
                ? null
                : rows.FirstOrDefault(x =>
                    EqualityComparer<TKey>.Default.Equals(key(x), key(prior))
                )
        ) ?? (selectFirst ? rows.FirstOrDefault() : null);
    }

    static void ShowEmpty(UIElement element, bool empty) =>
        element.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;

    void FileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!ready)
            return;
        ShowFileDetails();
    }

    void ShowFileDetails()
    {
        var f = FileTable.SelectedItem as FileEntry;
        DetailVisibility(Overview, f != null);
        ExcludeAction.IsEnabled = f is { State: "ok" or "excluded", Expected: not null, Pending: false };
        ExcludeAction.Content = L.T(f?.State == "excluded" ? "Review.Resume" : "Review.Pause");
        TextValue(FilePath, f?.RelativePath);
        TextValue(FileDigest, f?.Expected);
        TextValue(FileActual, f?.Actual);
        TextValue(FileLocation, f?.LastPathEvent?.Description);
        TextValue(
            FileResult,
            f == null ? null : f.Kind + (f.Detail.Length > 0 ? "  ·  " + f.DisplayDetail : "")
        );
    }

    void IssueSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!ready)
            return;
        ShowIssueDetails();
    }

    int locationRevision;

    async Task UpdateLocationHints()
    {
        int revision = ++locationRevision;
        var current = engine;
        LocationHints.Visibility = Evidence.Visibility = Visibility.Collapsed;
        if (current != null && IssueTable.SelectedItems.Count == 1 && IssueTable.SelectedItem is Finding { CanApprove: true } change)
        {
            try
            {
                var facts = await Task.Run(() => current.Data.Analyze([change]));
                if (!closing && revision == locationRevision && current == engine && facts.TryGetValue(change.Path, out var info))
                    ProgressText(Evidence, ReviewWindow.Explain(change, info));
            }
            catch (Exception ex)
            {
                if (!closing && revision == locationRevision && current == engine)
                    diagnostics.Error("review.evidence", ex);
            }
            return;
        }
        if (current == null || IssueTable.SelectedItems.Count != 1 ||
            IssueTable.SelectedItem is not Finding { State: "missing", Members: null } selected)
        {
            LocationHints.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            var paths = await Task.Run(() => current.Data.SuggestLocations(selected));
            if (revision != locationRevision || engine != current || closing) return;
            CandidateAction.Visibility = selected.Candidate == null ? Visibility.Collapsed : Visibility.Visible;
            LocationPaths.Text = string.Join(Environment.NewLine, paths.Select(path =>
                path == selected.Candidate ? L.T("Review.Proof", path) : path));
            LocationHints.Visibility = paths.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception e)
        {
            if (revision != locationRevision || closing) return;
            LocationHints.Visibility = Visibility.Collapsed;
            Footer.Text = L.T("View.StatusError", CoreText.Display(CatalogFault.Describe(e)));
        }
    }

    async void RoundSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ready && !switchingLanguage)
            await ShowRoundDetails();
    }

    void UpdateRoundLabels()
    {
        var r = (RoundTable.SelectedItem as RoundRow)?.Value;
        ExportRoundAction.IsEnabled = r != null && engine != null;
        RoundHeading.ToolTip = r?.Coverage;
        DetailVisibility(History, r is { DetailCount: > 0 } || roundError != null);
        if (r == null)
        {
            RoundHeading.Text = L.T("UI.RoundIssues");
            PastEmpty.Text = L.T("UI.SelectRound");
            return;
        }
        RoundHeading.Text =
            L.T("View.RoundHeading", r.Id, r.Result, r.Risks)
            + (r.Deferred > 0 ? "  ·  " + r.DeferredSummary : "")
            + (r.DetailCount > 500 ? "  ·  " + L.T("View.First500") : "");
        PastEmpty.Text =
            roundError != null ? CoreText.Display(roundError)
            : r.DetailCount == 0 ? L.T(r.Ended == 0 ? "View.NoIssuesYet" : "View.NoRoundIssues")
            : RoundIssueTable.ItemsSource == null ? L.T("View.Loading")
            : L.T("View.NoRoundDetail");
    }

    async Task ShowRoundDetails()
    {
        var current = engine;
        int rev = ++detailRevision;
        var r = (RoundTable.SelectedItem as RoundRow)?.Value;
        roundError = null;
        RoundIssueTable.ItemsSource = null;
        ShowEmpty(PastEmpty, true);
        UpdateRoundLabels();
        if (r == null || current == null || r.DetailCount == 0)
            return;
        try
        {
            var items = await Task.Run(() => current.Data.RoundFindings(r.Id));
            if (rev != detailRevision || engine != current || closing)
                return;
            RoundIssueTable.ItemsSource = items;
            ShowEmpty(PastEmpty, items.Count == 0);
            DetailVisibility(History, items.Count > 0);
            PastEmpty.Text = L.T("View.NoRoundDetail");
        }
        catch (Exception ex)
        {
            if (rev == detailRevision)
            {
                diagnostics.Error("round.readError", ex);
                roundError = CatalogFault.Describe(ex);
                PastEmpty.Text = CoreText.Display(roundError);
                ShowEmpty(PastEmpty, true);
            }
        }
    }

    void ResetPaging()
    {
        fileCursor = "";
        previousCursors.Clear();
        hasNext = false;
        fileRows = [];
    }

    void NextPage(object sender, RoutedEventArgs e)
    {
        if (!hasNext || fileRows.Count == 0)
            return;
        previousCursors.Push(fileCursor);
        fileCursor = fileRows[^1].RelativePath;
        hasNext = false;
        InvalidateView();
    }

    void PrevPage(object sender, RoutedEventArgs e)
    {
        if (previousCursors.TryPop(out var prior))
        {
            fileCursor = prior;
            InvalidateView();
        }
    }

    void FileSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!ready)
            return;
        ResetPaging();
        DebounceSearch();
    }

    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!ready) return;
        expandedPaths = null;
        BatchAction.Visibility = SelectResults.Visibility = Visibility.Collapsed;
        IssueTable.ItemsSource = null;
        DebounceSearch();
    }

    void DebounceSearch()
    {
        viewRevision++;
        lastRead = Environment.TickCount64 - 2150;
        lastFilesRead = 0;
    }

    void MainClick(object sender, RoutedEventArgs e)
    {
        VerifyFromTray();
    }

    public void TogglePause()
    {
        if (!saving && !closing && engine is { } current)
        {
            current.Pause(!current.Paused);
            InvalidateView();
        }
    }

    void PauseClick(object sender, RoutedEventArgs e) => TogglePause();

    void CloseClick(object sender, RoutedEventArgs e) => Close();

    internal static string ReleaseName
    {
        get
        {
            var app = typeof(MainWindow).Assembly;
            var version = app.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
                ?? app.GetName().Version!.ToString(3);
            var name = app.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "ReleaseCodename")?.Value;
            return string.IsNullOrWhiteSpace(name) ? version : $"{version} — {name}";
        }
    }

    void AboutClick(object sender, RoutedEventArgs e) =>
        Inform(L.T("UI.About"), L.T("View.AboutBody", ReleaseName));

    void FindClick(object sender, RoutedEventArgs e)
    {
        if (page is not (0 or 1)) return;
        var box = page == 1 ? IssueSearch : FileSearch;
        box.Focus();
        box.SelectAll();
    }

    void RefreshClick(object sender, RoutedEventArgs e)
    {
        _ = RefreshVolumes();
        InvalidateView();
    }

    void Shortcut(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F1) { GuideClick(sender, e); e.Handled = true; }
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Tab(3);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && page == 4 && volumeDetailMode && !Commands.IsKeyboardFocusWithin)
        {
            SideAllVolumesClick(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && page is 0 or 1 or 2 && !Commands.IsKeyboardFocusWithin
            && !IssueFilter.IsDropDownOpen && !ActivityFilter.IsDropDownOpen)
        {
            CloseDetails(sender, e); e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            RefreshClick(sender, e);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            FindClick(sender, e);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
        {
            ChooseFolder(sender, e);
            e.Handled = true;
        }
    }

    void ChooseFolder(object sender, RoutedEventArgs e)
    {
        SelectSection("scope");
        Browse(sender, e);
    }

    void Browse(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = L.T("View.SelectFolder"), Multiselect = false };
        if (FolderAccess.IsLocalDrivePath(RootBox.Text) && Directory.Exists(RootBox.Text))
            d.InitialDirectory = RootBox.Text;
        if (d.ShowDialog(this) == true)
            RootBox.Text = d.FolderName;
    }

    static int Number(TextBox box, string label, int min, int max)
    {
        if (!int.TryParse(box.Text, out var v) || v < min || v > max)
            throw new ArgumentException(L.T("View.Range", label, min, max));
        return v;
    }

    async void SaveClick(object sender, RoutedEventArgs e) => await ApplySettings();

    async Task ApplySettings(ReviewMode? mode = null)
    {
        if (closing || !lifecycle.Wait(0))
            return;
        saving = true;
        Options.IsEnabled = false;
        MonitorEngine? prepared = null;
        try
        {
            Settings next;
            if (mode.HasValue) next = settings with { Review = mode.Value };
            else
            {
                if (
                    !TimeOnly.TryParseExact(
                        HourBox.Text,
                        "HH:mm",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var time
                    )
                )
                    throw new ArgumentException(L.T("View.TimeFormat"));
                var selectedRoot = RootBox.Text;
                var options = settings with
                {
                    QuietSeconds = Number(QuietBox, L.T("UI.FileSettleTime"), 1, 86400),
                    IdleSeconds = Number(IdleBox, L.T("UI.DiskIdleTime"), 1, 3600),
                    BusyLimit = Number(BusyBox, L.T("UI.ActivityLimit"), 1, 95),
                    Weekly = WeeklyBox.IsChecked == true,
                    Review = Enum.Parse<ReviewMode>((string)ReviewBox.SelectedValue),
                    QuietPathChanges = QuietChangesBox.IsChecked == true,
                    GroupMissing = GroupBoxOption.IsChecked == true,
                    ReviewRecycleBin = RecycleBox.IsChecked == true,
                    FindMoves = MovesBox.IsChecked == true,
                    LookupAuditEvents = AuditBox.IsChecked == true,
                    NewFileExclusions = ExclusionRules.Validate(ExclusionsBox.Text.Split('\n')),
                    Weekday = (DayOfWeek)DayBox.SelectedIndex,
                    MinuteOfDay = time.Hour * 60 + time.Minute,
                };
                next = await Task.Run(() => !settings.Enabled
                    ? Settings.Bind(selectedRoot, options) : options.BindPreferences(selectedRoot));
                if (closing) return;
                if (settings.Enabled && settings.Database(home) != next.Database(home) && next.NewFileExclusions.Length > 0
                    && !Ask(L.T("Review.Rules"), L.T("Review.RuleChange", next.Root)))
                    return;
                if (
                    settings.Root.Equals(next.Root, StringComparison.OrdinalIgnoreCase)
                    && settings.Volume != ""
                    && settings.Volume != next.Volume
                    && !Ask(L.T("View.ChangeVolume"), L.T("View.ChangeVolumeBody"))
                )
                    return;
                if (
                    !settings.Enabled
                    || engine?.Data.Filename != next.Database(home)
                    || settings.Weekly != next.Weekly
                    || settings.Weekday != next.Weekday
                    || settings.MinuteOfDay != next.MinuteOfDay
                )
                    next = next with { ScheduleFrom = Paths.Now };
            }
            bool login = LoginBox.IsChecked == true;
            // Open the candidate before committing user preferences. Its worker
            // stays dormant until the old worker has released its watcher and database.
            bool requireExisting = settings.Enabled && settings.Database(home) == next.Database(home);
            prepared = await Task.Run(() => new MonitorEngine(next, home, startImmediately: false,
                diagnostics: diagnostics, requireExisting: requireExisting));
            if (closing)
                return;
            if (mode.HasValue) next.Save(home);
            else Desktop.SavePreferences(next, home, login);
            var old = engine;
            bool sameCatalog = old != null && old.Data.Filename == prepared.Data.Filename;
            Exception? retiringError = null;
            try
            {
                if (old != null)
                    await old.DisposeAsync();
            }
            catch (Exception stopError)
            {
                retiringError = stopError;
            }
            engine = prepared;
            prepared = null;
            settings = next;
            if (closing)
                return;
            if (sameCatalog && engine.Paused != old!.Paused)
                engine.Pause(old.Paused);
            engine.Start();
            summary = null;
            summaryReadError = null;
            if (!sameCatalog)
            {
                deliveredRevision = null;
                lastAlertTick = null;
                lastStage = "";
                alertReadError = null;
            }
            ResetPaging();
            FileTable.ItemsSource = null;
            IssueTable.ItemsSource = null;
            ShowEach.IsChecked = false;
            expandedPaths = null;
            if (!sameCatalog || mode.HasValue || settings.Review is ReviewMode.Standard or ReviewMode.Strict)
            {
                IssueSearch.Clear();
                IssueFilter.SelectedIndex = 0;
            }
            RoundTable.ItemsSource = RecentRounds.ItemsSource = null;
            LoadSettings();
            BuildTree();
            ShowSettingsError("View.RetireError", retiringError?.Message);
            Tab(retiringError == null ? 5 : 3);
        }
        catch (Exception ex)
        {
            if (!closing)
            {
                diagnostics.Error("settings.applyError", ex);
                ShowSettingsError("View.SaveFailed", CatalogFault.Describe(ex));
                Tab(3);
            }
        }
        finally
        {
            try
            {
                if (prepared != null)
                    await prepared.DisposeAsync();
            }
            finally
            {
                saving = false;
                Options.IsEnabled = true;
                lastRead = 0;
                lifecycle.Release();
            }
            await Refresh();
        }
    }

    async void LocateClick(object sender, RoutedEventArgs e)
    {
        var current = engine;
        if (saving || closing || current == null || IssueTable.SelectedItem is not Finding { State: "missing" } f)
            return;
        string root = settings.Root;
        try
        {
            var matches = await Task.Run(() => current.Data.SuggestLocations(f));
            if (engine != current || closing || saving || IssueTable.SelectedItem is not Finding selected || selected != f)
                return;
            var dialog = new OpenFileDialog { Title = L.T("UI.LocateFile"), InitialDirectory = root };
            if (matches.Count == 1)
            {
                string candidate = Path.Combine(root, matches[0]);
                dialog.InitialDirectory = Path.GetDirectoryName(candidate)!;
                dialog.FileName = Path.GetFileName(candidate);
            }
            if (dialog.ShowDialog(this) != true) return;
            if (!Paths.Inside(root, dialog.FileName))
                throw new IOException(CoreText.Display("请选择监控目录内的普通文件"));
            string target = Path.GetRelativePath(root, dialog.FileName);
            await RequestLink(current, f, target);
        }
        catch (Exception ex) { if (!closing) Error(CatalogFault.Describe(ex)); }
        lastRead = 0;
        if (engine == current && !closing) await Refresh();
    }

    void ExportIssues(object sender, RoutedEventArgs e) => _ = Export(0, true);

    void ExportHashes(object sender, RoutedEventArgs e) => _ = Export(0, false);

    async void ImportHashes(object sender, RoutedEventArgs e)
    {
        var current = engine;
        if (current == null)
        {
            Error(L.T("View.EnableFirst"));
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = L.T("View.Import"),
            Filter = L.T("View.ImportFilter"),
        };
        if (dialog.ShowDialog(this) != true)
            return;
        if (!Ask(L.T("View.Import"), L.T("View.ImportBody")))
            return;
        try
        {
            var root = settings.Root;
            var count = await Task.Run(() => current.Data.ImportReference(dialog.FileName, root));
            Inform(L.T("View.ImportDone"), L.T("View.ImportResult", count));
            lastRead = 0;
        }
        catch (Exception ex)
        {
            Error(CatalogFault.Describe(ex));
        }
    }

    void ExportRound(object sender, RoutedEventArgs e)
    {
        if (RoundTable.SelectedItem is RoundRow r)
            _ = Export(r.Id, false);
        else
            Error(L.T("View.SelectRound"));
    }

    async Task Export(long round, bool issues)
    {
        if (engine == null)
        {
            Error(L.T("View.EnableFirst"));
            return;
        }
        var catalog = engine.Data;
        bool hashes = round == 0 && !issues;
        var dialog = new SaveFileDialog
        {
            Title = hashes ? L.T("View.ExportManifest") : L.T("View.ExportReport"),
            FileName =
                hashes ? "DiskHashWatch.sha256"
                : round == 0 ? L.T("View.IssuesFilename")
                : L.T("View.RoundFilename", round),
            Filter = hashes ? L.T("View.HashFilter") : L.T("View.ReportFilter"),
        };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            if (Paths.Inside(settings.Root, dialog.FileName) || Paths.Inside(home, dialog.FileName))
                throw new IOException(L.T("View.ExportLocation"));
            await Task.Run(() => catalog.Export(dialog.FileName, round, issues));
            Inform(L.T("View.ExportDone"), L.T("View.ExportResult", dialog.FileName));
        }
        catch (Exception e)
        {
            Error(CatalogFault.Describe(e));
        }
    }

    void Error(string text) => Inform("DiskHashWatch", CoreText.Display(text));

    public async Task StopAsync()
    {
        closing = true;
        L.Changed -= ApplyLanguage;
        timer.Stop();
        alertTimer.Stop();
        await lifecycle.WaitAsync();
        try
        {
            var current = engine;
            engine = null;
            if (current != null)
                await current.DisposeAsync();
        }
        finally
        {
            lifecycle.Release();
            await diagnostics.DisposeAsync();
        }
    }
}

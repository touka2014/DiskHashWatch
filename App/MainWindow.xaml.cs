using System.Globalization;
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
    string? roundError, settingsError, alertReadError;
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
                var prepared = new MonitorEngine(settings, home, startImmediately: false, diagnostics: diagnostics);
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
            loadError = e.Message;
        }
        LoadSettings();
        if (loadError != null)
            ShowSettingsError("View.StartupRecovery", loadError);
        RefreshTraceControls();
        ready = true;
        L.Changed += ApplyLanguage;
        Closed += (_, _) => L.Changed -= ApplyLanguage;
        Tab(loadError != null || engine == null ? 3 : 0);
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
            Error(ex.Message);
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
            Error(ex.Message);
        }
    }

    void CopyHashClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string target } button || FindName(target) is not TextBox box)
            return;
        string value = box.Text.Trim();
        if (string.IsNullOrEmpty(value) || value == "—")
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
            Error(ex.Message);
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
        LoginBox.IsChecked = !settings.Enabled || Desktop.StartsAtLogin();
        SettingsDb.Text = engine?.Data.Filename ?? Path.Combine(home, "collections");
        SettingsDb.ToolTip = SettingsDb.Text;
        SaveAction.Content = settings.Enabled ? L.T("View.Apply") : L.T("UI.SaveEnable");
    }

    void UndoSettings(object sender, RoutedEventArgs e) => LoadSettings();

    void Tab(int next)
    {
        WorkTabs.SelectedItem = next switch
        {
            0 => Nav0,
            1 => Nav1,
            2 => Nav2,
            3 => Nav3,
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
            available && engine?.Paused != true && summary?.Files > 0 && summary.Latest?.Ended != 0;
        PauseAction.IsEnabled = PauseMenu.IsEnabled = available;
        ImportMenu.IsEnabled = ExportMenu.IsEnabled = available;
        ExportIssuesAction.IsEnabled = available && summary?.Faults > 0;
        ExportRoundAction.IsEnabled = available && RoundTable.SelectedItem != null;
        PrevFiles.IsEnabled = available && previousCursors.Count > 0;
        NextFiles.IsEnabled = available && hasNext;
    }

    async Task Refresh()
    {
        if (closing || saving || !ready)
            return;
        var current = engine;
        Controls(current != null);
        if (current == null)
        {
            Footer.Text = L.T("View.Offline");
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
                : L.T("View.TotalBytes", summary == null ? "—" : Paths.Size(summary.Bytes));
        Footer.ToolTip =
            current.InventoryNotice.Length > 0
                ? CoreText.Display(current.InventoryNotice)
                : current.Data.Filename;
        long now = Environment.TickCount64;
        if (reading || (lastRead != 0 && now - lastRead < 2600))
            return;
        reading = true;
        lastRead = now;
        int tab = page,
            revision = viewRevision;
        var search = IssueSearch.Text.Trim();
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
                    tab == 1 ? current.Data.Findings(search) : null,
                    tab == 2 ? current.Data.Rounds() : null,
                    readFiles ? current.Data.ReadFiles(filter, cursor) : null
                )
            );
            if (engine != current || closing)
                return;
            summary = result.Item1;
            CountFiles.Text = summary.Files.ToString("N0", UiCulture);
            CountQueue.Text = summary.Pending.ToString("N0", UiCulture);
            CountFaults.Text = summary.Faults.ToString("N0", UiCulture);
            CountFaults.SetResourceReference(
                TextBlock.ForegroundProperty,
                summary.Faults > 0 ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush"
            );
            SideFileCount.Text = summary.Files > 0 ? summary.Files.ToString("N0", UiCulture) : "";
            SideIssueCount.Text = summary.Faults.ToString("N0", UiCulture);
            SideIssueBadge.Visibility = summary.Faults > 0 ? Visibility.Visible : Visibility.Collapsed;
            IssueCount.Text = L.T("View.IssueCount", summary.Faults);
            if (page == 4 && volumeDetailMode && VolumeTable.SelectedItem is LocalVolume selectedVol)
                UpdateVolumeMonitorCard(selectedVol, IsVolumeMonitored(selectedVol));
            if (revision != viewRevision)
                return;
            if (result.Item2 is { } findings)
            {
                BindRows(IssueTable, findings, x => x.Path);
                _ = UpdateLocationHints();
                IssueEmpty.Text =
                    search.Length > 0 ? L.T("View.IssuesFiltered") : L.T("View.IssuesClear");
                ShowEmpty(IssueEmpty, findings.Count == 0);
                if (findings.Count == 500)
                    IssueCount.Text += "  ·  " + L.T("View.First500");
            }
            if (result.Item3 is { } rounds)
            {
                BindRows(RoundTable, rounds, x => x.Id);
                HistoryScope.Text = L.T("View.HistoryCount", rounds.Count);
                ShowEmpty(RoundEmpty, rounds.Count == 0);
            }
            if (result.Item4 is { } records)
            {
                lastFilesRead = now;
                hasNext = records.Count > Catalog.ViewPageSize;
                if (hasNext)
                    records.RemoveAt(records.Count - 1);
                fileRows = records;
                BindRows(FileTable, records, x => x.RelativePath);
                FileEmpty.Text =
                    filter.Length > 0 ? L.T("View.FilesFiltered") : L.T("View.FilesEmpty");
                ShowEmpty(FileEmpty, records.Count == 0);
                PageLabel.Text = L.T("View.Page", previousCursors.Count + 1, records.Count);
            }
            Controls(true);
        }
        catch (Exception ex)
        {
            diagnostics.Error("view.refreshError", ex);
            Footer.Text = L.T("View.StatusError", CoreText.Display(ex.Message));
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
            var (faults, revision) = await Task.Run(current.Data.ReadAlerts);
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
            }
        }
        catch (Exception e)
        {
            if (current == engine && !closing && alertReadError != e.Message)
            {
                diagnostics.Error("alerts.readError", e);
                alertReadError = e.Message;
                Alert?.Invoke(L.T("View.StatusError", CoreText.Display(e.Message)));
            }
        }
        finally
        {
            pollingAlerts = false;
        }
    }

    static void BindRows<T, TKey>(DataGrid grid, List<T> rows, Func<T, TKey> key)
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
        ) ?? rows.FirstOrDefault();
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

    void ShowIssueDetails()
    {
        var f = IssueTable.SelectedItem as Finding;
        bool missing = f is { State: "missing", Expected: not null };
        AcceptAction.SetResourceReference(ContentControl.ContentProperty, missing ? "UI.ConfirmRemoval" : "UI.AcceptVersion");
        AcceptAction.IsEnabled = missing || f?.State == "changed";
        RelinkAction.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        TextValue(IssuePath, f?.Path);
        TextValue(IssueDetail, f?.DisplayDetail);
        TextValue(IssueExpected, f?.Expected);
        TextValue(IssueActual, f?.Actual);
        _ = UpdateLocationHints();
    }

    int locationRevision;

    async Task UpdateLocationHints()
    {
        int revision = ++locationRevision;
        var current = engine;
        if (current == null || IssueTable.SelectedItem is not Finding { State: "missing" } selected)
        {
            LocationHints.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            var paths = await Task.Run(() => current.Data.SuggestLocations(selected));
            if (revision != locationRevision || engine != current || closing) return;
            LocationPaths.Text = string.Join(Environment.NewLine, paths);
            LocationHints.Visibility = paths.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception e)
        {
            if (revision != locationRevision || closing) return;
            LocationHints.Visibility = Visibility.Collapsed;
            Footer.Text = L.T("View.StatusError", CoreText.Display(e.Message));
        }
    }

    async void RoundSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ready && !switchingLanguage)
            await ShowRoundDetails();
    }

    void UpdateRoundLabels()
    {
        var r = RoundTable.SelectedItem as Round;
        ExportRoundAction.IsEnabled = r != null && engine != null;
        RoundHeading.ToolTip = r?.Coverage;
        if (r == null)
        {
            RoundHeading.Text = L.T("UI.RoundIssues");
            PastEmpty.Text = L.T("UI.SelectRound");
            return;
        }
        RoundHeading.Text =
            L.T("View.RoundHeading", r.Id, r.Result, r.Faults)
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
        var r = RoundTable.SelectedItem as Round;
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
            PastEmpty.Text = L.T("View.NoRoundDetail");
        }
        catch (Exception ex)
        {
            if (rev == detailRevision)
            {
                diagnostics.Error("round.readError", ex);
                roundError = ex.Message;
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
        if (ready)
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
        if (!saving && !closing && MainAction.IsEnabled)
            engine?.Verify();
        InvalidateView();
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

    void AboutClick(object sender, RoutedEventArgs e) =>
        MessageBox.Show(
            this,
            L.T("View.AboutBody", typeof(MainWindow).Assembly.GetName().Version!.ToString(3)),
            L.T("UI.About"),
            MessageBoxButton.OK,
            MessageBoxImage.Information
        );

    void FindClick(object sender, RoutedEventArgs e)
    {
        if (page != 1)
            Tab(0);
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
        if (e.Key == Key.F5)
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
        Tab(3);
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

    async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (closing || !lifecycle.Wait(0))
            return;
        saving = true;
        Options.IsEnabled = false;
        MonitorEngine? prepared = null;
        try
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
                Weekday = (DayOfWeek)DayBox.SelectedIndex,
                MinuteOfDay = time.Hour * 60 + time.Minute,
            };
            var next = await Task.Run(() => engine == null
                ? Settings.Bind(selectedRoot, options) : options.BindPreferences(selectedRoot));
            if (closing) return;
            if (
                settings.Root.Equals(next.Root, StringComparison.OrdinalIgnoreCase)
                && settings.Volume != ""
                && settings.Volume != next.Volume
                && MessageBox.Show(
                    this,
                    L.T("View.ChangeVolumeBody"),
                    L.T("View.ChangeVolume"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question
                ) != MessageBoxResult.Yes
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
            bool login = LoginBox.IsChecked == true;
            // Open the candidate before committing user preferences. Its worker
            // stays dormant until the old worker has released its watcher and database.
            prepared = await Task.Run(() => new MonitorEngine(next, home, startImmediately: false, diagnostics: diagnostics));
            if (closing)
                return;
            Desktop.SavePreferences(next, home, login);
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
            RoundTable.ItemsSource = null;
            LoadSettings();
            BuildTree();
            ShowSettingsError("View.RetireError", retiringError?.Message);
            Tab(retiringError == null ? 0 : 3);
        }
        catch (Exception ex)
        {
            if (!closing)
            {
                diagnostics.Error("settings.applyError", ex);
                ShowSettingsError("View.SaveFailed", ex.Message);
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

    async void AcceptClick(object sender, RoutedEventArgs e)
    {
        var current = engine;
        if (saving || closing || current == null || IssueTable.SelectedItem is not Finding f)
            return;
        bool missing = f.State == "missing";
        if (!missing && f.State != "changed") return;
        if (MessageBox.Show(this, L.T(missing ? "View.ConfirmRemovalBody" : "View.AcceptBody", f.Path),
            L.T(missing ? "UI.ConfirmRemoval" : "View.Accept"), MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!missing) { current.Accept(f); return; }
        string volume = settings.Volume;
        try { await Task.Run(() => current.Data.ConfirmRemoval(f, volume)); }
        catch (Exception ex) { if (!closing) Error(ex.Message); }
        lastRead = 0;
        if (engine == current && !closing) await Refresh();
    }

    async void LocateClick(object sender, RoutedEventArgs e)
    {
        var current = engine;
        if (saving || closing || current == null || IssueTable.SelectedItem is not Finding { State: "missing" } f)
            return;
        string root = settings.Root, volume = settings.Volume;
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
            if (MessageBox.Show(this, L.T("View.RelinkBody", f.Path, target), L.T("UI.LocateFile"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            await Task.Run(() => current.Data.QueueRelink(f, target, volume));
        }
        catch (Exception ex) { if (!closing) Error(ex.Message); }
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
        if (
            MessageBox.Show(
                this,
                L.T("View.ImportBody"),
                L.T("View.Import"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No
            ) != MessageBoxResult.Yes
        )
            return;
        try
        {
            var root = settings.Root;
            var count = await Task.Run(() => current.Data.ImportReference(dialog.FileName, root));
            MessageBox.Show(this, L.T("View.ImportResult", count), L.T("View.ImportDone"));
            lastRead = 0;
        }
        catch (Exception ex)
        {
            Error(ex.Message);
        }
    }

    void ExportRound(object sender, RoutedEventArgs e)
    {
        if (RoundTable.SelectedItem is Round r)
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
            MessageBox.Show(
                this,
                L.T("View.ExportResult", dialog.FileName),
                L.T("View.ExportDone")
            );
        }
        catch (Exception e)
        {
            Error(e.Message);
        }
    }

    void Error(string text) =>
        MessageBox.Show(
            this,
            CoreText.Display(text),
            "DiskHashWatch",
            MessageBoxButton.OK,
            MessageBoxImage.Information
        );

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

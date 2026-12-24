using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DiskHashWatch;

internal static partial class VisualChecks
{
    static readonly (string Nav, string Name, string Suffix)[] Pages =
    [
        ("Nav0", "Overview", ""),
        ("Nav1", "Issues", "-issues"),
        ("Nav2", "History", "-history"),
        ("NavVolume", "VolumeView", "-volumes"),
        ("Nav3", "Options", "-settings"),
    ];

    // All files, the catalog, and the running monitor use the isolated test workspace.
    // These are real hashes of small synthetic fixtures, not records read from user volumes.
    static (Settings Settings, string Home, int Files) CreateArchive(string workspace)
    {
        string root = Directory.CreateDirectory(Path.Combine(workspace, "归档资料")).FullName;
        string home = Directory.CreateDirectory(Path.Combine(workspace, "visual-state")).FullName;
        var settings = Settings.Bind(root, new Settings { ScheduleFrom = Paths.Now, Review = ReviewMode.Custom, QuietPathChanges = true });
        string[] files =
        [
            @"档案\采购清单.csv",
            @"Archive\inspection-report.pdf",
            @"照片\2025\山脊日出.jpg",
            @"照片\2025\星空全景.tif",
            @"照片\2026\旅行照片索引.csv",
            @"Video\street-timelapse.mp4",
            @"视频\导出预设.json",
            @"资料库\目录索引.sqlite",
            @"资料库\归档说明.txt",
            @"资料库\历史记录.zip",
            @"设计\封面草稿.psd",
            @"设计\色彩配置.icc",
            @"Archive-old\draft01.txt",
            @"Archive-old\draft02.txt",
            @"Video\travel.mp4",
        ];
        var random = new Random(392);
        for (int i = 0; i < files.Length; i++)
        {
            string path = Path.Combine(root, files[i]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            byte[] contents = new byte[(i + 1) * 65536];
            random.NextBytes(contents);
            File.WriteAllBytes(path, contents);
        }
        using var catalog = new Catalog(settings.Database(home), separateChanges: true);
        catalog.Discover(files, 0);
        InspectQueue(catalog, root);
        catalog.StartRound();
        InspectQueue(catalog, root);
        using (var stream = File.OpenWrite(Path.Combine(root, files[1])))
            stream.Write("changed"u8);
        File.Delete(Path.Combine(root, files[5]));
        File.Delete(Path.Combine(root, files[^1]));
        foreach (var old in files.Where(x => x.StartsWith("Archive-old", StringComparison.Ordinal)))
        {
            File.Delete(Path.Combine(root, old));
            catalog.ObserveRemoval(old, "watch", Paths.Now);
            catalog.Touch(old, 0, true);
        }
        InspectQueue(catalog, root);
        catalog.StartRound();
        InspectQueue(catalog, root);
        return (settings, home, files.Length);
    }

    static void InspectQueue(Catalog catalog, string root)
    {
        while (catalog.Next(true) is { } file)
        {
            string path = Path.Combine(root, file.Path);
            if (!File.Exists(path))
            {
                catalog.Record(file, "missing", "原路径已不存在，可能已移动或删除", null, 0);
                continue;
            }
            using var data = File.OpenRead(path);
            var digest = Convert.ToHexStringLower(SHA256.HashData(data));
            bool changed = file.Hash != null && file.Hash != digest;
            catalog.Record(
                file,
                changed ? "changed" : "ok",
                changed ? "实测 SHA-256 与已保存的校验值不同" : "",
                digest,
                data.Length
            );
        }
    }

    public static Task RunAsync(string workspace, string overviewPath, Action<bool, string> check)
    {
        overviewPath = Path.GetFullPath(overviewPath);
        Directory.CreateDirectory(Path.GetDirectoryName(overviewPath)!);
        var fixture = CreateArchive(workspace);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Exception? failure = null;
            MainWindow? window = null;
            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Startup += async (_, _) =>
                {
                    try
                    {
                        accessibilityFailures.Clear();
                        await CheckOverviewNavigation(workspace, check);
                        await AppRegression.RunAsync(workspace, check);
                        await CheckHealthyShell(workspace, overviewPath, check);
                        await CheckStandardShell(fixture.Settings, fixture.Home, overviewPath, check);
                        window = PreviewWindow(fixture.Settings, fixture.Home);
                        window.Show();
                        await Capture(
                            window,
                            fixture.Settings.Root,
                            fixture.Files,
                            overviewPath,
                            check
                        );
                        await window.StopAsync();
                        window.Close();
                        window = null;
                        await CheckBatchWindow(workspace, overviewPath, check);
                        L.Initialize(Path.Combine(fixture.Home, "fresh-profile"));
                        check(L.Language == "zh-Hans", "a fresh profile defaults to Simplified Chinese");
                        window = PreviewWindow(new Settings(), fixture.Home);
                        window.Show();
                        var client = await SizeClient(window, 1150, 790);
                        if (Element<FrameworkElement>(window, "VolumeView").IsVisible)
                            await Until(
                                () => Element<DataGrid>(window, "VolumeTable").Items.Count > 0,
                                "the default volume list"
                            );
                        string firstRun = Path.Combine(
                            Path.GetDirectoryName(overviewPath)!,
                            Path.GetFileNameWithoutExtension(overviewPath) + "-setup.png"
                        );
                        SaveImage(client, firstRun);
                        ExpectUi(window.Commands.Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>())
                            .Where(m => m.Tag is "0" or "1" or "2" or "5").All(m => !m.IsEnabled),
                            "first run view menu matches disabled navigation");
                        check(accessibilityFailures.Count == 0, "desktop automation and consistency: " + string.Join(", ", accessibilityFailures));
                        check(
                            !window.EnabledMonitor && Element<TabItem>(window, "Nav3").IsSelected
                                && Element<TextBox>(window, "RootBox").IsVisible,
                            "first launch shows setup with monitoring inactive"
                        );
                        check(Element<TextBox>(window, "RootBox").Text.Length == 0,
                            "a new profile waits for an explicit choice of monitoring folder");
                        await Navigate(window, 4);
                        var language = Element<ComboBox>(window, "LanguageBox");
                        check(L.Language == "ja" && Equals(language.SelectedValue, "ja"),
                            "saved language loads again with monitoring disabled");
                        language.SelectedValue = "en";
                        check(L.Language == "en" && !window.EnabledMonitor,
                            "language can change before enabling monitoring");
                        Element<TextBox>(window, "RootBox").Text = fixture.Settings.Root;
                        check(Element<TextBox>(window, "IdleBox").IsEnabled && Element<TextBox>(window, "BusyBox").IsEnabled
                            && Element<TextBlock>(window, "IdleHint").Text == L.T("UI.IdleHelp")
                            && Element<TextBlock>(window, "BusyHint").Text == L.T("UI.ActivityHelp"),
                            "a local Windows volume exposes both physical disk read conditions");
                    }
                    catch (Exception e)
                    {
                        failure = e;
                    }
                    finally
                    {
                        try
                        {
                            if (window != null)
                                await window.StopAsync();
                        }
                        catch (Exception e)
                        {
                            failure ??= e;
                        }
                        try
                        {
                            window?.Close();
                            window = null;
                        }
                        catch (Exception e)
                        {
                            failure ??= e;
                        }
                        app.Shutdown();
                    }
                };
                app.Run();
            }
            catch (Exception e)
            {
                failure ??= e;
                // A failure in WPF's own deferred rendering pipeline can leave Run before
                // our async startup handler unwinds. Release the database on this STA.
                SynchronizationContext.SetSynchronizationContext(null);
                try
                {
                    window?.StopAsync().GetAwaiter().GetResult();
                    window?.Close();
                }
                catch (Exception cleanupError)
                {
                    Console.Error.WriteLine("UI cleanup: " + cleanupError.Message);
                }
            }
            if (failure == null)
                finished.SetResult();
            else
                finished.SetException(failure);
        })
        {
            IsBackground = true,
            Name = "DiskHashWatch visual checks",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return finished.Task;
    }

    static async Task CheckHealthyShell(string workspace, string png, Action<bool, string> check)
    {
        var home = Path.Combine(workspace, "healthy");
        var root = Directory.CreateDirectory(Path.Combine(workspace, "归档盘")).FullName;
        var profile = Settings.Bind(root, new Settings { ScheduleFrom = Paths.Now });
        using var archive = new Catalog(profile.Database(home), review: ReviewMode.Standard);
        var files = Enumerable.Range(1, 12).Select(i => $"record-{i}.txt").ToArray();
        foreach (var name in files) File.WriteAllText(Path.Combine(root, name), name);
        archive.Discover(files, 0);
        InspectQueue(archive, root);
        archive.StartRound();
        InspectQueue(archive, root);
        var window = PreviewWindow(profile, home);
        try
        {
            var popup = new TrayMenuWindow(window, () => { }, () => { }, () => Task.CompletedTask);
            try
            {
                await Until(() => popup.FindName("VerifyButton") is Button { IsEnabled: true }, "tray verification before first Show");
                check(!window.IsLoaded, "an idle catalog can be verified from the tray before the window opens");
            }
            finally { popup.Close(); }
            window.Show();
            var client = await SizeClient(window, 1030, 670);
            await Until(() => Element<TextBlock>(window, "HomeResult").Text == L.T("Shell.Pass"), "healthy overview");
            check(Element<TextBlock>(window, "HomeCoverage").Text.Contains("12") &&
                !Element<FrameworkElement>(window, "SideIssueBadge").IsVisible, "clean dashboard shows actual count without badge");
            foreach (var tone in new[] { "light", "dark" })
            {
                Theme.SetMode(tone);
                await Idle(window);
                SaveImage(client, Path.ChangeExtension(png, null) + "-clean-" + tone + ".png");
            }
            var good = archive.ReadSummary();
            var waiting = new DiskHashWatch.Activity("等待恢复", Note: CatalogFault.Full);
            foreach (string code in new[] { "en", "ja", "zh-Hans" })
            {
                L.SetLanguage(code);
                await Idle(window);
                window.RenderHome(good, waiting, "", false);
                check(window.HomeResult.Text == L.T("Shell.Partial")
                    && window.HomeWarning.Text == CoreText.Display(CatalogFault.Full),
                    code + " storage failures do not masquerade as an offline monitored drive");
                window.RenderHome(good with { Faults = 1 }, waiting, "", false);
                check(window.HomeResult.Text == L.T("Shell.Risk", 1)
                    && window.HomeWarning.Text.Contains(CoreText.Display(CatalogFault.Full)),
                    code + " existing risks stay visible during catalog recovery");
                window.RenderHome(good, waiting with { Note = "等待原监控卷重新连接" }, "", false);
                check(window.HomeWarning.Text.Contains(L.T("Shell.Offline")), code + " offline warning identifies the monitored location");
                window.RenderHome(good with { Unreadable = 2 }, new DiskHashWatch.Activity("监听中"), "", false);
                check(window.HomeResult.Text == L.T("Shell.Partial")
                    && window.HomeWarning.Text.Contains(L.T("Shell.ReadGap", 2)), code + " unread files retain separate coverage guidance");
            }
            window.RenderHome(good, waiting, "", false);
            window.UpdateLayout();
            SaveImage(client, Path.ChangeExtension(png, null) + "-storage-recovery.png");
        }
        finally { await window.StopAsync(); window.Close(); }
    }

    static async Task CheckStandardShell(Settings settings, string home, string png, Action<bool, string> check)
    {
        var window = PreviewWindow(settings with { Review = ReviewMode.Standard }, home, start: false);
        try
        {
            window.Show();
            var client = await SizeClient(window, 1000, 710);
            check(window.FindName("NavHome") is TabItem { IsSelected: true }
                && !Element<Button>(window, "SideChanges").IsVisible, "standard startup opens overview without path navigation");
            check(window.FindName("Commands") is Menu { Items.Count: 6 }
                && window.FindName("ActivityMenu") is MenuItem { Visibility: Visibility.Collapsed },
                "six command groups and no standard path menu");
            await Until(() => Element<DataGrid>(window, "RecentRounds").Items.Count == 2, "overview summaries");
            CheckGridNames(window.RecentRounds);
            check(Element<TextBlock>(window, "SideIssueCount").Text == "1", "only one content risk enters the overview");
            var latest = ((MainWindow.RoundRow)Element<DataGrid>(window, "RecentRounds").Items[0]).Value;
            check(latest.Verified == "11" && latest.Risks == 1,
                "legacy missing entries cannot inflate verified totals or content risk in overview");
            foreach (var code in new[] { "zh-Hans", "en", "ja" })
            foreach (var tone in new[] { "light", "dark", "system" })
            {
                L.SetLanguage(code);
                Theme.SetMode(tone);
                await SizeClient(window, 900, 640);
                var recent = Element<DataGrid>(window, "RecentRounds");
                check(recent.Columns.Sum(c => c.ActualWidth) <= recent.ActualWidth + 1, code + " " + tone + " duration fits " + recent.Columns.Sum(c => c.ActualWidth) + "/" + recent.ActualWidth);
                check(Element<TextBlock>(window, "HomeResult").Text.Length > 0 &&
                    !Element<Button>(window, "SideChanges").IsVisible,
                    code + " " + tone + " overview stays localized and quiet");
                SaveImage(client, Path.ChangeExtension(png, null) + "-home-" + code + "-" + tone + ".png");
            }
            L.SetLanguage("zh-Hans");
            Theme.SetMode("system");
            await Navigate(window, 1);
            var grid = Element<DataGrid>(window, "IssueTable");
            await Until(() => grid.Items.Count == 1, "content-only report");
            check(!Element<FrameworkElement>(window, "IssueDetails").IsVisible, "report starts with details closed");
            ExpectUi(window.DetailsMenu.IsEnabled, "populated grid offers details");
            grid.SelectedIndex = 0;
            await Idle(window);
            check(Element<FrameworkElement>(window, "IssueDetails").IsVisible, "selection reveals detail");
            await SizeClient(window, 1560, 810);
            check(Grid.GetColumn(Element<FrameworkElement>(window, "IssueDetails")) == 2,
                "wide windows open details beside the list");
            check(Element<TextBox>(window, "IssueExpected").LineCount > 1 &&
                Element<TextBox>(window, "IssueExpected").Text.Length == 64, "narrow detail column wraps the complete digest");
            SaveImage(client, Path.ChangeExtension(png, null) + "-wide.png");
            var copyDigest = ((Panel)window.IssueExpected.Parent).Children.OfType<Button>().Single(b => b.Tag == window.IssueExpected);
            ExpectUi(copyDigest.IsEnabled && copyDigest.Template == window.ExportIssuesAction.Template,
                "digest copy button follows Fluent theme");
            await SizeClient(window, 900, 640);
            check(Grid.GetColumn(Element<FrameworkElement>(window, "IssueDetails")) == 0,
                "compact windows move details below the list");
            Element<TextBox>(window, "IssueSearch").Text = "no such sample";
            await Until(() => grid.Items.Count == 0 && Element<TextBlock>(window, "IssueEmpty").IsVisible, "empty report");
            check(!Element<FrameworkElement>(window, "IssueDetails").IsVisible, "empty report reclaims detail area");
            check(!grid.IsVisible, "empty reports hide the grid and headers");
            ExpectUi(!window.DetailsMenu.IsEnabled, "empty grid cannot open details");
            SaveImage(client, Path.ChangeExtension(png, null) + "-empty.png");
            Element<MenuItem>(window, "StrictMenu").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => Element<Button>(window, "SideChanges").IsVisible && Settings.Load(home).Review == ReviewMode.Strict, "strict mode applied");
            Element<Button>(window, "SideChanges").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => grid.Items.Count > 0, "strict activity");
            check(Spoken(grid) == L.T("Review.Activity"), "strict activity grid announces File activity instead of Reports");
            await VerifyViewNames(window, check);
            check(grid.Items.OfType<Finding>().Sum(row => row.Members?.Count ?? 1) == 4 &&
                Element<TextBlock>(window, "SideIssueCount").Text == "1", "strict separates four path events from a content risk");
            grid.SelectedIndex = 0;
            await Idle(window);
            SaveImage(client, Path.ChangeExtension(png, null) + "-strict.png");
            ExpectUi(!window.IssueExpected.IsVisible && !window.IssueActual.IsVisible,
                "absent digests leave no hidden focus targets");
            grid.SelectedItem = grid.Items.OfType<Finding>().First(f => f.Members is { Count: > 1 });
            await Idle(window);
            check(TestKey(grid, System.Windows.Input.Key.Enter), "Enter expands one selected folder");
            await Until(() => grid.Items.Count == 2 && grid.Items.OfType<Finding>().All(f => f.Members == null),
                "expanded strict directory members");
            var labels = window.IssueTable.Items.OfType<Finding>().Select(f => f.Path).ToArray();
            window.IssueTable.SelectAll();
            L.SetLanguage("en");
            await Idle(window);
            ExpectUi(window.IssueTable.SelectedItems.Count == labels.Length, "language change retains multi-selection");
            L.SetLanguage("zh-Hans");
            await Idle(window);
            Element<MenuItem>(window, "StandardMenu").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Until(() => !Element<Button>(window, "SideChanges").IsVisible && Settings.Load(home).Review == ReviewMode.Standard, "standard mode restored");
            check(Element<TabItem>(window, "NavHome").IsSelected, "switching back closes the strict activity page");
            var tray = new TrayMenuWindow(window, () => { }, () => { }, () => Task.CompletedTask);
            check(tray.FindName("VerifyButton") is Button, "tray menu exposes the verification command");
            tray.Close();
            await Navigate(window, 4);
            var sections = Element<ComboBox>(window, "SectionBox");
            foreach (var (key, control) in new[] { ("changes", "ReviewBox"), ("scope", "ExclusionsBox"),
                ("load", "BusyBox"), ("plan", "WeeklyBox"), ("storage", "SettingsDb"), ("appearance", "LanguageBox") })
            {
                sections.SelectedValue = key;
                await Idle(window);
                check(Element<FrameworkElement>(window, control).IsVisible, "settings group " + key);
            }
        }
        finally { await window.StopAsync(); window.Close(); }
    }

    static MainWindow PreviewWindow(Settings settings, string home, bool start = true)
    {
        var window = new MainWindow(settings, home, startMonitoring: start)
        {
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000,
            Top = -30000,
            Width = 900,
            Height = 640,
        };
        // A hosted runner can have a smaller desktop than the screenshot. Canvas
        // gives the real view its own layout size while keeping it in a live window.
        var client = (FrameworkElement)window.Content;
        window.Content = null;
        window.Content = new Canvas { Children = { client } };
        return window;
    }

    static async Task<FrameworkElement> SizeClient(MainWindow window, int width, int height)
    {
        var client = (FrameworkElement)((Canvas)window.Content).Children[0];
        client.Width = width;
        client.Height = height;
        await Idle(window);
        if (Math.Round(client.ActualWidth) != width || Math.Round(client.ActualHeight) != height)
            throw new InvalidOperationException($"Requested {width}x{height} client, got {client.RenderSize}.");
        return client;
    }

    static async Task Capture(
        MainWindow window,
        string root,
        int files,
        string overviewPath,
        Action<bool, string> check
    )
    {
        string directory = Path.GetDirectoryName(overviewPath)!;
        string stem = Path.GetFileNameWithoutExtension(overviewPath);
        var client = await SizeClient(window, 1150, 790);
        var count = Element<TextBlock>(window, "CountFiles");
        await Until(
            () =>
                int.TryParse(count.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out int n)
                && n == files,
            "the populated catalog total"
        );

        for (int i = 0; i < Pages.Length; i++)
        {
            await Navigate(window, i);
            if (i == 1)
            {
                var table = Element<DataGrid>(window, "IssueTable");
                await Until(() => table.Items.Count == 2, "the two detected sample anomalies");
                var filter = Element<ComboBox>(window, "IssueFilter");
                var changes = Element<Button>(window, "SideChanges");
                check(changes.IsVisible && Element<TextBlock>(window, "SideChangeCount").Text == "2"
                    && Element<TextBlock>(window, "SideIssueCount").Text == "3",
                    "sidebar separates two observed removals from three unresolved integrity issues");
                changes.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Until(() => table.SelectedItem is Finding { IsPathChange: true, Members.Count: 2 },
                    "recorded path changes");
                await Idle(window);
                check(!Element<Button>(window, "AcceptAction").IsVisible && !Element<Button>(window, "SelectResults").IsVisible
                    && !Element<Button>(window, "ExportIssuesAction").IsVisible,
                    "the activity view requires no manual confirmation or bulk approval");
                SaveImage(client, Path.Combine(directory, stem + "-activity.png"));
                var activityFilter = Element<ComboBox>(window, "ActivityFilter");
                activityFilter.SelectedValue = "activity-recycled";
                await Until(() => table.Items.Count == 0 && Element<TextBlock>(window, "IssueEmpty").IsVisible,
                    "filtered activity only");
                Element<Button>(window, "SideNav1").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Until(() => table.Items.Count == 2 && filter.IsVisible, "return from activity to active alerts");
                table.SelectAll();
                check(table.SelectedItems.Count == 2 && !Element<Button>(window, "AcceptAction").IsEnabled,
                    "mixed selection never approves hashes or removals");
                filter.SelectedValue = "missing";
                await Until(() => table.Items.Count == 1 && Element<Button>(window, "AcceptAction").IsEnabled,
                    "missing-only review");
                check(Element<Button>(window, "GroupAction").IsVisible && table.SelectedItem is Finding { Members.Count: 2 },
                    "smart mode presents a single missing directory with two explicit files");
                Element<Button>(window, "GroupAction").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Until(() => table.Items.Count == 2 && table.Items.OfType<Finding>().All(x => x.Members == null),
                    "expanded directory members");
                Element<Button>(window, "SelectResults").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                check(table.SelectedItems.Count == 2 && Equals(Element<Button>(window, "AcceptAction").Content, L.T("Review.Confirm", 2)),
                    "all expanded missing paths can be selected for batch confirmation");
                Element<CheckBox>(window, "ShowEach").IsChecked = false;
                Element<CheckBox>(window, "ShowEach").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var preview = window.ReviewDialog(L.T("Review.Confirm", 525), L.T("Review.RemovalBody", 525), Enumerable.Range(0, 525).Select(i => $"test{i}"));
                check(preview.PathsList.Items.Count == 525 && preview.Dismiss.IsDefault && preview.Dismiss.IsCancel,
                    "review previews include all selected paths and default to cancellation");
                ExpectUi(preview.Title.Contains(preview.Heading.Text) && preview.Heading.Text != L.T("Review.Title"),
                    "removal dialog uses action heading and title");
                preview.Close();
                filter.SelectedValue = "all";
                await Until(() => table.Items.Count == 2, "all active issues");
                var search = Element<TextBox>(window, "IssueSearch");
                search.Text = "street-timelapse";
                await Until(
                    () =>
                        table.Items.Count == 1
                        && table.Items.OfType<Finding>().Single().State == "missing",
                    "the missing file search result"
                );
                search.Clear();
                await Until(
                    () => table.Items.Count == 2,
                    "all anomalies after clearing the search"
                );
                var finding = table.Items.OfType<Finding>().Single(item => item.State == "changed");
                table.SelectedItem = finding;
                check(
                    Element<TextBox>(window, "IssueExpected").Text == finding.Expected
                        && Element<TextBox>(window, "IssueActual").Text == finding.Actual
                        && finding.Expected != finding.Actual,
                    "anomaly search and selected baseline/observed digests"
                );
                var realRows = table.ItemsSource;
                table.ItemsSource = new[] { finding, finding with { Path = @"Archive\second.json" } };
                table.SelectAll();
                var accept = Element<Button>(window, "AcceptAction");
                check(table.SelectedItems.Count == 2 && accept.IsVisible && accept.IsEnabled,
                    "a selection of two mismatches can open a single approval preview");
                table.ItemsSource = realRows;
                table.SelectedItem = finding;
            }
            else if (i == 2)
            {
                var table = Element<DataGrid>(window, "RoundTable");
                await Until(() => table.Items.Count == 2, "two completed verification rounds");
                table.SelectedIndex = 0;
            }
            else if (i == 0)
            {
                var inventory = Element<DataGrid>(window, "FileTable");
                var search = Element<TextBox>(window, "FileSearch");
                await Until(() => inventory.Items.Count == files, "the populated file inventory");
                const string sample = @"设计\色彩配置.icc";
                search.Text = "色彩配置";
                await Until(() => inventory.Items.Count == 1, "the filtered file inventory");
                inventory.SelectedIndex = 0;
                using var stream = File.OpenRead(Path.Combine(root, sample));
                string expected = Convert.ToHexStringLower(SHA256.HashData(stream));
                await Until(
                    () =>
                        Element<TextBox>(window, "FilePath").Text == sample
                        && string.Equals(
                            Element<TextBox>(window, "FileDigest").Text,
                            expected,
                            StringComparison.OrdinalIgnoreCase
                        ),
                    "the selected file's verified digest and relative path"
                );
                search.Clear();
                await Until(
                    () => inventory.Items.Count == files,
                    "all file records after clearing the search"
                );
                inventory.SelectedIndex = 0;
                check(true, "inventory filters actual records and opens the right digest");
                var missing = inventory.Items.OfType<FileEntry>().First(f => f.State == "missing");
                inventory.SelectedItem = missing;
                await Idle(window);
                ExpectUi(!((Panel)window.FileActual.Parent).Children.OfType<Button>()
                    .Single(b => b.Tag == window.FileActual).IsEnabled, "missing digest cannot be copied");
                inventory.SelectedIndex = 0;
            }
            else if (Pages[i].Name == "VolumeView")
            {
                var volumes = Element<DataGrid>(window, "VolumeTable");
                await Until(() => volumes.Items.Count > 0, "local volume inventory");
                var drive = volumes.Items.OfType<LocalVolume>().First(v =>
                    string.Equals(v.Root, Path.GetPathRoot(window.MonitoredRoot), StringComparison.OrdinalIgnoreCase));
                volumes.SelectedItem = drive;
                bool opened = TestKey(volumes, System.Windows.Input.Key.Enter);
                await Idle(window);
                ExpectUi(opened && window.VolumeDetailPanel.IsVisible && Spoken(window.OpenVolumeExplorerAction) == L.T("UI.OpenInExplorer"),
                    "Enter shows selected volume properties");
                if (window.VolumeDetailPanel.IsVisible)
                {
                    ExpectUi(Descendants<Button>(window.VolumeDetailPanel)
                        .Count(b => b.IsVisible && Spoken(b) == L.T("UI.ViewIndexedFiles")) == 1,
                        "monitored volume has one indexed files action");
                    SaveImage(client, Path.Combine(directory, stem + "-volume-detail.png"));
                    ExpectUi(TestKey(window.OpenVolumeExplorerAction, System.Windows.Input.Key.Escape)
                        && window.VolumeOverviewPanel.IsVisible && Equals(volumes.SelectedItem, drive), "Escape returns to volume list");
                }
            }

            await Idle(window);
            foreach (var table in Descendants<DataGrid>(window).ToList()) CheckGridNames(table);
            string path =
                i == 0 ? overviewPath : Path.Combine(directory, stem + Pages[i].Suffix + ".png");
            SaveImage(client, path);
            check(File.Exists(path), $"rendered populated {Pages[i].Name} workspace at 1150x790");
        }

        await SizeClient(window, 900, 640);
        for (int i = 0; i < Pages.Length; i++)
        {
            await Navigate(window, i);
            var page = Element<FrameworkElement>(window, Pages[i].Name);
            var origin = page.TranslatePoint(new Point(), client);
            bool inViewport =
                origin.X >= -1
                && origin.Y >= -1
                && origin.X + page.ActualWidth <= client.ActualWidth + 1
                && origin.Y + page.ActualHeight <= client.ActualHeight + 1;
            check(
                inViewport && page.ActualWidth > 240 && page.ActualHeight > 120,
                $"compact {Pages[i].Name} viewport fits the window"
            );
        }
        SaveImage(client, Path.Combine(directory, stem + "-compact-settings.png"));
        foreach (string name in new[] { "RootBox", "SaveAction" })
        {
            var action = Element<FrameworkElement>(window, name);
            action.BringIntoView();
            await Idle(window);
            var position = action.TranslatePoint(new Point(), client);
            var bounds = new Rect(new Size(client.ActualWidth + 1, client.ActualHeight + 1));
            check(
                action.IsVisible && bounds.Contains(new Rect(position, action.RenderSize)),
                $"compact settings can reach {name}"
            );
        }

        await SizeClient(window, 1150, 790);
        await VerifyLanguages(window, client, directory, stem, check);
    }

    static async Task CheckBatchWindow(string workspace, string output, Action<bool,string> check)
    {
        string home = Directory.CreateDirectory(Path.Combine(workspace, "batch-ui")).FullName;
        string root = Directory.CreateDirectory(Path.Combine(workspace, "batch-files")).FullName;
        var options = Settings.Bind(root, new Settings { Weekly = false, Review = ReviewMode.Custom });
        using var db = new Catalog(options.Database(home), root, 1, options.Volume);
        string[] paths = [@"Reports\transfer.jsonl", @"Reports\items.json", @"Reports\archive.ps1",
            @"Reports\index.json", @"Reports\stats.txt", @"Other\edit.txt", @"Reports\lost.txt"];
        db.Discover(paths, 0);
        while (db.Next(false) is { } w)
            db.Record(w, "ok", "", Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(w.Path))), 16);
        db.StartRound();
        while (db.Next(true) is { } w)
            if (w.Path.EndsWith("lost.txt")) db.Record(w, "missing", "", null, 0);
            else db.Record(w, "changed", "实测 SHA-256 与已保存的校验值不同",
                Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(w.Path + "v2"))), 28);
        var owner = PreviewWindow(options, home, start: false);
        Theme.SetMode("dark");
        owner.Show();
        try
        {
            var client = await SizeClient(owner, 1150, 790);
            await Navigate(owner, 1);
            Element<TextBox>(owner, "IssueSearch").Text = "Reports";
            var table = Element<DataGrid>(owner, "IssueTable");
            var batch = Element<Button>(owner, "BatchAction");
            await Until(() => batch.IsVisible && table.Items.Count == 6, "filtered batch");
            check(Equals(batch.Content, L.T("Changes.Batch", 5)), "batch count excludes missing and filtered-out files");
            string basename = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileNameWithoutExtension(output));
            SaveImage(client, basename + "-batch.png");
            async Task<ReviewWindow> OpenPreview()
            {
                batch.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                await Until(() => owner.OwnedWindows.OfType<ReviewWindow>().Any(x => x.IsVisible), "owned review");
                var dialog = owner.OwnedWindows.OfType<ReviewWindow>().Single(x => x.IsVisible);
                try
                {
                    dialog.Left = dialog.Top = -30000;
                    await Idle(owner);
                    if (dialog.Selected.Length != 5) throw new Exception("Incorrect selection in preview");
                    return dialog;
                }
                catch { dialog.Close(); throw; }
            }
            var cancelled = await OpenPreview();
            cancelled.Close();
            await Until(() => batch.IsEnabled, "cancelled review");
            check(db.Next(false) == null, "closing the batch preview queues nothing");
            var dialog = await OpenPreview();
            try
            {
                var first = (ListBoxItem)dialog.FileList.ItemContainerGenerator.ContainerFromIndex(0);
                var box = FindCheck(first)!;
                box.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
                dialog.Commit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            finally { if (dialog.IsVisible) dialog.Close(); }
            await Until(() => table.Items.OfType<Finding>().Count(x => x.ApprovalPending) == 4, "queued approvals");
            check(!batch.IsVisible && db.ReviewItems("", "changed", options).Count(x => x.CanApprove) == 2
                && db.Next(false)?.Approved != null, "one modal confirmation queues exactly the checked subset");
            var queued = table.Items.OfType<Finding>().First(x => x.ApprovalPending);
            table.ScrollIntoView(queued);
            await Idle(owner);
            CheckQueuedStatus(table, queued);
        }
        finally { await owner.StopAsync(); owner.Close(); }
    }

    static CheckBox? FindCheck(DependencyObject root)
    {
        if (root is CheckBox checkBox) return checkBox;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindCheck(VisualTreeHelper.GetChild(root, i)) is { } result) return result;
        return null;
    }

    static async Task VerifyChangeDialog(MainWindow window, string output, string name, Action<bool,string> check)
    {
        string[] files = ["transfer.jsonl", "index.json", "missing.json", "archive.ps1", "report.txt"];
        ChangeFacts[] samples = [
            new(Appended: 12804, SameRounds: 3),
            new(Shape: "keys", Added: 17, Removed: 4, SizeDelta: 1064),
            new(Shape: "strings", Added: 0, Removed: 2, SizeDelta: -288),
            new(WriteReason: 1, WriteTime: Paths.Now - 3600, SizeDelta: 170),
            new(SameRounds: 2)
        ];
        var rows = files.Select((file, i) => new Finding(@"Archive\Reports\" + file, "changed", "",
            Convert.ToHexStringLower(SHA256.HashData([(byte)i])),
            Convert.ToHexStringLower(SHA256.HashData([(byte)(i + 30)])), Paths.Now)).ToArray();
        var view = new ReviewWindow(window, rows, rows.Zip(samples).ToDictionary(p => p.First.Path, p => p.Second))
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000, ShowActivated = false
        };
        view.Show();
        try
        {
            await Idle(window);
            var first = (ListBoxItem)view.FileList.ItemContainerGenerator.ContainerFromIndex(0);
            ExpectUi(view.Title.Contains(view.Heading.Text), "batch window announces action in title");
            var box = FindCheck(first) ?? throw new Exception("Missing file checkbox");
            check(view.Heading.Text == L.T("Changes.Title") && view.Dismiss.IsCancel && view.Dismiss.IsDefault
                && view.Commit.IsEnabled && view.Selected.Length == 5 && view.Baseline.Text == rows[0].Expected
                && view.Measured.Text == rows[0].Actual && box.IsChecked == true && view.ToggleAll.IsChecked == true,
                name + " themed change review defaults to cancel and shows both hashes");
            SaveImage((FrameworkElement)view.Content, output);
            box.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            view.FileList.SelectedIndex = 1;
            check(view.Selected.SequenceEqual(rows.Skip(1)) && view.ToggleAll.IsChecked == null
                && view.FilePath.Text == rows[1].Path && view.Explanation.Text.Contains(L.T("Changes.Keys", 17, 4)),
                name + " inspecting a row does not modify the checked subset");
            view.ToggleAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            view.ToggleAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            check(!view.Commit.IsEnabled && view.Selected.Length == 0, name + " empty approvals blocked");
        }
        finally { view.Close(); }

    }

    static async Task VerifyLanguages(MainWindow window, FrameworkElement client, string directory,
        string stem, Action<bool, string> check)
    {
        var language = Element<ComboBox>(window, "LanguageBox");
        var day = Element<ComboBox>(window, "DayBox");
        var weekly = Element<CheckBox>(window, "WeeklyBox");
        var quiet = Element<TextBox>(window, "QuietBox");
        var save = Element<Button>(window, "SaveAction");
        quiet.Text = "447";
        day.SelectedIndex = 4;
        weekly.IsChecked = false;
        check(!day.IsEnabled && save.FocusVisualStyle != null, "disabled schedule and keyboard button focus style");
        weekly.IsChecked = true;
        foreach (var (code, dayText, buttonText) in new[] {
            ("zh-Hans", "星期四", "应用设置"), ("en", "Thursday", "Apply settings"), ("ja", "木曜日", "設定を適用")
        })
        {
            await Navigate(window, 4);
            language.SelectedValue = code;
            var mode = Element<ComboBox>(window, "ReviewBox");
            Element<ComboBox>(window, "SectionBox").SelectedValue = "changes";
            mode.SelectedValue = "Custom";
            foreach (string theme in new[] { "light", "dark", "system" })
            {
                Element<ComboBox>(window, "ThemeBox").SelectedValue = theme;
                await Idle(window);
                Element<ComboBox>(window, "SectionBox").SelectedValue = "changes";
                await Idle(window);
                check(Theme.Mode == theme && Element<CheckBox>(window, "MovesBox").IsVisible
                    && Equals(Element<CheckBox>(window, "GroupBoxOption").Content, L.T("Review.Group"))
                    && !Element<TextBox>(window, "ExclusionsBox").IsVisible,
                    $"{code} {theme} custom review settings render in the live window");
                ExpectUi(window.QuietChangesBox.IsVisible && window.QuietChangesBox.Template == window.GroupBoxOption.Template &&
                    window.QuietChangesBox.Foreground == window.GroupBoxOption.Foreground,
                    code + " " + theme + " custom checkbox follows Fluent theme");
                if (theme == "dark") SaveImage(client, Path.Combine(directory, stem + "-review-" + code + ".png"));
                await VerifyChangeDialog(window, Path.Combine(directory, $"{stem}-changes-{code}-{theme}.png"),
                    code + " " + theme, check);
            }
            mode.SelectedValue = "Strict";
            await Idle(window);
            ExpectUi(!window.QuietChangesBox.IsVisible && window.GroupBoxOption.IsVisible,
                code + " strict mode hides only the custom quiet control");
            Element<ComboBox>(window, "SectionBox").SelectedValue = "appearance";
            language.BringIntoView();
            await Idle(window);
            check(L.Language == code && Equals(save.Content, buttonText) && Equals(day.SelectedItem, dayText)
                && quiet.Text == "447" && window.EnabledMonitor,
                $"{code} live switch keeps monitoring, unsaved input and the selected weekday");
            language.IsDropDownOpen = true;
            await Idle(window);
            var popup = language.Template.FindName("PART_Popup", language) as Popup;
            check(popup is { IsOpen: true } && language.Items.Count == 3
                && language.ItemContainerGenerator.ContainerFromIndex(2) is ComboBoxItem { ActualHeight: > 0 },
                $"{code} language selector opens and renders all choices");
            language.IsDropDownOpen = false;
            await Idle(window);
            SaveImage(client, Path.Combine(directory, stem + "-settings-" + code + ".png"));
            await Navigate(window, 1);
            var grid = Element<DataGrid>(window, "IssueTable");
            await Until(() => grid.Items.OfType<Finding>().Any(f => f.State == "changed"), "the localized issues grid");
            var finding = grid.Items.OfType<Finding>().First(f => f.State == "changed");
            if (code is "en" or "zh-Hans")
            {
                grid.SelectedItem = finding;
                await Idle(window);
                check(Element<TextBox>(window, "IssueActual").Text == finding.Actual
                    && Element<TextBox>(window, "IssueExpected").Text == finding.Expected,
                    $"{code} documentation screenshot shows both synthetic digests");
                // Only the workspace tabs are public: the surrounding window lists real devices
                // and the temporary directory of the Windows user running the checks.
                var tabs = Element<TabControl>(window, "WorkTabs");
                var drawing = new DrawingVisual();
                using (var dc = drawing.RenderOpen())
                {
                    var bounds = new Rect(tabs.RenderSize);
                    dc.DrawRectangle(tabs.Background ?? window.Background ?? Brushes.White, null, bounds);
                    dc.DrawRectangle(new VisualBrush(tabs), null, bounds);
                }
                SaveBitmap(drawing, tabs.RenderSize, Path.Combine(directory, stem + "-demo-" + code + ".png"));
            }
            check(finding.DisplayDetail == CoreText.Display("实测 SHA-256 与已保存的校验值不同")
                && (code == "zh-Hans" || finding.DisplayDetail != finding.Detail)
                && grid.Columns.Select(c => c.Header).OfType<TextBlock>().Any(t => t.Text == L.T("UI.Status")),
                $"{code} existing catalog diagnostics and visible table headers use the chosen language");
            await Navigate(window, 2);
            await Navigate(window, 3);
            await Navigate(window, 0);
            await SizeClient(window, 846, 570);
            ExpectUi(window.FileSearch.TranslatePoint(new Point(window.FileSearch.ActualWidth, 0), window).X
                <= window.PageLabel.TranslatePoint(new Point(), window).X + 1, code + " narrow file search and paging fit");
            await SizeClient(window, 900, 640);
        }
        await Navigate(window, 4);
        window.TogglePause();
        language.SelectedValue = "en";
        await Until(() => Element<TextBlock>(window, "Stage").Text == "Paused", "the paused English monitor");
        language.SelectedValue = "ja";
        await Until(() => Element<TextBlock>(window, "Stage").Text == "一時停止中", "the paused Japanese monitor");
        check(window.EnabledMonitor, "switching languages preserves a paused monitoring session");
        window.TogglePause();
    }

    static async Task Navigate(MainWindow window, int index)
    {
        switch (Element<FrameworkElement>(window, Pages[index].Nav))
        {
            case TabItem tab:
                tab.IsSelected = true;
                break;
            case TreeViewItem item:
                item.IsSelected = true;
                break;
            case ListBoxItem item:
                item.IsSelected = true;
                break;
            case ButtonBase button:
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                break;
            default:
                throw new InvalidOperationException("Unsupported navigation control at " + index);
        }
        await Idle(window);
        var page = Element<FrameworkElement>(window, Pages[index].Name);
        await Until(() => page.IsVisible, "navigation to " + Pages[index].Name);
    }

    static T Element<T>(MainWindow window, string name)
        where T : FrameworkElement =>
        window.FindName(name) as T
        ?? throw new InvalidOperationException("Missing control " + name);

    static async Task Idle(MainWindow window)
    {
        await window.Dispatcher.InvokeAsync(
            window.UpdateLayout,
            DispatcherPriority.ApplicationIdle
        );
    }

    static async Task Until(Func<bool> condition, string description)
    {
        var wait = Stopwatch.StartNew();
        while (!condition())
        {
            if (wait.Elapsed.TotalSeconds >= 12)
                throw new TimeoutException("Visual QA timed out waiting for " + description);
            await Task.Delay(65);
        }
    }

    static void SaveImage(FrameworkElement view, string outputPath)
    {
        view.UpdateLayout();
        SaveBitmap(view, view.RenderSize, outputPath);
    }

    static void SaveBitmap(Visual view, Size size, string outputPath)
    {
        var bitmap = new RenderTargetBitmap(
            (int)Math.Round(size.Width),
            (int)Math.Round(size.Height),
            96,
            96,
            PixelFormats.Pbgra32
        );
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(outputPath);
        encoder.Save(output);
        Console.WriteLine($"VIEW {bitmap.PixelWidth}x{bitmap.PixelHeight} {outputPath}");
    }
}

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

internal static class VisualChecks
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
        var settings = Settings.Bind(root, new Settings { ScheduleFrom = Paths.Now });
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
        using var catalog = new Catalog(settings.Database(home));
        catalog.Discover(files, 0);
        InspectQueue(catalog, root);
        catalog.StartRound();
        InspectQueue(catalog, root);
        using (var stream = File.OpenWrite(Path.Combine(root, files[1])))
            stream.Write("changed"u8);
        File.Delete(Path.Combine(root, files[5]));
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
                        await AppRegression.RunAsync(workspace, check);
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

    static MainWindow PreviewWindow(Settings settings, string home)
    {
        var window = new MainWindow(settings, home)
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
            }
            else if (Pages[i].Name == "VolumeView")
            {
                var volumes = Element<DataGrid>(window, "VolumeTable");
                await Until(() => volumes.Items.Count > 0, "local volume inventory");
                volumes.SelectedIndex = 0;
            }

            await Idle(window);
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

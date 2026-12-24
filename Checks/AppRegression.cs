using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using DiskHashWatch;
using Microsoft.Win32;

internal static class AppRegression
{
    public static async Task RunAsync(string workspace, Action<bool, string> check)
    {
        var home = Directory.CreateDirectory(Path.Combine(workspace, "ui-state")).FullName;
        var a = ForFolder(workspace, "ui-a");
        var b = ForFolder(workspace, "ui-b");
        var c = ForFolder(workspace, "ui-c");
        a.Save(home);
        using var catalog = new Catalog(a.Database(home));
        catalog.SetMeta("paused", "1");
        foreach (var name in new[] { "A", "B" })
        {
            File.WriteAllText(Path.Combine(a.Root, name), name);
            catalog.Discover([name], 0);
            catalog.Record(catalog.Next(false)!, "ok", "", Hash(name), 1);
        }
        SetResult(catalog, "A", true);
        File.WriteAllText(b.Database(home), "damaged test catalog");

        var alerts = new List<string>();
        var window = Desktop.OpenSavedWindow(home);
        try
        {
            window.Alert += alerts.Add;
            check(catalog.ReadAlerts().Faults == 1, "reopening a current catalog retains its outstanding alert");
            await Until(() => alerts.Count > 0, "background alert before first Show");
            check(!window.IsLoaded && alerts.Count == 1, "tray startup delivers existing issues before the first window opens");
            SetResult(catalog, "A", false);
            SetResult(catalog, "B", true);
            await window.PollAlerts(Environment.TickCount64);
            check(alerts.Count == 1, "alerts coalesce during cooldown");
            await window.PollAlerts(Environment.TickCount64 + 61_000);
            check(alerts.Count == 2 && catalog.ReadAlerts().Faults == 1, "a different faulty file is announced when the total is unchanged");
            SetResult(catalog, "B", true);
            await window.PollAlerts(Environment.TickCount64 + 122_000);
            check(alerts.Count == 2, "repeated measurements of the same mismatch do not announce it again");

            var repeated = new List<string>();
            var reopened = Desktop.OpenSavedWindow(home);
            try
            {
                reopened.Alert += repeated.Add;
                await reopened.PollAlerts(Environment.TickCount64 + 180_000);
                check(repeated.Count == 0, "a restart cannot repeat the delivered mismatch notification");
            }
            finally { await reopened.StopAsync(); reopened.Close(); }
            ShowOffscreen(window);
            await DiagnosticsMenuRegression.Active(window, check);
            SaveFolder(window, b.Root);
            await Until(() => Get<Button>(window, "SaveAction").IsEnabled, "rejected catalog switch");
            check(window.EnabledMonitor && Settings.Load(home).Root == a.Root
                && Get<FrameworkElement>(window, "SettingsNotice").IsVisible,
                "a damaged target leaves the active monitor and saved settings intact");
            window.TogglePause();
            await Until(() => catalog.Meta("paused") == "0", "original engine processes pause command after switch failure");
            check(true, "the original monitor still accepts commands after a failed switch");
        }
        finally
        {
            await window.StopAsync();
            window.Close();
        }

        b.Save(home);
        window = Desktop.OpenSavedWindow(home);
        try
        {
            ShowOffscreen(window);
            DiagnosticsMenuRegression.Inactive(window, check);
            check(!window.EnabledMonitor && Get<FrameworkElement>(window, "Options").IsVisible
                && Get<TextBlock>(window, "SettingsNoticeText").Text.Length > 0,
                "startup with a damaged saved catalog opens recovery settings");
            SaveFolder(window, c.Root);
            await Until(() => Get<Button>(window, "SaveAction").IsEnabled, "recover from a damaged catalog");
            check(window.EnabledMonitor && Settings.Load(home).Root == c.Root
                && File.ReadAllText(b.Database(home)) == "damaged test catalog",
                "choosing a valid folder in recovery starts monitoring and preserves the damaged catalog");

            SaveFolder(window, a.Root);
            await window.StopAsync();
            check(!window.EnabledMonitor, "quitting during a settings save cannot restart the worker after shutdown");
        }
        finally
        {
            await window.StopAsync();
            window.Close();
        }

        await ReadOnlyCatalog(workspace, check);
        await MissingCatalog(workspace, check);
        VerifyRollback(workspace, c, check);
        await SaveAfterReplacement(workspace, check);
        await RetiredProviderRecovery(workspace, check);

        File.WriteAllText(Path.Combine(home, "settings.json"), "{");
        window = Desktop.OpenSavedWindow(home);
        try
        {
            ShowOffscreen(window);
            check(!window.EnabledMonitor && Get<FrameworkElement>(window, "SettingsNotice").IsVisible
                && File.ReadAllText(Path.Combine(home, "settings.json")) == "{",
                "malformed settings open recovery without overwriting the saved file");
        }
        finally
        {
            await window.StopAsync();
            window.Close();
        }
    }

    static Settings ForFolder(string workspace, string folder) =>
        Settings.Bind(Directory.CreateDirectory(Path.Combine(workspace, folder)).FullName, new Settings { Weekly = false });

    static async Task RetiredProviderRecovery(string workspace, Action<bool, string> check)
    {
        string home = Path.Combine(workspace, "ui-retired-provider");
        var unsupported = new Settings { Root = @"\\example.invalid\share\archive", Volume = "invalid-volume", Enabled = true };
        unsupported.Save(home);
        string config = Path.Combine(home, "settings.json");
        string initial = File.ReadAllText(config);
        var local = ForFolder(workspace, "ui-windows-root");
        var window = Desktop.OpenSavedWindow(home);
        try
        {
            ShowOffscreen(window);
            string notice = Get<TextBlock>(window, "SettingsNoticeText").Text;
            check(!window.EnabledMonitor && Get<FrameworkElement>(window, "SettingsNotice").IsVisible
                && notice.Contains("NTFS") && notice.Contains("FAT32") && File.ReadAllText(config) == initial
                && !Directory.Exists(Path.Combine(home, "collections")),
                "a saved retired provider opens recovery settings with the supported formats and no new catalog");
            var ntfs = new LocalVolume(@"X:\", "", "NTFS", 100, 90, null, "", null);
            var other = ntfs with { Root = @"Y:\", Format = "ext4" };
            var grid = Get<DataGrid>(window, "VolumeTable");
            var action = Get<Button>(window, "MonitorVolumeAction");
            grid.ItemsSource = new[] { ntfs, other };
            grid.SelectedItem = ntfs;
            bool windowsAvailable = action.IsEnabled;
            grid.SelectedItem = other;
            check(windowsAvailable && !action.IsEnabled, "only supported readable volumes offer the monitor action");

            SaveFolder(window, local.Root);
            await Until(() => window.EnabledMonitor && Get<Button>(window, "SaveAction").IsEnabled, "recover on a local Windows volume");
            string windowsConfig = File.ReadAllText(config);
            SaveFolder(window, @"\\wsl.localhost\Removed\home\Archive");
            await Until(() => Get<Button>(window, "SaveAction").IsEnabled, "reject a retired provider while monitoring");
            check(window.EnabledMonitor && File.ReadAllText(config) == windowsConfig && Settings.Load(home).Volume == local.Volume
                && Get<FrameworkElement>(window, "SettingsNotice").IsVisible,
                "recovery starts a Windows monitor and a later unsupported selection leaves its saved binding intact");
        }
        finally
        {
            await window.StopAsync();
            window.Close();
        }
    }

    static async Task ReadOnlyCatalog(string workspace, Action<bool, string> check)
    {
        var settings = ForFolder(workspace, "readonly-root");
        var home = Path.Combine(workspace, "readonly-home");
        settings.Save(home);
        var path = settings.Database(home);
        using (var db = new Catalog(path)) db.SetMeta("paused", "1");
        var original = File.ReadAllBytes(path);
        var attributes = File.GetAttributes(path);
        File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
        try
        {
            var window = Desktop.OpenSavedWindow(home, startMonitoring: false);
            try
            {
                ShowOffscreen(window);
                foreach (var (code, hint) in new[] { ("en", "permission"), ("ja", "権限"), ("zh-Hans", "权限") })
                {
                    L.SetLanguage(code);
                    check(!window.EnabledMonitor && window.SettingsNoticeText.Text.Contains(hint)
                        && File.ReadAllBytes(path).SequenceEqual(original),
                        code + " a read-only catalog stays intact with localized permission guidance");
                    // Exercise the live recovery panel without changing desktop scaling.
                    var root = (FrameworkElement)window.Content;
                    foreach (double scale in new[] { 1.25, 1.50, 1.75, 2.0 })
                    {
                        root.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
                        window.Width = 900 * scale;
                        window.Height = 660 * scale;
                        window.UpdateLayout();
                        var text = window.SettingsNoticeText;
                        check(window.SettingsNotice.IsVisible && text.ActualHeight > 0 && text.ActualWidth > 0
                            && text.DesiredSize.Height <= text.ActualHeight + 1 && window.SaveAction.IsVisible
                            && window.SaveAction.ActualHeight >= 24, $"{code} recovery message and retry action at {scale:P0} layout scale");
                    }
                }
            }
            finally { await window.StopAsync(); window.Close(); }
        }
        finally { File.SetAttributes(path, attributes); }
    }

    static async Task MissingCatalog(string workspace, Action<bool, string> check)
    {
        var settings = ForFolder(workspace, "missing-catalog-root");
        var home = Path.Combine(workspace, "missing-catalog-home");
        settings.Save(home);
        var config = Path.Combine(home, "settings.json");
        var original = File.ReadAllBytes(config);
        var file = settings.Database(home);
        var window = Desktop.OpenSavedWindow(home, startMonitoring: false);
        try
        {
            ShowOffscreen(window);
            check(!window.EnabledMonitor && !File.Exists(file) && window.SettingsNotice.IsVisible,
                "a saved monitor cannot silently start with an empty replacement catalog");
            foreach (var language in new[] { "en", "ja", "zh-Hans" })
            {
                L.SetLanguage(language);
                string notice = window.SettingsNoticeText.Text;
                check(notice.Contains(language switch { "en" => "missing", "ja" => "見つかりません", _ => "找不到" })
                    && window.SettingsDb.Text == file, language + " missing catalog names the configured location and recovery action");
            }
            SaveFolder(window, settings.Root);
            await Until(() => window.SaveAction.IsEnabled, "retry without the saved catalog");
            check(!window.EnabledMonitor && !File.Exists(file) && File.ReadAllBytes(config).SequenceEqual(original),
                "retrying the same location leaves missing database and saved preferences untouched");
        }
        finally { await window.StopAsync(); window.Close(); }
    }

    static async Task SaveAfterReplacement(string workspace, Action<bool, string> check)
    {
        string home = Path.Combine(workspace, "ui-replacement-state");
        var selected = ForFolder(workspace, "ui-original-root");
        selected.Save(home);
        File.WriteAllText(Path.Combine(selected.Root, "saved"), "trusted");
        using (var db = new Catalog(selected.Database(home)))
        {
            db.Discover(["saved"], 0);
            db.Record(db.Next(false)!, "ok", "", Hash("trusted"), 7);
            db.SetMeta("paused", "1");
        }
        var window = Desktop.OpenSavedWindow(home);
        try
        {
            ShowOffscreen(window);
            Directory.Move(selected.Root, selected.Root + "-retired");
            Directory.CreateDirectory(selected.Root);
            Get<TextBox>(window, "QuietBox").Text = "451";
            SaveFolder(window, selected.Root);
            await Until(() => Get<Button>(window, "SaveAction").IsEnabled, "save options after root replacement");
            var saved = Settings.Load(home);
            await using var probe = new MonitorEngine(saved, home, startImmediately: false);
            check(saved.QuietSeconds == 451 && probe.Paused &&
                probe.Data.ReadFiles("saved", "").SingleOrDefault()?.Expected == Hash("trusted"),
                "applying ordinary settings after a same-path root replacement preserves the original paused catalog");
        }
        finally
        {
            await window.StopAsync();
            window.Close();
        }
    }

    static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    static void SetResult(Catalog catalog, string name, bool changed)
    {
        catalog.Touch(name, 0, false);
        var work = catalog.Next(false)!;
        if (work.Path != name)
            throw new InvalidOperationException("Unexpected fixture work item " + work.Path);
        catalog.Record(work, changed ? "changed" : "ok", "", Hash(changed ? name + "!" : name), 1);
    }

    static void ShowOffscreen(MainWindow window)
    {
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -30000;
        window.Top = -30000;
        window.Show();
        window.UpdateLayout();
    }

    static void SaveFolder(MainWindow window, string folder)
    {
        Get<TabItem>(window, "Nav3").IsSelected = true;
        Get<TextBox>(window, "RootBox").Text = folder;
        // This path runs the installed UI behavior, with only the fixture's settings file
        // writable. The separate rollback test exercises login changes in a volatile key.
        Get<CheckBox>(window, "LoginBox").IsChecked = Desktop.StartsAtLogin();
        Get<Button>(window, "SaveAction").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static void VerifyRollback(string workspace, Settings settings, Action<bool, string> check)
    {
        string keyPath = @"Software\DiskHashWatch-test-" + Guid.NewGuid().ToString("N");
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath, true, RegistryOptions.Volatile);
            const string entry = "DiskHashWatch";
            const string original = @"%LOCALAPPDATA%\Programs\DiskHashWatch\DiskHashWatch.exe --tray";
            key.SetValue(entry, original, RegistryValueKind.ExpandString);
            string blocked = Path.Combine(workspace, "ui-settings-blocked");
            File.WriteAllText(blocked, "a file where the settings directory should be");
            try
            {
                Desktop.SavePreferences(key, settings, blocked, false);
                throw new InvalidOperationException("Expected a settings write failure");
            }
            catch (IOException) { }
            check(key.GetValueKind(entry) == RegistryValueKind.ExpandString
                && Equals(key.GetValue(entry, null, RegistryValueOptions.DoNotExpandEnvironmentNames), original),
                "settings write failure restores the exact previous startup registration");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(keyPath, false);
        }
    }

    static T Get<T>(MainWindow window, string name) where T : FrameworkElement =>
        (T)window.FindName(name);

    static async Task Until(Func<bool> condition, string description)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(18))
                throw new TimeoutException(description);
            await Task.Delay(80);
        }
    }
}

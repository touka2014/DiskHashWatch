using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace DiskHashWatch;

public sealed class Desktop : Application
{
    readonly Forms.NotifyIcon tray = new();
    bool exiting;
    EventWaitHandle? activate;
    RegisteredWaitHandle? wait;
    MainWindow? window;
    TrayMenuWindow? trayMenu;

    static EventWaitHandle UpdateEvent(string kind, EventResetMode reset, SecurityIdentifier owner)
    {
        var acl = new EventWaitHandleSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new EventWaitHandleAccessRule(owner, EventWaitHandleRights.FullControl, AccessControlType.Allow));
        string name = $@"Local\DiskHashWatch-Update-{kind}-{owner.Value}-{Environment.ProcessId}";
        return EventWaitHandleAcl.Create(false, reset, name, out _, acl);
    }

    [STAThread]
    public static void Main(string[] args)
    {
        // Keep unsupported systems out of profile, login and single-instance handling.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10))
        {
            Environment.ExitCode = 1150; // ERROR_OLD_WIN_VERSION
            return;
        }
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User!;
        var key = owner.Value;
        const string updatePrefix = "--after-update=";
        string? expectedHome = args.FirstOrDefault(arg => arg.StartsWith(updatePrefix, StringComparison.Ordinal));
        if (expectedHome != null)
        {
            string home = Path.GetFullPath(Settings.Home).ToUpperInvariant();
            if (!Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(home)))
                .Equals(expectedHome[updatePrefix.Length..], StringComparison.OrdinalIgnoreCase))
            {
                Environment.ExitCode = 2;
                return;
            }
        }
        // All editions share these handles to prevent concurrent writers to a shared catalog.
        using var mutex = new Mutex(true, ProfilePaths.InstancePrefix + key, out bool first);
        const string prefix = ProfilePaths.ActivatePrefix;
        if (!first)
        {
            if (
                !args.Contains("--tray")
                && EventWaitHandle.TryOpenExisting(prefix + key, out var existing)
            )
            {
                using (existing)
                    existing.Set();
            }
            return;
        }
        var app = new Desktop { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.activate = new EventWaitHandle(false, EventResetMode.AutoReset, prefix + key);
        using var stop = UpdateEvent("Stop", EventResetMode.AutoReset, owner);
        using var ready = UpdateEvent("Ready", EventResetMode.ManualReset, owner);
        using var resume = expectedHome == null ? null : UpdateEvent("Continue", EventResetMode.AutoReset, owner);
        using var running = expectedHome == null ? null : UpdateEvent("Running", EventResetMode.ManualReset, owner);
        RegisteredWaitHandle? resumeWait = null;
        var stopWait = ThreadPool.RegisterWaitForSingleObject(stop,
            (_, _) => app.Dispatcher.BeginInvoke(async () => await app.ExitApp()), null, -1, true);
        try
        {
            app.Open(args.Contains("--tray"), startMonitoring: expectedHome == null);
            // Report readiness only after the configured monitor opened its database
            // and the UI dispatcher is serving messages on the interactive desktop.
            if (expectedHome != null)
            {
                if (Settings.Load(Settings.Home).Enabled && !app.window!.EnabledMonitor)
                    throw new IOException("The configured catalog could not be opened after the update.");
                app.tray.Visible = false;
                app.window!.IsEnabled = false;
                resumeWait = ThreadPool.RegisterWaitForSingleObject(resume!, (_, expired) =>
                    app.Dispatcher.BeginInvoke(async () =>
                    {
                        if (app.exiting) return;
                        if (expired) { Environment.ExitCode = 3; await app.ExitApp(); return; }
                        app.window.StartPreparedMonitoring();
                        app.window.IsEnabled = true;
                        app.tray.Visible = true;
                        running!.Set();
                    }), null, TimeSpan.FromMinutes(10), true);
            }
            app.Dispatcher.BeginInvoke(() => ready.Set(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            app.Run();
        }
        catch (Exception e)
        {
            Environment.ExitCode = 1;
            if (expectedHome == null) MessageBox.Show(
                CoreText.Display(e.Message),
                L.T("Tray.StartFailed"),
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
        }
        finally
        {
            resumeWait?.Unregister(null);
            stopWait.Unregister(null);
            app.wait?.Unregister(null);
            app.activate.Dispose();
            app.tray.Dispose();
        }
    }

    const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string StartupName = ProfilePaths.Product;

    public static bool StartsAtLogin()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(StartupName) is string;
    }

    public static void SetLogin(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
        ConfigureStartup(key, enabled, Environment.ProcessPath!);
    }

    internal static void SavePreferences(Settings settings, string stateHome, bool login)
    {
        if (StartsAtLogin() == login)
        {
            settings.Save(stateHome);
            return;
        }
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true);
        SavePreferences(key, settings, stateHome, login);
    }

    internal static void SavePreferences(RegistryKey key, Settings settings, string stateHome, bool login)
    {
        var previous = key.GetValue(StartupName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var kind = previous == null ? RegistryValueKind.None : key.GetValueKind(StartupName);
        try
        {
            ConfigureStartup(key, login, Environment.ProcessPath!);
            settings.Save(stateHome);
        }
        catch (Exception saveError)
        {
            try
            {
                if (previous == null) key.DeleteValue(StartupName, false);
                else key.SetValue(StartupName, previous, kind);
            }
            catch (Exception restoreError)
            {
                throw new AggregateException(saveError, restoreError);
            }
            throw;
        }
    }

    static void ConfigureStartup(RegistryKey key, bool enabled, string executable)
    {
        if (enabled)
            WriteStartupTarget(key, executable);
        else
            key.DeleteValue(StartupName, false);
    }

    static void WriteStartupTarget(RegistryKey key, string executable)
    {
        string command = $"\"{executable}\" --tray";
        if (!string.Equals(key.GetValue(StartupName) as string, command, StringComparison.OrdinalIgnoreCase))
            key.SetValue(StartupName, command, RegistryValueKind.String);
    }

    static void RefreshInstalledStartupTarget()
    {
        var executable = Environment.ProcessPath!;
        var programs = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs"
        );
        bool installed = executable.Equals(Path.Combine(programs, StartupName, StartupName + ".exe"),
            StringComparison.OrdinalIgnoreCase);
        if (!installed)
            return;
        try
        {
            using var readOnlyKey = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            if (readOnlyKey?.GetValue(StartupName) is not string)
                return;
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key != null && key.GetValue(StartupName) is string)
                WriteStartupTarget(key, executable);
        }
        catch (Exception e)
            when (e
                    is UnauthorizedAccessException
                        or System.Security.SecurityException
                        or IOException
            )
        {
            System.Diagnostics.Trace.TraceWarning(
                "Could not update the DiskHashWatch login command: " + e.Message
            );
        }
    }

    void Open(bool hidden, bool startMonitoring)
    {
        Theme.Initialize(Settings.Home);
        L.Initialize(Settings.Home);
        if (startMonitoring) RefreshInstalledStartupTarget();
        window = OpenSavedWindow(Settings.Home, startMonitoring);
        MainWindow = window;
        window.ListenForVolumeChanges();
        var uri = new Uri("pack://application:,,,/DiskHashWatch;component/DiskHashWatch.ico");
        using var iconStream = GetResourceStream(uri).Stream;
        using var original = new System.Drawing.Icon(
            iconStream,
            Forms.SystemInformation.SmallIconSize
        );
        tray.Icon = (System.Drawing.Icon)original.Clone();
        void TranslateTray() => tray.Text = L.T("Tray.Title");
        TranslateTray();
        L.Changed += TranslateTray;
        Exit += (_, _) => L.Changed -= TranslateTray;
        tray.MouseUp += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Right)
                ShowTrayMenu();
        };
        tray.Visible = true;
        tray.DoubleClick += (_, _) => ShowWindow();
        window.Alert += (s) =>
        {
            tray.BalloonTipTitle = L.T("Tray.Alert");
            tray.BalloonTipText = s;
            tray.ShowBalloonTip(6000);
        };
        tray.BalloonTipClicked += (_, _) => ShowWindow();
        window.Closing += (_, e) =>
        {
            if (exiting)
                return;
            e.Cancel = true;
            if (window.EnabledMonitor)
                window.Hide();
            else
                Dispatcher.BeginInvoke(async () => await ExitApp());
        };
        wait = ThreadPool.RegisterWaitForSingleObject(
            activate!,
            (_, _) => Dispatcher.BeginInvoke(ShowWindow),
            null,
            -1,
            false
        );
        if (!hidden || !window.EnabledMonitor)
            window.Show();
    }

    internal static MainWindow OpenSavedWindow(string stateHome, bool startMonitoring = true)
    {
        Settings settings;
        try
        {
            settings = Settings.Load(stateHome);
        }
        catch (Exception e)
        {
            var recovery = new MainWindow(new Settings(), stateHome, e.Message);
            recovery.RecordSettingsReadFailure(e);
            return recovery;
        }
        return new MainWindow(settings, stateHome, startMonitoring: startMonitoring);
    }

    void ShowTrayMenu()
    {
        if (window == null || exiting)
            return;
        trayMenu?.Dismiss();
        var menu = new TrayMenuWindow(window, ShowWindow, () => window.TogglePause(), ExitApp);
        menu.Closed += (_, _) =>
        {
            if (trayMenu == menu)
                trayMenu = null;
        };
        trayMenu = menu;
        menu.ShowAtCursor();
    }

    void ShowWindow()
    {
        trayMenu?.Dismiss();
        if (window == null)
            return;
        window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    internal async Task ExitApp()
    {
        if (exiting)
            return;
        exiting = true;
        trayMenu?.Dismiss();
        try
        {
            if (window != null)
                await window.StopAsync();
        }
        finally
        {
            tray.Visible = false;
            Shutdown();
        }
    }
}

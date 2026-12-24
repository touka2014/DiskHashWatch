using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using DiskHashWatch;

internal static class DiagnosticsMenuRegression
{
    public static void Inactive(MainWindow window, Action<bool, string> check)
    {
        var menu = (MenuItem)window.FindName("TraceFilesMenu");
        var footer = (Button)window.FindName("TraceStatusButton");
        check(!menu.IsCheckable && !menu.IsEnabled && footer.Visibility == Visibility.Collapsed
            && Equals(menu.ToolTip, L.T("UI.TraceNeedsMonitor")),
            "unavailable path tracing explains that a running monitor is required");
    }

    public static async Task Active(MainWindow window, Action<bool, string> check)
    {
        var menu = (MenuItem)window.FindName("TraceFilesMenu");
        var footer = (Button)window.FindName("TraceStatusButton");
        // The test uses the logger that the real worker and the real window share.
        // Read it here to distinguish changes to the UI from actual path collection.
        var logger = (RuntimeDiagnostics)typeof(MainWindow)
            .GetField("diagnostics", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

        check(!menu.IsCheckable && menu.IsEnabled && Equals(menu.Header, L.T("UI.TraceStart"))
            && Equals(menu.ToolTip, L.T("UI.TraceFilesHint")) && footer.Visibility == Visibility.Collapsed
            && !logger.Detailed, "help offers a named time-limited action with local path logging initially off");
        await Invoke(menu);
        var deadline = logger.DetailedUntil!.Value.ToLocalTime();
        bool ShowsDeadline() => Equals(footer.Content, L.T("View.TraceActive",
            deadline.ToString("HH:mm", CultureInfo.GetCultureInfo(L.Language))));
        check(logger.Detailed && Equals(menu.Header, L.T("UI.TraceStop")) && footer.IsVisible && ShowsDeadline(),
            "invoking the tools command starts logging and exposes a second stop control");

        string originalLanguage = L.Language;
        try
        {
            foreach (var code in new[] { "en", "ja" })
            {
                L.SetLanguage(code);
                check(logger.Detailed && Equals(menu.Header, L.T("UI.TraceStop"))
                    && Equals(menu.ToolTip, L.T("UI.TraceFilesHint")) && footer.IsVisible && ShowsDeadline(),
                    code + " updates the active diagnostic command without restarting logging");
            }
        }
        finally { L.SetLanguage(originalLanguage); }

        await Invoke(menu);
        check(!logger.Detailed && Equals(menu.Header, L.T("UI.TraceStart"))
            && footer.Visibility == Visibility.Collapsed, "the second tools invocation stops collection");
        await Invoke(menu);
        await Invoke(footer);
        check(!logger.Detailed && Equals(menu.Header, L.T("UI.TraceStart"))
            && footer.Visibility == Visibility.Collapsed, "the visible footer independently stops and resets the tools command");

        await Invoke(menu);
        // Expiry can fall between drawing a Stop command and dispatching its
        // click. Reproduce that interval synchronously on the UI thread.
        var help = (MenuItem)window.FindName("ToolsMenu");
        var bar = (Menu)ItemsControl.ItemsControlFromItemContainer(help);
        var panel = (Panel)window.Content;
        int originalSlot = bar.Items.IndexOf(help);
        help.IsSubmenuOpen = true;
        try
        {
            if (!help.IsSubmenuOpen)
            {
                // A top-level Menu dismisses its popup when the offscreen window cannot capture the mouse.
                // Host the same submenu independently for this expiry/dispatch interval.
                bar.Items.RemoveAt(originalSlot);
                panel.Children.Add(help);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                help.IsSubmenuOpen = true;
            }
            check(help.IsSubmenuOpen, "the tools submenu is open when path collection expires");
            logger.StopPathTrace();
            window.RefreshTraceControls();
            check(!logger.Detailed && footer.Visibility == Visibility.Collapsed && Equals(menu.Header, L.T("UI.TraceStop")),
                "an expired trace immediately clears its status while preserving the open menu's pending stop action");
            await Invoke(menu);
        }
        finally
        {
            help.IsSubmenuOpen = false;
            if (panel.Children.Contains(help))
            {
                panel.Children.Remove(help);
                bar.Items.Insert(originalSlot, help);
            }
        }
        check(!logger.Detailed && Equals(menu.Header, L.T("UI.TraceStart"))
            && footer.Visibility == Visibility.Collapsed, "a stop click delivered after collection ends cannot start it again");
    }

    static async Task Invoke(FrameworkElement control)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(control)!;
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }
}

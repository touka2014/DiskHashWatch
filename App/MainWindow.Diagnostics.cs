using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;

namespace DiskHashWatch;

public partial class MainWindow
{
    internal void RecordSettingsReadFailure(Exception error) => diagnostics.Error("settings.readError", error);

    bool traceMenuStops;
    (DateTimeOffset? Until, bool HasMonitor, bool Stop, bool Closing, string Language)? displayedTrace;

    void HelpOpened(object sender, RoutedEventArgs e)
    {
        traceMenuStops = diagnostics.Detailed;
        RefreshTraceControls();
    }

    internal void RefreshTraceControls()
    {
        var until = diagnostics.DetailedUntil;
        // A Stop command under the pointer must remain Stop if its timer fires
        // while the Tools menu is open. Refresh the action after dismissal.
        if (until.HasValue || !ToolsMenu.IsSubmenuOpen || !traceMenuStops)
            traceMenuStops = until.HasValue;
        var state = (until, engine != null, traceMenuStops, closing, L.Language);
        if (displayedTrace == state) return;
        displayedTrace = state;
        string action = L.T(traceMenuStops ? "UI.TraceStop" : "UI.TraceStart");
        string help = L.T(engine == null && !traceMenuStops ? "UI.TraceNeedsMonitor" : "UI.TraceFilesHint");
        TraceFilesMenu.Header = action;
        TraceFilesMenu.ToolTip = help;
        AutomationProperties.SetName(TraceFilesMenu, action);
        AutomationProperties.SetHelpText(TraceFilesMenu, help);
        TraceFilesMenu.IsEnabled = !closing && (traceMenuStops || engine != null);
        if (until is { } deadline)
            TraceStatusButton.Content = L.T("View.TraceActive", deadline.ToLocalTime().ToString("HH:mm", UiCulture));
        TraceStatusButton.Visibility = until.HasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    void TraceFilesClick(object sender, RoutedEventArgs e)
    {
        if (traceMenuStops)
        {
            StopTraceClick(sender, e);
            return;
        }
        if (!closing && engine != null) diagnostics.StartPathTrace();
        RefreshTraceControls();
    }

    void StopTraceClick(object sender, RoutedEventArgs e)
    {
        diagnostics.StopPathTrace();
        traceMenuStops = false;
        RefreshTraceControls();
    }

    void OpenDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        engine?.ReportHealth();
        try
        {
            DiagnosticsFolder.Open(diagnostics.Folder);
        }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            diagnostics.Error("diagnostics.openFolderError", error);
            Error(error.Message);
        }
    }
}

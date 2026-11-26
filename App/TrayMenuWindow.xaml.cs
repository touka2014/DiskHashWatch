using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;

namespace DiskHashWatch;

public partial class TrayMenuWindow : Window
{
    const double ShadowMargin = 10;

    [DllImport("user32")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    readonly Action onOpen;
    readonly Action onTogglePause;
    readonly Func<Task> onExit;
    bool dismissed;

    public TrayMenuWindow(MainWindow main, Action open, Action togglePause, Func<Task> exit)
    {
        onOpen = open;
        onTogglePause = togglePause;
        onExit = exit;
        InitializeComponent();

        StatusLabel.Text = main.TrayStatusText;
        StatusDot.SetResourceReference(
            Shape.FillProperty,
            main.TrayStatusHealthy ? "SystemFillColorSuccessBrush"
            : main.TrayStatusWarning ? "SystemFillColorCautionBrush"
            : "TextFillColorTertiaryBrush"
        );
        if (main.MonitoredRoot is { Length: > 0 } root)
        {
            ScopeLabel.Text = root;
            ScopeLabel.ToolTip = root;
            ScopeLabel.Visibility = Visibility.Visible;
        }

        OpenLabel.Text = L.T("Tray.Open");
        PauseButton.IsEnabled = main.EnabledMonitor;
        PauseIcon.Text = main.IsPaused ? "\uE768" : "\uE769";
        PauseLabel.Text = main.IsPaused ? L.T("View.ResumeTasks") : L.T("UI.PauseBackground");
        ExitLabel.Text = L.T("Tray.Exit");
    }

    public void ShowAtCursor()
    {
        var cursor = Forms.Control.MousePosition;
        var area = Forms.Screen.FromPoint(cursor).WorkingArea;

        // Show off-screen invisibly first so WPF resolves actual per-monitor DPI and measured layout size.
        Opacity = 0;
        Left = -10000;
        Top = -10000;
        Show();
        UpdateLayout();

        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        double cx = cursor.X / scaleX;
        double cy = cursor.Y / scaleY;
        double workLeft = area.Left / scaleX;
        double workTop = area.Top / scaleY;
        double workRight = area.Right / scaleX;
        double workBottom = area.Bottom / scaleY;

        double w = ActualWidth;
        double h = ActualHeight;

        // Align visible card corner near cursor, opening upward above bottom taskbar when possible.
        double x = cx - ShadowMargin;
        if (x + w - ShadowMargin > workRight)
            x = cx - w + ShadowMargin;
        x = Math.Clamp(x, workLeft - ShadowMargin, Math.Max(workLeft - ShadowMargin, workRight - w + ShadowMargin));

        double y = cy - h + ShadowMargin;
        if (y + ShadowMargin < workTop)
            y = cy - ShadowMargin;
        y = Math.Clamp(y, workTop - ShadowMargin, Math.Max(workTop - ShadowMargin, workBottom - h + ShadowMargin));

        Left = x;
        Top = y;
        Opacity = 1;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
            SetForegroundWindow(hwnd);
        Activate();
        Deactivated += (_, _) => Dismiss();
    }

    public void Dismiss()
    {
        if (dismissed)
            return;
        dismissed = true;
        try
        {
            Close();
        }
        catch (InvalidOperationException)
        {
            // Window may already be closing during shutdown.
        }
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
        }
    }

    void OpenClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        onOpen();
    }

    void PauseClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        onTogglePause();
    }

    async void ExitClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        await onExit();
    }
}

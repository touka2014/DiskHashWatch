using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DiskHashWatch;

public partial class MainWindow
{
    readonly Dictionary<string, Button> driveButtons = new(StringComparer.OrdinalIgnoreCase);
    List<LocalVolume> volumes = [];
    string? volumeError;
    bool inventoryLoaded;
    bool loadingVolumes;
    bool volumeDetailMode;

    async Task RefreshVolumes()
    {
        if (loadingVolumes || closing)
            return;
        loadingVolumes = true;
        try
        {
            var list = await Task.Run(LocalVolume.Enumerate);
            if (closing)
                return;
            var prior = (VolumeTable.SelectedItem as LocalVolume)?.Root;
            var preferred = prior ?? Path.GetPathRoot(settings.Root);
            volumes = list;
            VolumeTable.ItemsSource = list;
            VolumeTable.SelectedItem = list.FirstOrDefault(v =>
                string.Equals(v.Root, preferred, StringComparison.OrdinalIgnoreCase)
            ) ?? list.FirstOrDefault(v => v.CanMonitor) ?? list.FirstOrDefault();
            volumeError = null;
            inventoryLoaded = true;
            UpdateVolumeMessage();
            ShowEmpty(VolumeEmpty, list.Count == 0);
            BuildTree();
            UpdateVolume();
        }
        catch (Exception ex)
        {
            volumeError = ex.Message;
            UpdateVolumeMessage();
            ShowEmpty(VolumeEmpty, true);
            BuildTree();
        }
        finally
        {
            loadingVolumes = false;
        }
    }

    void UpdateVolumeMessage()
    {
        if (volumeError != null)
            VolumeEmpty.Text = CoreText.Display(volumeError);
        else if (inventoryLoaded)
            VolumeEmpty.Text = L.T("View.NoVolumes");
    }

    void SetVolumeMode(bool detail)
    {
        volumeDetailMode = detail;
        VolumeOverviewPanel.Visibility = detail ? Visibility.Collapsed : Visibility.Visible;
        VolumeDetailPanel.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        SelectTreePage();
    }

    void BuildTree()
    {
        SidebarDisksLabel.Text = L.T("View.Machine");
        SidebarVolumesPanel.Children.Clear();
        driveButtons.Clear();

        var symbolFont = (FontFamily)FindResource("SymbolFont");
        var navStyle = (Style)FindResource("SidebarNavButton");

        foreach (var v in volumes)
        {
            bool monitored = IsVolumeMonitored(v);

            var row = new DockPanel { LastChildFill = true };

            // Right metadata: green dot (when monitored) + filesystem format + capacity usage %
            var meta = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            };
            if (monitored)
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = settings.Root,
                };
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SystemFillColorSuccessBrush");
                meta.Children.Add(dot);
            }
            if (!string.IsNullOrEmpty(v.Format) && v.Format != "—")
            {
                var fs = new TextBlock
                {
                    Text = v.Format,
                    FontSize = 10.5,
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                fs.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorTertiaryBrush");
                meta.Children.Add(fs);
            }
            if (v.Total > 0)
            {
                var pct = new TextBlock
                {
                    Text = v.Ratio,
                    FontSize = 11,
                    MinWidth = 30,
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                pct.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                meta.Children.Add(pct);
            }
            DockPanel.SetDock(meta, Dock.Right);
            row.Children.Add(meta);

            // Left: distinct SSD / HDD / USB glyph + drive letter & label
            var icon = new TextBlock
            {
                Text = v.DriveGlyph,
                FontFamily = symbolFont,
                FontSize = 13,
                Width = 16,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0),
            };
            icon.SetResourceReference(
                TextBlock.ForegroundProperty,
                v.IsSsd ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"
            );
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);

            string title = v.Letter + "  " + (string.IsNullOrEmpty(v.Label) ? L.T("View.LocalVolume") : v.Label);
            row.Children.Add(new TextBlock
            {
                Text = title,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            var button = new Button
            {
                Style = navStyle,
                Content = row,
                ToolTip = string.Join("  ·  ", new[]
                {
                    v.Letter + (string.IsNullOrEmpty(v.Label) ? "" : " " + v.Label),
                    v.MediaAndBus,
                    v.Format,
                    v.Total > 0 ? $"{v.Ratio} ({v.FreeText} / {v.TotalText})" : "",
                    v.Model,
                    monitored ? settings.Root : ""
                }.Where(s => s.Length > 0)),
            };
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            var captured = v;
            button.Click += (_, _) =>
            {
                VolumeTable.SelectedItem = captured;
                SetVolumeMode(detail: true);
                Tab(4);
                UpdateVolume();
            };
            driveButtons[v.Root] = button;
            SidebarVolumesPanel.Children.Add(button);
        }

        UpdateVolumesSummary();
        SelectTreePage();
    }

    bool IsVolumeMonitored(LocalVolume? v) =>
        v != null
        && settings.Enabled
        && !string.IsNullOrEmpty(v.GuidPath)
        && settings.Volume.Equals(v.GuidPath, StringComparison.OrdinalIgnoreCase);

    void UpdateVolumesSummary()
    {
        VolumesHintText.Text = L.T("View.VolumesHint");
        if (volumes.Count == 0)
        {
            VolumesSummaryText.Text = "";
            return;
        }
        int ssd = volumes.Count(v => v.IsSsd);
        int hdd = volumes.Count(v => v.IsHdd);
        var parts = new List<string> { L.T("View.VolumesCount", volumes.Count) };
        if (ssd > 0) parts.Add($"{ssd} SSD");
        if (hdd > 0) parts.Add($"{hdd} HDD");
        VolumesSummaryText.Text = string.Join("  ·  ", parts);
    }

    void SideNavClick(object sender, RoutedEventArgs e)
    {
        if (sender == SideNav0) Tab(0);
        else if (sender == SideNav1) Tab(1);
        else if (sender == SideNav2) Tab(2);
        else if (sender == SideNav3) Tab(3);
    }

    void SideAllVolumesClick(object sender, RoutedEventArgs e)
    {
        SetVolumeMode(detail: false);
        Tab(4);
    }

    void VolumeTableDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VolumeTable.SelectedItem is LocalVolume)
        {
            SetVolumeMode(detail: true);
            UpdateVolume();
        }
    }

    void DetailViewFilesClick(object sender, RoutedEventArgs e) => Tab(0);

    void DetailViewIssuesClick(object sender, RoutedEventArgs e) => Tab(1);

    void DetailOpenSettingsClick(object sender, RoutedEventArgs e) => Tab(3);

    void OpenVolumeInExplorerClick(object sender, RoutedEventArgs e)
    {
        if (VolumeTable.SelectedItem is not LocalVolume v)
            return;
        string target = IsVolumeMonitored(v) && Directory.Exists(settings.Root) ? settings.Root : v.Root;
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Error(ex.Message);
        }
    }

    void SelectTreePage()
    {
        SideNav0.Tag = page == 0 ? "Active" : null;
        SideNav1.Tag = page == 1 ? "Active" : null;
        SideNav2.Tag = page == 2 ? "Active" : null;
        SideNav3.Tag = page == 3 ? "Active" : null;
        SideAllVolumes.FontWeight = page == 4 && !volumeDetailMode ? FontWeights.SemiBold : FontWeights.Normal;
        string? selectedRoot = page == 4 && volumeDetailMode && VolumeTable.SelectedItem is LocalVolume v ? v.Root : null;
        foreach (var pair in driveButtons)
            pair.Value.Tag = selectedRoot != null
                && pair.Key.Equals(selectedRoot, StringComparison.OrdinalIgnoreCase)
                ? "Active" : null;
    }

    void VolumeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || switchingLanguage)
            return;
        UpdateVolume();
        if (page == 4)
            SelectTreePage();
    }

    void UpdateVolume()
    {
        UpdateVolumesSummary();
        var v = VolumeTable.SelectedItem as LocalVolume;
        bool active = IsVolumeMonitored(v);
        bool canMonitor = v?.CanMonitor == true;

        MonitorVolumeAction.IsEnabled = canMonitor;
        DetailMonitorAction.IsEnabled = canMonitor;
        VolCardMonitorAction.IsEnabled = canMonitor;
        DetailMonitorAction.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        DetailViewFilesAction.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        OpenVolumeExplorerAction.IsEnabled = v != null && v.Error == null;

        string label = v == null ? "—" : (v.Label.Length > 0 ? v.Label : L.T("View.LocalVolume"));
        VolumeDetailTitle.Text = v == null ? L.T("UI.LocalVolumes") : $"{v.Letter}  {label}";
        VolumeHeading.Text = L.T("UI.VolumeProperties") + (v == null ? "" : "  ·  " + v.Letter);

        VolHeroIcon.Text = v?.DriveGlyph ?? "\uEDA2";
        VolHeroIcon.SetResourceReference(
            TextBlock.ForegroundProperty,
            v?.IsSsd == true ? "AccentTextFillColorPrimaryBrush" : "TextFillColorPrimaryBrush"
        );
        MapLetter.Text = v?.Letter ?? "—";
        VolHeroLabel.Text = v == null ? "" : label;
        VolHeroModel.Text = v?.DeviceDescription ?? "";
        VolHeroModel.Visibility = string.IsNullOrEmpty(VolHeroModel.Text) ? Visibility.Collapsed : Visibility.Visible;

        if (v != null && v.MediaKind.Length > 0)
        {
            VolMediaBadgeText.Text = v.MediaKind;
            VolMediaBadge.SetResourceReference(
                Border.BackgroundProperty,
                v.IsSsd ? "SystemFillColorAttentionBackgroundBrush"
                : v.IsHdd ? "SystemFillColorCautionBackgroundBrush"
                : "SystemFillColorNeutralBackgroundBrush"
            );
            VolMediaBadgeText.SetResourceReference(
                TextBlock.ForegroundProperty,
                v.IsSsd ? "AccentTextFillColorPrimaryBrush"
                : v.IsHdd ? "SystemFillColorCautionBrush"
                : "TextFillColorSecondaryBrush"
            );
            VolMediaBadge.Visibility = Visibility.Visible;
        }
        else
        {
            VolMediaBadge.Visibility = Visibility.Collapsed;
        }

        string busDisplay = v == null ? "" : CoreText.Display(v.Bus);
        VolBusBadgeText.Text = busDisplay;
        VolBusBadge.Visibility = busDisplay.Length > 0 && !busDisplay.Equals(v?.MediaKind, StringComparison.OrdinalIgnoreCase)
            ? Visibility.Visible : Visibility.Collapsed;

        VolFsBadgeText.Text = v?.Format ?? "";
        VolFsBadge.Visibility = v != null && v.Format.Length > 0 && v.Format != "—" ? Visibility.Visible : Visibility.Collapsed;

        VolActiveBadgeText.Text = L.T("View.MonitoringActive");
        VolActiveBadge.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        MapLegend.Text =
            v == null ? "—"
            : v.Error != null ? CoreText.Display(v.Error)
            : L.T("View.Usage", Paths.Size(v.Total - v.Free), v.FreeText, v.TotalText);
        MapRatioText.Text = v?.Ratio ?? "";
        MapFill.Value = v?.UsedPercent ?? 0;

        TextValue(VolDisk, v?.DeviceDescription);
        TextValue(VolMediaDetail, v?.MediaAndBus);
        TextValue(VolLabel, v == null ? null : $"{v.Letter}   {label}   ·   {v.Format}");
        TextValue(
            VolTracking,
            v == null ? null
            : !v.CanMonitor ? L.T("View.TrackingUnsupported")
            : v.Format.Equals("NTFS", StringComparison.OrdinalIgnoreCase) || v.Format.Equals("ReFS", StringComparison.OrdinalIgnoreCase)
                ? L.T("View.TrackingNtfs")
                : L.T("View.TrackingPortable")
        );
        TextValue(VolId, v?.GuidPath);
        TextValue(VolScope, active ? settings.Root : L.T("View.NoFolder"));

        UpdateVolumeMonitorCard(v, active);

        if (page == 4)
            SetContext();
    }

    void UpdateVolumeMonitorCard(LocalVolume? v, bool active)
    {
        if (active && engine != null)
        {
            VolMonitorActivePanel.Visibility = Visibility.Visible;
            VolMonitorInactivePanel.Visibility = Visibility.Collapsed;
            VolMonitorStage.Text = TrayStatusText;
            VolMonitorDot.SetResourceReference(
                System.Windows.Shapes.Shape.FillProperty,
                TrayStatusHealthy ? "SystemFillColorSuccessBrush"
                : TrayStatusWarning ? "SystemFillColorCautionBrush"
                : "TextFillColorTertiaryBrush"
            );
            VolMonitorSummary.Text = summary == null
                ? L.T("View.Waiting")
                : L.T("View.VolumeIndexedSummary", summary.Files, Paths.Size(summary.Bytes), summary.Faults);
            VolMonitorSchedule.Text = ScheduleLabel.Text;
            VolMonitorIssuesBtn.Visibility = summary?.Faults > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            VolMonitorActivePanel.Visibility = Visibility.Collapsed;
            VolMonitorInactivePanel.Visibility = Visibility.Visible;
            VolMonitorInactiveText.Text = L.T("View.MonitoringInactive");
            VolMonitorGuidance.Text = v == null ? ""
                : !v.CanMonitor ? L.T("View.TrackingUnsupported")
                : v.IsHdd ? L.T("View.HddGuidance")
                : L.T("View.SsdGuidance");
            VolCardMonitorAction.Visibility = v?.CanMonitor == true ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    void SetContext()
    {
        string scope = settings.Enabled ? settings.Root : L.T("View.Disconnected");
        SidebarDbLabel.Text = L.T("UI.Database") + " · " + scope;
        SidebarDbLabel.ToolTip = scope;
    }

    void UseVolume(object sender, RoutedEventArgs e)
    {
        if (VolumeTable.SelectedItem is not LocalVolume { CanMonitor: true } v)
            return;
        Tab(3);
        RootBox.Text =
            settings.Volume.Equals(v.GuidPath, StringComparison.OrdinalIgnoreCase)
                ? settings.Root
                : v.Root;
        RootBox.Focus();
        RootBox.CaretIndex = RootBox.Text.Length;
    }
}

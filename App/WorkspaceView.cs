using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace DiskHashWatch;

public partial class MainWindow
{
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
        SetContext();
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
        if (sender == SideHome) Tab(5);
        else if (sender == SideNav0) Tab(0);
        else if (sender == SideNav1) Tab(1);
        else if (sender == SideChanges) Tab(1, changes: true);
        else if (sender == SideNav2) Tab(2);
        else if (sender == SideNav3) Tab(3);
    }

    void SideAllVolumesClick(object sender, RoutedEventArgs e)
    {
        bool returning = page == 4 && volumeDetailMode;
        SetVolumeMode(detail: false);
        Tab(4);
        if (returning) VolumeTable.Focus();
    }

    void VolumeTableDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin &&
            ItemsControl.ContainerFromElement(VolumeTable, origin) is DataGridRow)
            OpenVolumeDetails();
    }

    void VolumeKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        OpenVolumeDetails();
    }

    void OpenVolumeDetails()
    {
        if (VolumeTable.SelectedItem is not LocalVolume) return;
        SetVolumeMode(detail: true);
        UpdateVolume();
        BackToVolumes.Focus();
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
        SideNav1.Tag = page == 1 && !changePage ? "Active" : null;
        SideChanges.Tag = page == 1 && changePage ? "Active" : null;
        SideNav2.Tag = page == 2 ? "Active" : null;
        SideNav3.Tag = page == 3 ? "Active" : null;
        SideHome.Tag = page == 5 ? "Active" : null;
        ScopeButton.Tag = page == 4 ? "Active" : null;
        FindMenu.IsEnabled = page is 0 or 1;
        DetailsMenu.IsEnabled = ActiveTable is { HasItems: true };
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
        var volume = volumes.FirstOrDefault(IsVolumeMonitored);
        string leaf = Path.GetFileName(scope.TrimEnd(Path.DirectorySeparatorChar));
        SidebarDbLabel.Text = volume != null && volume.Root.Equals(scope, StringComparison.OrdinalIgnoreCase)
            ? $"{volume.Label} ({volume.Letter})" : leaf.Length == 0 ? scope : leaf;
        DiskCaption.Text = volume == null ? L.T("Shell.Active") : volume.Format + "  ·  " + Paths.Size(volume.Total);
        ScopeButton.ToolTip = scope;
        SidebarDbLabel.ToolTip = scope;
    }

    void UseVolume(object sender, RoutedEventArgs e)
    {
        if (VolumeTable.SelectedItem is not LocalVolume { CanMonitor: true } v)
            return;
        SelectSection("scope");
        RootBox.Text =
            settings.Volume.Equals(v.GuidPath, StringComparison.OrdinalIgnoreCase)
                ? settings.Root
                : v.Root;
        RootBox.Focus();
        RootBox.CaretIndex = RootBox.Text.Length;
    }
}

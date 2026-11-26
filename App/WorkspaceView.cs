using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DiskHashWatch;

public partial class MainWindow
{
    readonly Dictionary<string, Button> driveButtons = new(StringComparer.OrdinalIgnoreCase);
    List<LocalVolume> volumes = [];
    string? volumeError;
    bool inventoryLoaded;
    bool loadingVolumes;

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

    void BuildTree()
    {
        SidebarDisksLabel.Text = L.T("View.Machine");
        SidebarVolumesPanel.Children.Clear();
        driveButtons.Clear();

        var symbolFont = (FontFamily)FindResource("SymbolFont");
        var navStyle = (Style)FindResource("SidebarNavButton");

        foreach (var v in volumes)
        {
            bool monitored = settings.Enabled
                && !string.IsNullOrEmpty(v.GuidPath)
                && settings.Volume.Equals(v.GuidPath, StringComparison.OrdinalIgnoreCase);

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

            // Left: drive glyph + drive letter & label
            var icon = new TextBlock
            {
                Text = "\uEDA2",
                FontFamily = symbolFont,
                FontSize = 13,
                Width = 16,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0),
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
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
                    v.Format,
                    v.Total > 0 ? $"{v.Ratio} ({v.FreeText} / {v.TotalText})" : "",
                    v.DeviceDescription,
                    monitored ? settings.Root : ""
                }.Where(s => s.Length > 0)),
            };
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            var captured = v;
            button.Click += (_, _) =>
            {
                VolumeTable.SelectedItem = captured;
                Tab(4);
                VolumeTable.ScrollIntoView(captured);
            };
            driveButtons[v.Root] = button;
            SidebarVolumesPanel.Children.Add(button);
        }

        SelectTreePage();
    }

    void SideNavClick(object sender, RoutedEventArgs e)
    {
        if (sender == SideNav0) Tab(0);
        else if (sender == SideNav1) Tab(1);
        else if (sender == SideNav2) Tab(2);
        else if (sender == SideNav3) Tab(3);
    }

    void SideAllVolumesClick(object sender, RoutedEventArgs e) => Tab(4);

    void SelectTreePage()
    {
        SideNav0.Tag = page == 0 ? "Active" : null;
        SideNav1.Tag = page == 1 ? "Active" : null;
        SideNav2.Tag = page == 2 ? "Active" : null;
        SideNav3.Tag = page == 3 ? "Active" : null;
        string? selectedRoot = page == 4 && VolumeTable.SelectedItem is LocalVolume v ? v.Root : null;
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
        var v = VolumeTable.SelectedItem as LocalVolume;
        MonitorVolumeAction.IsEnabled = v?.CanMonitor == true;
        VolumeHeading.Text = L.T("UI.VolumeProperties") + (v == null ? "" : "  ·  " + v.Letter);
        TextValue(
            VolLabel,
            v == null
                ? null
                : $"{v.Letter}   {(v.Label.Length > 0 ? v.Label : L.T("View.LocalVolume"))}   ·   {v.Format}"
        );
        TextValue(VolDisk, v?.DeviceDescription);
        MapLetter.Text = v?.Letter ?? "—";
        MapLegend.Text =
            v == null ? "—"
            : v.Error != null ? CoreText.Display(v.Error)
            : L.T("View.Usage", Paths.Size(v.Total - v.Free), v.FreeText, v.TotalText);
        MapFill.Value = v?.UsedPercent ?? 0;
        TextValue(VolId, v?.GuidPath);
        var active =
            v != null
            && settings.Enabled
            && settings.Volume.Equals(v.GuidPath, StringComparison.OrdinalIgnoreCase);
        TextValue(VolScope, active ? settings.Root : L.T("View.NoFolder"));
        if (page == 4)
            SetContext();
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
            (
                settings.Enabled
                && settings.Volume.Equals(v.GuidPath, StringComparison.OrdinalIgnoreCase)
            )
                ? settings.Root
                : v.Root;
        RootBox.Focus();
        RootBox.SelectAll();
    }
}

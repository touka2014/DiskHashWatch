using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DiskHashWatch;

public partial class MainWindow
{
    readonly Dictionary<int, TreeViewItem> pageNodes = new();
    readonly Dictionary<string, TreeViewItem> driveNodes = new(StringComparer.OrdinalIgnoreCase);
    List<LocalVolume> volumes = [];
    string? volumeError;
    bool inventoryLoaded;
    bool syncingTree,
        loadingVolumes;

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

    TreeViewItem Node(string icon, string text, object tag, bool expanded = false)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(
            new Image
            {
                Source = (ImageSource)FindResource("Icon" + icon),
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 5, 0),
            }
        );
        line.Children.Add(
            new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }
        );
        var item = new TreeViewItem
        {
            Header = line,
            Tag = tag,
            IsExpanded = expanded,
            ToolTip = text,
        };
        System.Windows.Automation.AutomationProperties.SetName(item, text);
        return item;
    }

    void BuildTree()
    {
        syncingTree = true;
        try
        {
            var oldRoots = ResourceTree.Items.OfType<TreeViewItem>().ToList();
            var priorMachine = oldRoots.FirstOrDefault(n => Equals(n.Tag, "machine"));
            var priorDatabase = oldRoots.FirstOrDefault(n => Equals(n.Tag, "database"));
            var collapsedDisks = priorMachine
                ?.Items.OfType<TreeViewItem>()
                .Where(n => !n.IsExpanded && n.Tag is LocalVolume)
                .Select(n => ((LocalVolume)n.Tag).DiskNumber)
                .ToHashSet();
            ResourceTree.Items.Clear();
            pageNodes.Clear();
            driveNodes.Clear();
            var local = Node(
                "PC",
                L.T("View.Machine"),
                "machine",
                priorMachine?.IsExpanded ?? true
            );
            ResourceTree.Items.Add(local);
            foreach (
                var g in volumes.GroupBy(v => v.DiskNumber).OrderBy(g => g.Key ?? int.MaxValue)
            )
            {
                var drive = g.First();
                var physical = Node(
                    "Disk",
                    g.Key.HasValue
                        ? $"{drive.Disk}   {CoreText.Display(drive.Bus)}".TrimEnd()
                        : L.T("View.OtherDevices"),
                    drive,
                    collapsedDisks?.Contains(g.Key) != true
                );
                physical.ToolTip = drive.DeviceDescription;
                local.Items.Add(physical);
                foreach (var v in g)
                {
                    var n = Node(
                        "Drive",
                        v.Letter
                            + "  "
                            + (string.IsNullOrEmpty(v.Label) ? L.T("View.LocalVolume") : v.Label),
                        v
                    );
                    n.ToolTip = $"{v.Letter}   {v.Format}   {v.TotalText}";
                    driveNodes[v.Root] = n;
                    physical.Items.Add(n);
                }
            }
            var db = Node("Db", L.T("UI.Database"), "database", priorDatabase?.IsExpanded ?? true);
            ResourceTree.Items.Add(db);
            foreach (
                var (index, icon, text) in new[]
                {
                    (0, "List", L.T("UI.Files")),
                    (1, "Alert", L.T("UI.Issues")),
                    (2, "Clock", L.T("UI.History")),
                }
            )
            {
                var n = Node(icon, text, index);
                db.Items.Add(n);
                pageNodes[index] = n;
            }
            var options = Node("Settings", L.T("UI.Settings"), 3);
            pageNodes[3] = options;
            ResourceTree.Items.Add(options);
        }
        finally
        {
            syncingTree = false;
        }
        SelectTreePage();
    }

    void SelectTreePage()
    {
        if (syncingTree)
            return;
        TreeViewItem? target =
            page == 4 && VolumeTable.SelectedItem is LocalVolume v
                ? driveNodes.GetValueOrDefault(v.Root)
                : pageNodes.GetValueOrDefault(page);
        if (target == null || target.IsSelected)
            return;
        syncingTree = true;
        try
        {
            target.IsSelected = true;
        }
        finally
        {
            syncingTree = false;
        }
    }

    void TreeSelection(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!ready || syncingTree || e.NewValue is not TreeViewItem n)
            return;
        if (n.Tag is LocalVolume v)
        {
            VolumeTable.SelectedItem = v;
            Tab(4);
            VolumeTable.ScrollIntoView(v);
        }
        else if (n.Tag is int p)
            Tab(p);
        else if (n.Tag as string == "database")
            Tab(0);
        else
            Tab(4);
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
        VolumeHeading.Text = L.T("UI.VolumeProperties") + (v == null ? "" : "    " + v.Letter);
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
        ContextName.Text = page switch
        {
            4 => L.T("UI.LocalVolumes"),
            3 => L.T("UI.Settings"),
            _ => L.T("UI.Database")
                + (
                    settings.Enabled
                        ? "    /    " + settings.Root
                        : "    /    " + L.T("View.Disconnected")
                ),
        };
        ContextIcon.Source = (ImageSource)FindResource(
            page == 4 ? "IconPC"
            : page == 3 ? "IconSettings"
            : "IconDb"
        );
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

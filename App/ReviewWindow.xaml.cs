using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace DiskHashWatch;

public partial class ReviewWindow : Window
{
    sealed class Entry : INotifyPropertyChanged
    {
        public Finding File { get; }
        public string Name { get; }
        public string Summary { get; }
        public string Detail { get; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public bool Included
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(Included)));
            }
        } = true;

        public Entry(Finding file, ChangeFacts facts, bool showFolders)
        {
            File = file;
            Name = showFolders ? file.Path : Path.GetFileName(file.Path);
            var clues = new List<string>();
            string extra = "";
            if (facts.Appended > 0)
            {
                clues.Add(L.T("Changes.Append", facts.Appended));
                extra = L.T("Changes.Prefix");
            }
            if (facts.Added != null)
            {
                clues.Add(L.T(facts.Shape == "keys" ? "Changes.Keys" : "Changes.List", facts.Added, facts.Removed));
                extra += " " + L.T("Changes.Scope");
            }
            else if (file.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                extra += " " + L.T("Changes.NoProfile");
            if (facts.WriteReason != 0)
                clues.Add(L.T(facts.WriteReason switch { 1 => "Changes.Overwrite", 4 => "Changes.Truncate", _ => "Changes.Both" })
                    + "  " + Paths.Time(facts.WriteTime));
            if (facts.SameRounds >= 2)
                clues.Add(L.T("Changes.Streak", facts.SameRounds == 20 ? "20+" : facts.SameRounds.ToString()));
            if (facts.Appended == 0 && facts.SizeDelta != null)
                clues.Add(L.T("Changes.Delta", facts.SizeDelta));
            if (clues.Count == 0) clues.Add(L.T("Changes.Unknown"));
            Summary = clues[0];
            Detail = string.Join("   ·   ", clues);
            if (extra.Length != 0) Detail += "   ·   " + extra.Trim();
        }
    }

    internal static string Explain(Finding row, ChangeFacts facts) => new Entry(row, facts, false).Detail;

    readonly Entry[] entries = [];
    bool selecting;
    int count;
    internal Finding[] Selected => entries.Where(e => e.Included).Select(e => e.File).ToArray();

    internal ReviewWindow(Window owner, string heading, string body, bool question = true, IEnumerable<string>? paths = null)
    {
        InitializeComponent();
        Owner = owner;
        Title = heading + " — DiskHashWatch";
        Heading.Text = heading;
        Description.Text = body;
        MinWidth = 390;
        Width = paths == null ? 512 : 676;
        MinHeight = paths == null ? 0 : 300;
        if (paths != null)
        {
            Height = 420;
            PathsList.ItemsSource = paths.ToArray();
            PathsList.Visibility = Visibility.Visible;
        }
        else SizeToContent = SizeToContent.Height;
        if (!question)
        {
            Commit.Visibility = Visibility.Collapsed;
            Dismiss.Content = L.T("Changes.OK");
        }
        Loaded += (_, _) => Dismiss.Focus();
    }

    internal ReviewWindow(Window owner, Finding[] rows, IReadOnlyDictionary<string, ChangeFacts> evidence)
        : this(owner, L.T("Changes.Title"), L.T("Changes.Help"))
    {
        SizeToContent = SizeToContent.Manual;
        Width = Math.Min(808, SystemParameters.WorkArea.Width);
        Height = Math.Min(SystemParameters.WorkArea.Height, 420 + 39 * Math.Min(7, rows.Length));
        MinHeight = Math.Min(510, Height);
        MinWidth = Math.Min(560, Width);
        Analysis.Visibility = Visibility.Visible;
        var names = rows.GroupBy(x => Path.GetFileName(x.Path), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        entries = rows.Select(row => new Entry(row, evidence[row.Path], names.Contains(Path.GetFileName(row.Path)))).ToArray();
        foreach (var entry in entries) entry.PropertyChanged += SelectionUpdated;
        FileList.ItemsSource = entries;
        FileList.SelectedIndex = 0;
        count = entries.Length;
        RefreshActions();
    }

    void Inspect(object sender, SelectionChangedEventArgs args)
    {
        if (FileList.SelectedItem is not Entry entry) return;
        FilePath.Text = entry.File.Path;
        Explanation.Text = entry.Detail;
        Baseline.Text = entry.File.Expected;
        Measured.Text = entry.File.Actual;
    }

    void ToggleAllClick(object sender, RoutedEventArgs e)
    {
        bool include = count != entries.Length;
        selecting = true;
        try { foreach (var item in entries) item.Included = include; }
        finally { selecting = false; }
        RefreshActions();
    }

    void SelectionUpdated(object? sender, PropertyChangedEventArgs e)
    {
        count += ((Entry)sender!).Included ? 1 : -1;
        if (!selecting) RefreshActions();
    }

    void RefreshActions()
    {
        ToggleAll.IsChecked = count == 0 ? false : count == entries.Length ? true : null;
        SelectionCount.Text = L.T("Changes.Count", count, entries.Length);
        Commit.Content = L.T("Changes.Apply", count);
        Commit.IsEnabled = count > 0;
    }

    void Confirm(object sender, RoutedEventArgs e)
    {
        if (Commit.IsEnabled) DialogResult = true;
    }
}

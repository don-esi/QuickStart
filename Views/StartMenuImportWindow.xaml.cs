using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using QuickStart.Models;
using QuickStart.Services;

namespace QuickStart.Views;

/// <summary>Lets the user pick Start menu apps to add to QuickStart.</summary>
public partial class StartMenuImportWindow : Window
{
    private readonly MenuController _controller;
    private List<Row> _rows = [];
    private ICollectionView? _view;

    /// <summary>How many apps were added (0 if cancelled).</summary>
    public int ImportedCount { get; private set; }

    public StartMenuImportWindow(MenuController controller, string? defaultFolderId = null)
    {
        _controller = controller;
        InitializeComponent();
        Icon = IconService.GetAppWindowIcon();

        var destinations = new List<Destination> { new(null, "Pinned") };
        destinations.AddRange(controller.Config.Folders.Select(f => new Destination(f.Id, f.Name)));
        DestinationBox.ItemsSource = destinations;
        DestinationBox.SelectedItem = destinations.FirstOrDefault(d => d.FolderId == defaultFolderId) ?? destinations[0];

        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        IReadOnlyList<StartMenuApp> apps;
        try
        {
            apps = await Task.Run(StartMenuScanner.Scan);
        }
        catch (Exception ex)
        {
            AppLog.Error("Start menu scan failed", ex);
            LoadingText.Text = $"Couldn't read the Start menu: {ex.Message}";
            return;
        }

        var existing = _controller.ExistingPaths();
        _rows = apps.Select(a => new Row(a, existing.Contains(a.Entry.Path) || existing.Contains(a.ShortcutPath))).ToList();
        foreach (var row in _rows)
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Row.IsChecked))
                    UpdateCount();
            };

        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = o => o is Row r && Matches(r, FilterBox.Text);
        AppList.ItemsSource = _view;

        LoadingText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_rows.Count == 0)
            LoadingText.Text = "No Start menu shortcuts found.";
        UpdateCount();
        FilterBox.Focus();
    }

    private static bool Matches(Row row, string filter) =>
        string.IsNullOrWhiteSpace(filter)
        || row.Name.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase)
        || row.Group.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase);

    private void FilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        FilterHint.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _view?.Refresh();
    }

    private IEnumerable<Row> VisibleRows() => _view?.Cast<Row>() ?? [];

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in VisibleRows().Where(r => r.CanImport))
            row.IsChecked = true;
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in VisibleRows().Where(r => r.CanImport))
            row.IsChecked = false;
    }

    private void AppList_KeyDown(object sender, KeyEventArgs e)
    {
        // Space toggles the highlighted app(s).
        if (e.Key != Key.Space)
            return;
        foreach (var row in AppList.SelectedItems.OfType<Row>().Where(r => r.CanImport).ToList())
            row.IsChecked = !row.IsChecked;
        e.Handled = true;
    }

    private void UpdateCount()
    {
        var n = _rows.Count(r => r.CanImport && r.IsChecked);
        CountText.Text = n == 0 ? $"{_rows.Count} apps found" : n == 1 ? "1 app selected" : $"{n} apps selected";
        ImportButton.IsEnabled = n > 0;
        ImportButton.Content = n > 0 ? $"Import {n}" : "Import";
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var picked = _rows.Where(r => r.CanImport && r.IsChecked).ToList();
        if (picked.Count == 0)
            return;

        var destination = (DestinationBox.SelectedItem as Destination)?.FolderId;
        var keepGroups = KeepGroupsCheck.IsChecked == true;

        var destList = destination is null
            ? _controller.Config.RootItems
            : _controller.Config.Folders.First(f => f.Id == destination).Items;

        foreach (var row in picked)
        {
            var entry = row.App.Entry.Clone();
            entry.Id = Guid.NewGuid().ToString("N");
            if (keepGroups && row.Group.Length > 0)
            {
                // Use the top-level Start menu folder ("Microsoft Office Tools", "Visual Studio", …).
                var top = row.Group.Split(Path.DirectorySeparatorChar)[0];
                _controller.GetOrCreateFolder(top).Items.Add(entry);
            }
            else
            {
                destList.Add(entry);
            }
        }

        _controller.Save();
        ImportedCount = picked.Count;
        AppLog.Info($"Start menu import: added {picked.Count} (keepGroups={keepGroups}, dest={destination ?? "Pinned"})");
        DialogResult = true;
    }

    private sealed record Destination(string? FolderId, string Label);

    private sealed class Row(StartMenuApp app, bool alreadyAdded) : INotifyPropertyChanged
    {
        private bool _isChecked = alreadyAdded;
        private ImageSource? _icon;
        private bool _iconLoaded;

        public StartMenuApp App { get; } = app;
        public string Name => App.Name;
        public string Group => App.Group;
        public string GroupLabel => App.Group.Length == 0 ? "Start menu" : App.Group.Replace(Path.DirectorySeparatorChar.ToString(), " › ");
        public bool AlreadyAdded { get; } = alreadyAdded;
        public bool CanImport => !AlreadyAdded;

        /// <summary>Loaded on first display (the list is virtualized, so only visible rows pay for it).</summary>
        public ImageSource? Icon
        {
            get
            {
                if (!_iconLoaded)
                {
                    _iconLoaded = true;
                    _icon = IconService.GetIcon(App.Entry.Path, 32) ?? IconService.GetIcon(App.ShortcutPath, 32);
                }

                return _icon;
            }
        }

        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (_isChecked == value || AlreadyAdded)
                    return;
                _isChecked = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

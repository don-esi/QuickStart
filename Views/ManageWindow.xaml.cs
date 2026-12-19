using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickStart.Models;
using QuickStart.Services;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;

namespace QuickStart.Views;

public partial class ManageWindow : Window
{
    private readonly MenuController _controller;
    private Point _dragStart;
    private TreeViewItem? _dragItem;
    private bool _suppressDetailWrite;

    public ManageWindow(MenuController controller)
    {
        _controller = controller;
        InitializeComponent();
        Icon = IconService.GetAppWindowIcon();
        HeaderIcon.Source = Icon;
        StartupCheck.IsChecked = _controller.Config.StartWithWindows;
        StatusText.Text = _controller.ConfigPath;
        StatusText.ToolTip = _controller.ConfigPath;
        RebuildTree();
    }

    private const string FolderGlyph = "\uE8B7";
    private const string PinGlyph = "\uE718";
    private static readonly Brush FolderGlyphBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0x91, 0x2A));

    private void RebuildTree()
    {
        MenuTree.Items.Clear();
        var config = _controller.Config;

        foreach (var folder in config.Folders)
        {
            var folderNode = CreateFolderNode(folder);
            foreach (var item in folder.Items)
                folderNode.Items.Add(CreateItemNode(item, folder.Id));
            // Always start collapsed; do not persist expand state.
            folderNode.IsExpanded = false;
            MenuTree.Items.Add(folderNode);
        }

        var root = new TreeViewItem
        {
            Header = BuildGroupHeader(PinGlyph, "Pinned", config.RootItems.Count, (Brush)FindResource("FocusBrush")),
            Tag = new NodeTag(NodeKind.Root, null, null),
            IsExpanded = false
        };
        foreach (var item in config.RootItems)
            root.Items.Add(CreateItemNode(item, folderId: null));
        MenuTree.Items.Add(root);

        var empty = config.RootItems.Count == 0 && config.Folders.All(f => f.Items.Count == 0);
        EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private TreeViewItem CreateFolderNode(MenuFolder folder) => new()
    {
        Header = BuildGroupHeader(FolderGlyph, folder.Name, folder.Items.Count, FolderGlyphBrush),
        Tag = new NodeTag(NodeKind.Folder, folder.Id, null),
        AllowDrop = true,
        ContextMenu = BuildNodeMenu(isItem: false)
    };

    private TreeViewItem CreateItemNode(MenuItemEntry item, string? folderId)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = IconService.GetIcon(item.Path, 32);
        header.Children.Add(new Image
        {
            Source = icon,
            Width = 20,
            Height = 20,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });

        header.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Name) ? item.Path : item.Name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        return new TreeViewItem
        {
            Header = header,
            Tag = new NodeTag(NodeKind.Item, folderId, item.Id),
            ToolTip = item.Path,
            ContextMenu = BuildNodeMenu(isItem: true)
        };
    }

    private StackPanel BuildGroupHeader(string glyph, string text, int count, Brush glyphBrush)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("IconFont"),
            FontSize = 16,
            Foreground = glyphBrush,
            Width = 20,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = count.ToString(),
            FontSize = 11,
            Foreground = (Brush)FindResource("MutedBrush"),
            Margin = new Thickness(8, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        return header;
    }

    private ContextMenu BuildNodeMenu(bool isItem)
    {
        var menu = new ContextMenu();
        if (isItem)
        {
            menu.Items.Add(MenuEntry("Test launch", () => TestLaunch_Click(this, new RoutedEventArgs())));
            menu.Items.Add(MenuEntry("Open file location", () => OpenLocation_Click(this, new RoutedEventArgs())));
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(MenuEntry("Rename\tF2", FocusName));
        menu.Items.Add(MenuEntry("Remove\tDel", () => Remove_Click(this, new RoutedEventArgs())));
        return menu;
    }

    private static MenuItem MenuEntry(string header, Action action)
    {
        var parts = header.Split('\t');
        var mi = new MenuItem { Header = parts[0] };
        if (parts.Length > 1)
            mi.InputGestureText = parts[1];
        mi.Click += (_, _) => action();
        return mi;
    }

    private void FocusName()
    {
        if (DetailsPanel.Visibility != Visibility.Visible)
            return;
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void MenuTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        _suppressDetailWrite = true;
        try
        {
            if (MenuTree.SelectedItem is not TreeViewItem { Tag: NodeTag tag })
            {
                ClearDetails();
                return;
            }

            if (tag.Kind == NodeKind.Item)
            {
                var item = FindItem(tag.ItemId!);
                if (item is null)
                {
                    ClearDetails();
                    return;
                }

                ShowDetails(isItem: true);
                DetailIcon.Source = IconService.GetIcon(item.Path, 32);
                DetailGlyph.Text = "";
                DetailTitle.Text = string.IsNullOrWhiteSpace(item.Name) ? Path.GetFileName(item.Path) : item.Name;
                var folderName = tag.FolderId is null
                    ? "Pinned"
                    : _controller.Config.Folders.FirstOrDefault(f => f.Id == tag.FolderId)?.Name ?? "";
                DetailSubtitle.Text = $"in {folderName}";
                NameBox.Text = item.Name;
                PathBox.Text = item.Path;
                ArgsBox.Text = item.Arguments;
                WorkDirBox.Text = item.WorkingDirectory;
            }
            else if (tag.Kind == NodeKind.Folder)
            {
                var folder = _controller.Config.Folders.FirstOrDefault(f => f.Id == tag.FolderId);
                ShowDetails(isItem: false);
                DetailIcon.Source = null;
                DetailGlyph.Text = FolderGlyph;
                DetailTitle.Text = folder?.Name ?? "";
                DetailSubtitle.Text = $"Folder · {folder?.Items.Count ?? 0} item(s)";
                NameBox.Text = folder?.Name ?? "";
                PathBox.Text = ArgsBox.Text = WorkDirBox.Text = "";
            }
            else
            {
                ClearDetails();
            }
        }
        finally
        {
            _suppressDetailWrite = false;
        }
    }

    private void ShowDetails(bool isItem)
    {
        DetailsHint.Visibility = Visibility.Collapsed;
        DetailsPanel.Visibility = Visibility.Visible;
        ItemFields.Visibility = isItem ? Visibility.Visible : Visibility.Collapsed;
        RemoveButton.IsEnabled = true;
    }

    private void ClearDetails()
    {
        DetailsPanel.Visibility = Visibility.Collapsed;
        DetailsHint.Visibility = Visibility.Visible;
        RemoveButton.IsEnabled = false;
        NameBox.Text = PathBox.Text = ArgsBox.Text = WorkDirBox.Text = "";
        DetailIcon.Source = null;
    }

    private MenuItemEntry? SelectedItemEntry() =>
        MenuTree.SelectedItem is TreeViewItem { Tag: NodeTag { Kind: NodeKind.Item } tag }
            ? FindItem(tag.ItemId!)
            : null;

    private void BrowsePath_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItemEntry() is null)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Choose executable, script, or shortcut",
            Filter = "Launchables|*.exe;*.cmd;*.bat;*.ps1;*.lnk;*.msc;*.cpl|All files|*.*"
        };
        var current = Environment.ExpandEnvironmentVariables(PathBox.Text.Trim().Trim('"'));
        if (File.Exists(current))
            dialog.InitialDirectory = Path.GetDirectoryName(current);
        if (dialog.ShowDialog(this) != true)
            return;

        PathBox.Text = dialog.FileName;
        Detail_Changed(sender, e);
    }

    private void BrowseWorkDir_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItemEntry() is null)
            return;

        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose working directory" };
        var current = Environment.ExpandEnvironmentVariables(WorkDirBox.Text.Trim());
        if (Directory.Exists(current))
            dialog.InitialDirectory = current;
        if (dialog.ShowDialog(this) != true)
            return;

        WorkDirBox.Text = dialog.FolderName;
        Detail_Changed(sender, e);
    }

    private void TestLaunch_Click(object sender, RoutedEventArgs e)
    {
        var item = SelectedItemEntry();
        if (item is null)
            return;

        try
        {
            LaunchService.Launch(item.Path, item.Arguments, item.WorkingDirectory);
            StatusText.Text = $"Launched {item.Name}.";
        }
        catch (Exception ex)
        {
            AppLog.Error("Manage test launch failed", ex);
            StatusText.Text = $"Could not launch: {ex.Message}";
        }
    }

    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        var item = SelectedItemEntry();
        if (item is null)
            return;

        var path = Environment.ExpandEnvironmentVariables(item.Path.Trim().Trim('"'));
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            StatusText.Text = "File not found.";
            return;
        }

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"/select,\"{path}\"",
            UseShellExecute = true
        });
    }

    private void MenuTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Select the row under the cursor so its context menu acts on it.
        if (FindAncestor<TreeViewItem>((DependencyObject?)e.OriginalSource) is { } node)
        {
            node.IsSelected = true;
            node.Focus();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var inTextBox = Keyboard.FocusedElement is TextBox;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        if (e.Key == Key.Delete && !inTextBox && MenuTree.SelectedItem is not null)
        {
            Remove_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.F2)
        {
            FocusName();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && inTextBox && Keyboard.FocusedElement is TextBox { AcceptsReturn: false })
        {
            Detail_Changed(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.O)
        {
            AddFile_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (ctrl && shift && e.Key == Key.N)
        {
            AddFolder_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.S)
        {
            Save_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void Detail_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressDetailWrite)
            return;
        if (MenuTree.SelectedItem is not TreeViewItem { Tag: NodeTag tag })
            return;

        if (tag.Kind == NodeKind.Item)
        {
            var item = FindItem(tag.ItemId!);
            if (item is null)
                return;
            item.Name = NameBox.Text.Trim();
            item.Path = PathBox.Text.Trim();
            item.Arguments = ArgsBox.Text.Trim();
            item.WorkingDirectory = WorkDirBox.Text.Trim();
        }
        else if (tag.Kind == NodeKind.Folder)
        {
            var folder = _controller.Config.Folders.FirstOrDefault(f => f.Id == tag.FolderId);
            if (folder is null)
                return;
            folder.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Folder" : NameBox.Text.Trim();
        }

        _controller.Save();
        var selectedId = tag.ItemId ?? tag.FolderId;
        RebuildTree();
        Reselect(selectedId);
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        _controller.AddFolder("New folder");
        RebuildTree();
        Reselect(_controller.Config.Folders.LastOrDefault()?.Id);
        FocusName();
        StatusText.Text = "Folder added. Type a name and press Enter.";
    }

    private void AddFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add executable, script, or shortcut",
            Filter = "Launchables|*.exe;*.cmd;*.bat;*.ps1;*.lnk;*.msc;*.cpl|All files|*.*",
            Multiselect = true
        };
        if (dialog.ShowDialog() != true)
            return;

        var folderId = GetDropTargetFolderId(MenuTree.SelectedItem as TreeViewItem);
        foreach (var file in dialog.FileNames)
            AddPath(file, folderId);

        RebuildTree();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (MenuTree.SelectedItem is not TreeViewItem { Tag: NodeTag tag })
            return;

        if (tag.Kind == NodeKind.Item)
        {
            RemoveItem(tag.ItemId!);
        }
        else if (tag.Kind == NodeKind.Folder)
        {
            var folder = _controller.Config.Folders.FirstOrDefault(f => f.Id == tag.FolderId);
            if (folder is null)
                return;
            if (folder.Items.Count > 0)
            {
                var result = MessageBox.Show(
                    this,
                    $"Delete folder \"{folder.Name}\" and its {folder.Items.Count} item(s)?",
                    "Confirm",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (result != MessageBoxResult.Yes)
                    return;
            }

            _controller.Config.Folders.RemoveAll(f => f.Id == tag.FolderId);
            _controller.Save();
        }

        RebuildTree();
        ClearDetails();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Detail_Changed(sender, e);
        _controller.Save();
        StatusText.Text = $"Saved · {_controller.ConfigPath}";
    }

    private void StartupCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        _controller.SetStartWithWindows(StartupCheck.IsChecked == true);
        StatusText.Text = StartupCheck.IsChecked == true
            ? "Will start with Windows."
            : "Removed from Windows startup.";
    }

    private void ImportPinned_Click(object sender, RoutedEventArgs e)
    {
        var folderId = GetDropTargetFolderId(MenuTree.SelectedItem as TreeViewItem);
        var added = _controller.ImportPinnedApps(folderId);
        RebuildTree();
        StatusText.Text = added == 0
            ? "No new taskbar pins found (or all already imported)."
            : $"Imported {added} pinned app(s).";
    }

    private void TraySettings_Click(object sender, RoutedEventArgs e)
    {
        TrayIconPromoter.TryPromote(baseline: null);
        TrayVisibilityGuidance.OpenTaskbarSettings();
        StatusText.Text = "Opened Taskbar settings — enable QuickStart under Other system tray icons.";
        MessageBox.Show(
            this,
            TrayVisibilityGuidance.ManualSteps,
            "Tray icon visibility",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void Tree_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(typeof(NodeTag)))
        {
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void Tree_Drop(object sender, System.Windows.DragEventArgs e)
    {
        var target = FindAncestor<TreeViewItem>((DependencyObject?)e.OriginalSource) ?? MenuTree.SelectedItem as TreeViewItem;
        var folderId = GetDropTargetFolderId(target);

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var file in files)
                    AddPath(file, folderId);
                RebuildTree();
                StatusText.Text = $"Added {files.Length} item(s).";
            }
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(typeof(NodeTag)) && e.Data.GetData(typeof(NodeTag)) is NodeTag sourceTag
            && sourceTag.Kind == NodeKind.Item)
        {
            MoveItem(sourceTag.ItemId!, folderId, target);
            RebuildTree();
            Reselect(sourceTag.ItemId);
            e.Handled = true;
        }
    }

    private void MenuTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(MenuTree);
        _dragItem = FindAncestor<TreeViewItem>((DependencyObject?)e.OriginalSource);
    }

    private void MenuTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragItem?.Tag is not NodeTag tag || tag.Kind != NodeKind.Item)
            return;

        var pos = e.GetPosition(MenuTree);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        DragDrop.DoDragDrop(_dragItem, tag, DragDropEffects.Move);
    }

    private void MenuTree_GiveFeedback(object sender, GiveFeedbackEventArgs e)
    {
        e.UseDefaultCursors = true;
        e.Handled = true;
    }

    private void AddPath(string path, string? folderId)
    {
        path = path.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path))
            return;

        string name;
        var target = path;
        var args = "";
        var workDir = "";

        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var resolved = ShortcutResolver.Resolve(path);
            name = Path.GetFileNameWithoutExtension(path);
            if (resolved is not null)
            {
                target = resolved.TargetPath;
                args = resolved.Arguments ?? "";
                workDir = resolved.WorkingDirectory ?? "";
            }
        }
        else
        {
            name = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(name))
                name = Path.GetFileName(path);
        }

        _controller.AddItem(new MenuItemEntry
        {
            Name = name,
            Path = target,
            Arguments = args,
            WorkingDirectory = workDir
        }, folderId);
    }

    private void MoveItem(string itemId, string? targetFolderId, TreeViewItem? targetNode)
    {
        var item = FindItem(itemId);
        if (item is null)
            return;

        _controller.Config.RootItems.RemoveAll(i => i.Id == itemId);
        foreach (var folder in _controller.Config.Folders)
            folder.Items.RemoveAll(i => i.Id == itemId);

        if (targetNode?.Tag is NodeTag { Kind: NodeKind.Item } targetTag)
        {
            var list = targetTag.FolderId is null
                ? _controller.Config.RootItems
                : _controller.Config.Folders.First(f => f.Id == targetTag.FolderId).Items;
            var index = list.FindIndex(i => i.Id == targetTag.ItemId);
            if (index < 0)
                list.Add(item);
            else
                list.Insert(index, item);
        }
        else if (targetFolderId is null)
        {
            _controller.Config.RootItems.Add(item);
        }
        else
        {
            var folder = _controller.Config.Folders.FirstOrDefault(f => f.Id == targetFolderId);
            folder?.Items.Add(item);
        }

        _controller.Save();
    }

    private void RemoveItem(string itemId)
    {
        _controller.Config.RootItems.RemoveAll(i => i.Id == itemId);
        foreach (var folder in _controller.Config.Folders)
            folder.Items.RemoveAll(i => i.Id == itemId);
        _controller.Save();
    }

    private MenuItemEntry? FindItem(string itemId) =>
        _controller.Config.RootItems.FirstOrDefault(i => i.Id == itemId)
        ?? _controller.Config.Folders.SelectMany(f => f.Items).FirstOrDefault(i => i.Id == itemId);

    private string? GetDropTargetFolderId(TreeViewItem? node)
    {
        while (node is not null)
        {
            if (node.Tag is NodeTag tag)
            {
                if (tag.Kind == NodeKind.Folder)
                    return tag.FolderId;
                if (tag.Kind == NodeKind.Root)
                    return null;
                if (tag.Kind == NodeKind.Item)
                    return tag.FolderId;
            }

            node = ItemsControl.ItemsControlFromItemContainer(node) as TreeViewItem;
        }

        return null;
    }

    private void Reselect(string? id)
    {
        if (id is null)
            return;

        foreach (TreeViewItem top in MenuTree.Items)
        {
            if (TrySelect(top, id))
                return;
        }
    }

    private static bool TrySelect(TreeViewItem node, string id)
    {
        if (node.Tag is NodeTag tag && (tag.ItemId == id || (tag.FolderId == id && tag.Kind == NodeKind.Folder)))
        {
            node.IsSelected = true;
            node.BringIntoView();
            return true;
        }

        foreach (TreeViewItem child in node.Items)
        {
            if (TrySelect(child, id))
            {
                // Keep the edited row visible this session (expand state is never saved).
                node.IsExpanded = true;
                return true;
            }
        }

        return false;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private enum NodeKind
    {
        Root, Folder, Item
    }

    private sealed record NodeTag(NodeKind Kind, string? FolderId, string? ItemId);
}

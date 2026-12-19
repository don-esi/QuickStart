using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuickStart.Models;
using QuickStart.Services;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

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
        StartupCheck.IsChecked = _controller.Config.StartWithWindows;
        StatusText.Text = $"Settings file: {_controller.ConfigPath}";
        StatusText.ToolTip = _controller.ConfigPath;
        RebuildTree();
        ShowDetails(null);

        // Changes made elsewhere (flyout drag and drop, import) show up here too.
        _controller.Changed += Controller_Changed;
        Closed += (_, _) => _controller.Changed -= Controller_Changed;
    }

    private void Controller_Changed(object? sender, EventArgs e)
    {
        // This window rebuilds itself after its own edits; only follow changes made while it's in the background.
        if (IsActive)
            return;
        Dispatcher.BeginInvoke(() =>
        {
            var selected = MenuTree.SelectedItem is TreeViewItem { Tag: NodeTag tag } ? tag.ItemId ?? tag.FolderId : null;
            RebuildTree();
            Reselect(selected);
            ShowDetails(MenuTree.SelectedItem is TreeViewItem { Tag: NodeTag t } ? t : null);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private const string RootKey = "\0root";
    private const string GlyphFolder = "\uE8B7";
    private const string GlyphRoot = "\uE80F";
    private const string GlyphApp = "\uE737";
    private static readonly FontFamily GlyphFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private void RebuildTree()
    {
        // Folders start collapsed when the window opens, but keep whatever the
        // user expanded while editing so a rename or move doesn't fold everything up.
        var expanded = MenuTree.Items.OfType<TreeViewItem>()
            .Where(n => n.IsExpanded && n.Tag is NodeTag)
            .Select(n => ((NodeTag)n.Tag).FolderId ?? RootKey)
            .ToHashSet();

        MenuTree.Items.Clear();
        var config = _controller.Config;

        foreach (var folder in config.Folders)
        {
            var folderNode = CreateFolderNode(folder);
            foreach (var item in folder.Items)
                folderNode.Items.Add(CreateItemNode(item, folder.Id));
            folderNode.IsExpanded = expanded.Contains(folder.Id);
            MenuTree.Items.Add(folderNode);
        }

        var root = new TreeViewItem
        {
            Header = BuildGroupHeader(GlyphRoot, "Root items", config.RootItems.Count, muted: true),
            Tag = new NodeTag(NodeKind.Root, null, null),
            ToolTip = "Items shown outside any folder",
            IsExpanded = expanded.Contains(RootKey)
        };
        foreach (var item in config.RootItems)
            root.Items.Add(CreateItemNode(item, folderId: null));
        MenuTree.Items.Add(root);

        var empty = config.RootItems.Count == 0 && config.Folders.All(f => f.Items.Count == 0);
        EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private TreeViewItem CreateFolderNode(MenuFolder folder) => new()
    {
        Header = BuildGroupHeader(GlyphFolder, folder.Name, folder.Items.Count, muted: false),
        Tag = new NodeTag(NodeKind.Folder, folder.Id, null),
        AllowDrop = true,
        ContextMenu = BuildNodeMenu(isItem: false)
    };

    private ContextMenu BuildNodeMenu(bool isItem)
    {
        var menu = new ContextMenu();
        if (isItem)
        {
            menu.Items.Add(MenuEntry("Test launch", null, () => TestLaunch_Click(this, new RoutedEventArgs())));
            menu.Items.Add(MenuEntry("Open file location", null, () => OpenLocation_Click(this, new RoutedEventArgs())));
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(MenuEntry("Rename", "F2", FocusName));
        menu.Items.Add(MenuEntry("Remove", "Del", () => Remove_Click(this, new RoutedEventArgs())));
        return menu;
    }

    private static MenuItem MenuEntry(string header, string? gesture, Action action)
    {
        var entry = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
        entry.Click += (_, _) => action();
        return entry;
    }

    private void FocusName()
    {
        if (DetailPanel.Visibility != Visibility.Visible)
            return;
        NameBox.Focus();
        NameBox.SelectAll();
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

    private TreeViewItem CreateItemNode(MenuItemEntry item, string? folderId)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = IconService.GetIcon(item.Path);
        header.Children.Add(icon is not null
            ? new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0) }
            : CreateGlyph(GlyphApp, 13, muted: true));

        header.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(item.Name) ? item.Path : item.Name,
            VerticalAlignment = VerticalAlignment.Center
        });

        return new TreeViewItem
        {
            Header = header,
            Tag = new NodeTag(NodeKind.Item, folderId, item.Id),
            ToolTip = item.Path,
            ContextMenu = BuildNodeMenu(isItem: true)
        };
    }

    private object BuildGroupHeader(string glyph, string text, int count, bool muted)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(CreateGlyph(glyph, 14, muted));
        header.Children.Add(new TextBlock
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(new TextBlock
        {
            Text = count.ToString(),
            Foreground = (Brush)FindResource("MutedBrush"),
            FontSize = 11,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        return header;
    }

    private TextBlock CreateGlyph(string glyph, double size, bool muted) => new()
    {
        Text = glyph,
        FontFamily = GlyphFont,
        FontSize = size,
        Width = 16,
        TextAlignment = TextAlignment.Center,
        Foreground = (Brush)FindResource(muted ? "MutedBrush" : "TextBrush"),
        Margin = new Thickness(0, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center
    };

    private void MenuTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        ShowDetails(MenuTree.SelectedItem is TreeViewItem { Tag: NodeTag tag } ? tag : null);
    }

    /// <summary>Fills the details panel from the selected node (or shows the empty state).</summary>
    private void ShowDetails(NodeTag? tag)
    {
        _suppressDetailWrite = true;
        try
        {
            var item = tag is { Kind: NodeKind.Item } ? FindItem(tag.ItemId!) : null;
            var folder = tag is { Kind: NodeKind.Folder }
                ? _controller.Config.Folders.FirstOrDefault(f => f.Id == tag.FolderId)
                : null;

            RemoveButton.IsEnabled = item is not null || folder is not null;

            if (item is null && folder is null)
            {
                EmptyState.Visibility = Visibility.Visible;
                DetailPanel.Visibility = Visibility.Collapsed;
                NameBox.Text = PathBox.Text = ArgsBox.Text = WorkDirBox.Text = "";
                return;
            }

            EmptyState.Visibility = Visibility.Collapsed;
            DetailPanel.Visibility = Visibility.Visible;

            if (item is not null)
            {
                NameBox.Text = item.Name;
                PathBox.Text = item.Path;
                ArgsBox.Text = item.Arguments;
                WorkDirBox.Text = item.WorkingDirectory;
                ItemFields.Visibility = Visibility.Visible;
                UpdateDetailHeader(item.Name, item.Path, isFolder: false);
            }
            else
            {
                NameBox.Text = folder!.Name;
                ItemFields.Visibility = Visibility.Collapsed;
                UpdateDetailHeader(folder.Name, null, isFolder: true);
                var count = folder.Items.Count;
                DetailKind.Text = count == 1 ? "Folder · 1 item" : $"Folder · {count} items";
            }
        }
        finally
        {
            _suppressDetailWrite = false;
        }
    }

    private void UpdateDetailHeader(string name, string? path, bool isFolder)
    {
        DetailTitle.Text = string.IsNullOrWhiteSpace(name) ? (path ?? "") : name;
        var icon = isFolder ? null : IconService.GetIcon(path, 32);
        DetailIcon.Source = icon;
        DetailGlyph.Text = icon is null ? (isFolder ? GlyphFolder : GlyphApp) : "";
        if (!isFolder)
            DetailKind.Text = DescribeKind(path);
    }

    private static string DescribeKind(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "No path set";
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var kind = ext switch
        {
            ".exe" => "Application",
            ".cmd" or ".bat" => "Batch script",
            ".ps1" => "PowerShell script",
            ".lnk" => "Shortcut",
            ".msc" => "Management console",
            ".cpl" => "Control Panel item",
            "" when Directory.Exists(path) => "Folder",
            "" => "Command",
            _ => $"{ext.TrimStart('.').ToUpperInvariant()} file"
        };
        var exists = File.Exists(path) || Directory.Exists(path);
        var looksLikePath = Path.IsPathRooted(path);
        return looksLikePath && !exists ? $"{kind} · not found" : kind;
    }

    private void Detail_Changed(object sender, RoutedEventArgs e) => CommitDetails();

    private void CommitDetails()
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
            var name = NameBox.Text.Trim();
            var path = PathBox.Text.Trim().Trim('"');
            var args = ArgsBox.Text.Trim();
            var workDir = WorkDirBox.Text.Trim().Trim('"');
            // Leaving a field without changing it shouldn't rebuild the tree
            // (that would also swallow the click that moved focus away).
            if (name == item.Name && path == item.Path && args == item.Arguments && workDir == item.WorkingDirectory)
                return;
            item.Name = name;
            item.Path = path;
            item.Arguments = args;
            item.WorkingDirectory = workDir;
        }
        else if (tag.Kind == NodeKind.Folder)
        {
            var folder = _controller.Config.Folders.FirstOrDefault(f => f.Id == tag.FolderId);
            if (folder is null)
                return;
            var name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Folder" : NameBox.Text.Trim();
            if (name == folder.Name)
                return;
            folder.Name = name;
        }
        else
        {
            return;
        }

        _controller.Save();
        var selectedId = tag.ItemId ?? tag.FolderId;
        RebuildTree();
        Reselect(selectedId);
        StatusText.Text = "Changes saved.";
    }

    private void DetailBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitDetails();
            if (sender is System.Windows.Controls.TextBox box)
                box.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            // Revert the fields to the stored values.
            ShowDetails(MenuTree.SelectedItem is TreeViewItem { Tag: NodeTag tag } ? tag : null);
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (e.Key == Key.S && mods == ModifierKeys.Control)
        {
            Save_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.O && mods == ModifierKeys.Control)
        {
            AddFile_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.N && mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            AddFolder_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && MenuTree.IsKeyboardFocusWithin && RemoveButton.IsEnabled)
        {
            Remove_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.F2 && DetailPanel.Visibility == Visibility.Visible)
        {
            FocusName();
            e.Handled = true;
        }
    }

    private MenuItemEntry? SelectedItemEntry() =>
        MenuTree.SelectedItem is TreeViewItem { Tag: NodeTag { Kind: NodeKind.Item } tag } ? FindItem(tag.ItemId!) : null;

    private void BrowseWorkDir_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedItemEntry() is null)
            return;

        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose working directory" };
        var current = Environment.ExpandEnvironmentVariables(WorkDirBox.Text.Trim().Trim('"'));
        if (Directory.Exists(current))
            dialog.InitialDirectory = current;
        if (dialog.ShowDialog(this) != true)
            return;

        WorkDirBox.Text = dialog.FolderName;
        CommitDetails();
    }

    private void TestLaunch_Click(object sender, RoutedEventArgs e)
    {
        CommitDetails();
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
            StatusText.Text = $"Couldn't launch: {ex.Message}";
        }
    }

    private void BrowsePath_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a program, script, or shortcut",
            Filter = "Launchables|*.exe;*.cmd;*.bat;*.ps1;*.lnk;*.msc;*.cpl|All files|*.*"
        };
        var current = PathBox.Text.Trim().Trim('"');
        if (File.Exists(current))
        {
            dialog.InitialDirectory = Path.GetDirectoryName(current);
            dialog.FileName = Path.GetFileName(current);
        }

        if (dialog.ShowDialog(this) != true)
            return;

        PathBox.Text = dialog.FileName;
        if (string.IsNullOrWhiteSpace(NameBox.Text))
            NameBox.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
        CommitDetails();
    }

    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        var path = Environment.ExpandEnvironmentVariables(PathBox.Text.Trim().Trim('"'));
        try
        {
            if (File.Exists(path))
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
            else if (Directory.Exists(path))
                System.Diagnostics.Process.Start("explorer.exe", $"\"{path}\"");
            else
                StatusText.Text = "That path doesn't exist on this PC.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Couldn't open File Explorer: {ex.Message}";
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        _controller.AddFolder("New folder");
        RebuildTree();
        // Select the new folder and jump straight to naming it.
        var newFolder = _controller.Config.Folders.LastOrDefault();
        if (newFolder is not null)
        {
            Reselect(newFolder.Id);
            NameBox.Focus();
            NameBox.SelectAll();
        }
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

        ExpandFolder(folderId);
        RebuildTree();
        StatusText.Text = dialog.FileNames.Length == 1 ? "Added 1 item." : $"Added {dialog.FileNames.Length} items.";
    }

    /// <summary>Marks a folder (or the root group) expanded so the next rebuild shows what was just added.</summary>
    private void ExpandFolder(string? folderId)
    {
        foreach (TreeViewItem node in MenuTree.Items)
        {
            if (node.Tag is NodeTag tag && (folderId is null ? tag.Kind == NodeKind.Root : tag.FolderId == folderId))
                node.IsExpanded = true;
        }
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
        ShowDetails(null);
        StatusText.Text = "Removed.";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        CommitDetails();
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

    private void ImportStartMenu_Click(object sender, RoutedEventArgs e)
    {
        CommitDetails();
        var folderId = GetDropTargetFolderId(MenuTree.SelectedItem as TreeViewItem);
        var dialog = new StartMenuImportWindow(_controller, folderId) { Owner = this };
        if (dialog.ShowDialog() != true)
            return;

        RebuildTree();
        StatusText.Text = dialog.ImportedCount == 1 ? "Imported 1 app." : $"Imported {dialog.ImportedCount} apps.";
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

    private void Tree_DragEnter(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            TreeBorder.BorderBrush = (Brush)FindResource("AccentBrush");
    }

    private void Tree_DragLeave(object sender, System.Windows.DragEventArgs e)
    {
        // DragLeave also fires when moving between child elements; only reset once the pointer is outside.
        var pos = e.GetPosition(TreeBorder);
        if (pos.X < 0 || pos.Y < 0 || pos.X >= TreeBorder.ActualWidth || pos.Y >= TreeBorder.ActualHeight)
            ResetDropHighlight();
    }

    private void ResetDropHighlight() => TreeBorder.BorderBrush = (Brush)FindResource("BorderBrush");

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
        ResetDropHighlight();
        var target = FindAncestor<TreeViewItem>((DependencyObject?)e.OriginalSource) ?? MenuTree.SelectedItem as TreeViewItem;
        var folderId = GetDropTargetFolderId(target);

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var file in files)
                    AddPath(file, folderId);
                ExpandFolder(folderId);
                RebuildTree();
                StatusText.Text = files.Length == 1 ? "Added 1 item." : $"Added {files.Length} items.";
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
        else if (e.Data.GetData(typeof(NodeTag)) is NodeTag { Kind: NodeKind.Folder } folderTag)
        {
            // Folders reorder among folders: dropping on a folder (or anything inside it) puts the
            // dragged folder in its place; dropping on Root items sends it to the end.
            var folders = _controller.Config.Folders;
            var targetIndex = folderId is null
                ? folders.Count
                : folders.FindIndex(f => f.Id == folderId);
            if (targetIndex >= 0 && folderId != folderTag.FolderId)
            {
                var from = folders.FindIndex(f => f.Id == folderTag.FolderId);
                // Moving down: land after the target rather than before it.
                _controller.MoveFolderTo(folderTag.FolderId!, from < targetIndex && folderId is not null ? targetIndex + 1 : targetIndex);
                RebuildTree();
                Reselect(folderTag.FolderId);
            }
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
        if (e.LeftButton != MouseButtonState.Pressed || _dragItem?.Tag is not NodeTag tag || tag.Kind == NodeKind.Root)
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
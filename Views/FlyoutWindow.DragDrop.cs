using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QuickStart.Models;
using QuickStart.Services;
using Brushes = System.Windows.Media.Brushes;
using DataObject = System.Windows.DataObject;
using DragEventArgs = System.Windows.DragEventArgs;
using Pen = System.Windows.Media.Pen;

namespace QuickStart.Views;

/// <summary>
/// Start-style drag and drop for the flyout grid:
/// drag a tile to reorder it, onto a folder to move it in, onto another app to make a folder,
/// onto Back to move it out of a folder. Files dragged in from Explorer are pinned where dropped.
/// </summary>
public partial class FlyoutWindow
{
    private const string TileFormat = "QuickStart.Tile";

    private Point _pressPoint;
    private Button? _pressedTile;
    private bool _draggingTile;
    private DropAdorner? _adorner;

    // Set while a drag from another app is over the flyout, so a click-away doesn't hide it.
    private bool _externalDragSeen;
    private DispatcherTimer? _releaseWatch;

    private enum Zone { Before, Onto, After }

    private sealed record DropPlan(string Kind, Action Apply, Rect? Highlight, double? LineX, Rect LineTile);

    // ---------- starting a drag ----------

    private void TileHost_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressPoint = e.GetPosition(TileHost);
        _pressedTile = TileFromSource(e.OriginalSource as DependencyObject);
    }

    private void TileHost_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressedTile is null || _draggingTile)
            return;

        var pos = e.GetPosition(TileHost);
        if (Math.Abs(pos.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var payload = _pressedTile.Tag switch
        {
            MenuItemEntry item => "item:" + item.Id,
            MenuFolder folder => "folder:" + folder.Id,
            _ => null
        };
        if (payload is null)
            return;

        var tile = _pressedTile;
        _pressedTile = null;
        _draggingTile = true;
        tile.ReleaseMouseCapture(); // otherwise the button would still "click" when released
        tile.Opacity = 0.45;
        try
        {
            AppLog.Info($"Flyout drag start {payload}");
            DragDrop.DoDragDrop(tile, new DataObject(TileFormat, payload), DragDropEffects.Move);
        }
        catch (Exception ex)
        {
            AppLog.Error("Flyout drag failed", ex);
        }
        finally
        {
            _draggingTile = false;
            tile.Opacity = 1;
            ClearDropVisuals();
        }
    }

    // ---------- drop target ----------

    private void Root_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            _externalDragSeen = true;
    }

    private void Tiles_DragOver(object sender, DragEventArgs e)
    {
        var plan = PlanDrop(e);
        e.Effects = plan is null ? DragDropEffects.None
            : e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.Move;
        ShowDropVisuals(plan);
        e.Handled = true;
    }

    private void Tiles_DragLeave(object sender, DragEventArgs e)
    {
        var pos = e.GetPosition(RootBorder);
        if (pos.X < 0 || pos.Y < 0 || pos.X >= RootBorder.ActualWidth || pos.Y >= RootBorder.ActualHeight)
            ClearDropVisuals();
    }

    private void Tiles_Drop(object sender, DragEventArgs e)
    {
        var plan = PlanDrop(e);
        ClearDropVisuals();
        e.Handled = true;
        if (plan is null)
            return;

        AppLog.Info($"Flyout drop → {plan.Kind}");
        try
        {
            plan.Apply();
        }
        catch (Exception ex)
        {
            AppLog.Error("Flyout drop failed", ex);
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            // Came from Explorer: bring the flyout back to the front so it behaves normally again.
            _externalDragSeen = false;
            ArmDeactivateGuard(TimeSpan.FromMilliseconds(500));
            Activate();
        }
    }

    /// <summary>Works out what dropping at the cursor would do, or null if nothing.</summary>
    private DropPlan? PlanDrop(DragEventArgs e)
    {
        var config = _controller.Config;
        var openFolder = _openFolderId is null ? null : config.Folders.FirstOrDefault(f => f.Id == _openFolderId);
        var overBack = openFolder is not null && IsOver(BackButton, e);

        string? dragItemId = null, dragFolderId = null;
        string[]? files = null;
        if (e.Data.GetData(TileFormat) is string payload)
        {
            if (payload.StartsWith("item:", StringComparison.Ordinal))
                dragItemId = payload[5..];
            else if (payload.StartsWith("folder:", StringComparison.Ordinal))
                dragFolderId = payload[7..];
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped && dropped.Length > 0)
        {
            files = dropped;
        }
        else
        {
            return null;
        }

        // Inside a folder: Back button moves the app out to Pinned.
        if (overBack)
        {
            if (dragItemId is not null)
                return new DropPlan("move to Pinned", () => _controller.MoveItem(dragItemId, null), null, null, default);
            if (files is not null)
                return new DropPlan("add to Pinned", () => AddFiles(files, null, null), null, null, default);
            return null;
        }

        var (tile, zone, bounds) = HitTile(e.GetPosition(TileHost));
        var currentFolderId = openFolder?.Id;

        // ----- inside an open folder: everything is a plain list of apps -----
        if (openFolder is not null)
        {
            if (dragFolderId is not null)
                return null;
            var (index, lineX) = tile?.Tag is MenuItemEntry t
                ? InsertionFor(openFolder.Items.IndexOf(t), zone, bounds)
                : (openFolder.Items.Count, (double?)null);
            if (dragItemId is not null)
                return new DropPlan("reorder in folder", () => _controller.MoveItemTo(dragItemId, currentFolderId, index), null, lineX, bounds);
            return new DropPlan("add files to folder", () => AddFiles(files!, currentFolderId, index), null, lineX, bounds);
        }

        // ----- Pinned view: folders first, then loose apps -----
        switch (tile?.Tag)
        {
            case MenuFolder targetFolder when dragFolderId is not null:
            {
                if (targetFolder.Id == dragFolderId)
                    return null;
                var (index, lineX) = InsertionFor(config.Folders.IndexOf(targetFolder), zone == Zone.Onto ? HalfZone(e, bounds) : zone, bounds);
                return new DropPlan("reorder folder", () => _controller.MoveFolderTo(dragFolderId, index), null, lineX, bounds);
            }
            case MenuFolder targetFolder:
            {
                // An app (or file) dropped anywhere on a folder tile goes into that folder.
                var id = targetFolder.Id;
                if (dragItemId is not null)
                    return targetFolder.Items.Any(i => i.Id == dragItemId)
                        ? null
                        : new DropPlan("move into folder", () => _controller.MoveItem(dragItemId, id), bounds, null, default);
                return new DropPlan("add files to folder", () => AddFiles(files!, id, null), bounds, null, default);
            }
            case MenuItemEntry targetItem when dragFolderId is not null:
                // Folders always sit before apps: dropping a folder among apps sends it to the end of the folders.
                return new DropPlan("folder to end", () => _controller.MoveFolderTo(dragFolderId, config.Folders.Count), null, null, default);
            case MenuItemEntry targetItem:
            {
                if (targetItem.Id == dragItemId)
                    return null;
                if (zone == Zone.Onto && dragItemId is not null)
                {
                    var targetId = targetItem.Id;
                    return new DropPlan("merge into new folder", () => MergeAndOpen(dragItemId, targetId), bounds, null, default);
                }

                var (index, lineX) = InsertionFor(config.RootItems.IndexOf(targetItem), zone == Zone.Onto ? HalfZone(e, bounds) : zone, bounds);
                if (dragItemId is not null)
                    return new DropPlan("reorder", () => _controller.MoveItemTo(dragItemId, null, index), null, lineX, bounds);
                return new DropPlan("add files", () => AddFiles(files!, null, index), null, lineX, bounds);
            }
            default:
                // Empty space: append to the end.
                if (dragFolderId is not null)
                    return new DropPlan("folder to end", () => _controller.MoveFolderTo(dragFolderId, config.Folders.Count), null, null, default);
                if (dragItemId is not null)
                    return new DropPlan("move to end", () => _controller.MoveItemTo(dragItemId, null, config.RootItems.Count), null, null, default);
                return new DropPlan("add files", () => AddFiles(files!, null, null), null, null, default);
        }
    }

    private static (int Index, double? LineX) InsertionFor(int targetIndex, Zone zone, Rect bounds) =>
        zone == Zone.After
            ? (targetIndex + 1, bounds.Right)
            : (targetIndex, bounds.Left);

    private Zone HalfZone(DragEventArgs e, Rect bounds) =>
        e.GetPosition(TileHost).X < bounds.Left + bounds.Width / 2 ? Zone.Before : Zone.After;

    private (Button? Tile, Zone Zone, Rect Bounds) HitTile(Point p)
    {
        foreach (var child in TileHost.Children)
        {
            if (child is not Button { Tag: MenuItemEntry or MenuFolder } button || !button.IsVisible)
                continue;
            var topLeft = button.TranslatePoint(new Point(0, 0), TileHost);
            var r = new Rect(topLeft, new Size(button.ActualWidth, button.ActualHeight));
            if (!r.Contains(p))
                continue;

            // Outer quarters reorder; the middle merges / drops into.
            var x = (p.X - r.Left) / r.Width;
            var zone = x < 0.25 ? Zone.Before : x > 0.75 ? Zone.After : Zone.Onto;
            return (button, zone, r);
        }

        return (null, Zone.After, default);
    }

    private static bool IsOver(FrameworkElement element, DragEventArgs e)
    {
        if (!element.IsVisible)
            return false;
        var p = e.GetPosition(element);
        return p.X >= 0 && p.Y >= 0 && p.X < element.ActualWidth && p.Y < element.ActualHeight;
    }

    private Button? TileFromSource(DependencyObject? source)
    {
        while (source is not null && !ReferenceEquals(source, TileHost))
        {
            if (source is Button { Tag: MenuItemEntry or MenuFolder } b)
                return b;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return null;
    }

    private void MergeAndOpen(string draggedItemId, string targetItemId)
    {
        var folderId = _controller.MergeIntoNewFolder(draggedItemId, targetItemId);
        if (folderId is null)
            return;

        // Open the new folder with its name selected, so it can be renamed straight away.
        _openFolderId = folderId;
        Reload(includeIcons: true);
        BeginRename();
    }

    private void AddFiles(string[] files, string? folderId, int? index)
    {
        var entries = files.Select(ShortcutEntries.FromPath).OfType<MenuItemEntry>().ToList();
        if (entries.Count > 0)
            _controller.AddItems(entries, folderId, index);
    }

    // ---------- drop visuals ----------

    private void ShowDropVisuals(DropPlan? plan)
    {
        BackButton.Background = plan?.Kind is "move to Pinned" or "add to Pinned"
            ? (Brush)FindResource("HoverBrush")
            : Brushes.Transparent;

        if (_adorner is null)
        {
            var layer = AdornerLayer.GetAdornerLayer(TileHost);
            if (layer is null)
                return;
            _adorner = new DropAdorner(TileHost, (Brush)FindResource("AccentBrush"));
            layer.Add(_adorner);
        }

        _adorner.Update(plan?.Highlight, plan?.LineX is { } x ? new Rect(x - 1.5, plan.LineTile.Top + 8, 3, plan.LineTile.Height - 16) : null);
    }

    private void ClearDropVisuals()
    {
        BackButton.Background = Brushes.Transparent;
        if (_adorner is not null)
        {
            AdornerLayer.GetAdornerLayer(TileHost)?.Remove(_adorner);
            _adorner = null;
        }
    }

    private sealed class DropAdorner(UIElement element, Brush accent) : Adorner(element)
    {
        private Rect? _highlight;
        private Rect? _line;

        public void Update(Rect? highlight, Rect? line)
        {
            if (_highlight == highlight && _line == line)
                return;
            _highlight = highlight;
            _line = line;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            IsHitTestVisible = false;
            if (_highlight is { } h)
            {
                var fill = accent.Clone();
                fill.Opacity = 0.08;
                dc.DrawRoundedRectangle(fill, new Pen(accent, 1.5), h, 6, 6);
            }

            if (_line is { } l)
                dc.DrawRoundedRectangle(accent, null, l, 1.5, 1.5);
        }
    }

    // ---------- keep open while something is dragged in from Explorer ----------

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static bool IsLeftButtonDown()
    {
        // Swapped mouse buttons: the physical primary button is VK_RBUTTON.
        var vk = System.Windows.Forms.SystemInformation.MouseButtonsSwapped ? 0x02 : 0x01;
        return (GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    /// <summary>
    /// Called when the flyout loses focus. If the mouse button is down (the user may be starting a
    /// drag in Explorer), wait until it's released: hide then unless the drag came to us.
    /// </summary>
    private bool DeferHideWhileMouseDown()
    {
        if (!IsLeftButtonDown())
            return false;

        _externalDragSeen = false;
        _releaseWatch?.Stop();
        _releaseWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _releaseWatch.Tick += (_, _) =>
        {
            if (IsLeftButtonDown())
                return;
            _releaseWatch?.Stop();
            _releaseWatch = null;
            if (!IsVisible || IsActive)
                return;
            if (_externalDragSeen)
            {
                // A drop just landed on us (Tiles_Drop re-activates); otherwise it left — hide.
                _externalDragSeen = false;
                return;
            }

            HideFlyout("deactivated");
        };
        _releaseWatch.Start();
        AppLog.Info("Deactivated with mouse down → waiting for release (possible drag in)");
        return true;
    }

    // ---------- folder rename (header) ----------

    private void HeaderText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_openFolderId is not null)
            BeginRename();
    }

    private void BeginRename()
    {
        var folder = _controller.Config.Folders.FirstOrDefault(f => f.Id == _openFolderId);
        if (folder is null)
            return;

        HeaderEdit.Text = folder.Name;
        HeaderText.Visibility = Visibility.Collapsed;
        HeaderEdit.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() =>
        {
            HeaderEdit.Focus();
            HeaderEdit.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void EndRename(bool commit)
    {
        if (HeaderEdit.Visibility != Visibility.Visible)
            return;
        HeaderEdit.Visibility = Visibility.Collapsed;
        HeaderText.Visibility = Visibility.Visible;
        if (commit && _openFolderId is not null)
        {
            _controller.RenameFolder(_openFolderId, HeaderEdit.Text);
            HeaderText.Text = _controller.Config.Folders.FirstOrDefault(f => f.Id == _openFolderId)?.Name ?? HeaderText.Text;
        }

        Focus();
    }

    private void HeaderEdit_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            EndRename(commit: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndRename(commit: false);
            e.Handled = true;
        }
    }

    private void HeaderEdit_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        EndRename(commit: true);
}

/// <summary>Turns a dropped/imported path (exe, script, .lnk, …) into a menu entry.</summary>
public static class ShortcutEntries
{
    public static MenuItemEntry? FromPath(string path)
    {
        path = path.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var name = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileName(path);

        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var resolved = ShortcutResolver.Resolve(path);
                // Some shortcuts (Store / "advertised" installer links) have no file target:
                // keep the .lnk itself, which the shell can still launch.
                if (resolved is not null && (File.Exists(resolved.TargetPath) || Directory.Exists(resolved.TargetPath)))
                {
                    return new MenuItemEntry
                    {
                        Name = name,
                        Path = resolved.TargetPath,
                        Arguments = resolved.Arguments ?? "",
                        WorkingDirectory = resolved.WorkingDirectory ?? ""
                    };
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Shortcut resolve failed for '{path}': {ex.Message}");
            }
        }

        return new MenuItemEntry { Name = name, Path = path };
    }
}

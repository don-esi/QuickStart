using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using QuickStart.Models;
using QuickStart.Services;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace QuickStart.Views;

public partial class FlyoutWindow : Window
{
    private readonly MenuController _controller;
    private bool _ignoreDeactivate;
    private DispatcherTimer? _armTimer;

    // Flyout is fixed-width (6 tiles); must match the Border Width in FlyoutWindow.xaml.
    private const double FlyoutWidth = 586;
    private const double FlyoutMaxHeight = 620;

    // In-memory only: which folder is open. Reset on every show; never persisted to menu.json.
    private string? _openFolderId;

    public FlyoutWindow(MenuController controller)
    {
        _controller = controller;
        InitializeComponent();
        Icon = IconService.GetAppWindowIcon();

        ShowActivated = true;
        Visibility = Visibility.Hidden;

        Reload(includeIcons: false);
        _controller.Changed += (_, _) =>
        {
            AppLog.Info("Config changed → flyout Reload");
            Dispatcher.BeginInvoke(() => Reload(includeIcons: true), DispatcherPriority.Background);
        };

        IsVisibleChanged += (_, _) =>
            AppLog.Info($"Flyout IsVisibleChanged → {IsVisible} Left={Left:0} Top={Top:0} Size={ActualWidth:0}x{ActualHeight:0}");

        Activated += (_, _) => AppLog.Info("Flyout Activated");
        Deactivated += (_, _) => AppLog.Info($"Flyout Deactivated (ignore={_ignoreDeactivate})");
        ContentRendered += (_, _) => AppLog.Info($"Flyout ContentRendered size={ActualWidth:0}x{ActualHeight:0}");

        AppLog.Info("FlyoutWindow ctor done");
    }

    public void Reload(bool includeIcons = true)
    {
        AppLog.Info($"Flyout Reload start includeIcons={includeIcons} folders={_controller.Config.Folders.Count} rootItems={_controller.Config.RootItems.Count} openFolder={_openFolderId ?? "-"}");
        TileHost.Children.Clear();
        var config = _controller.Config;

        var openFolder = _openFolderId is null ? null : config.Folders.FirstOrDefault(f => f.Id == _openFolderId);
        if (openFolder is null)
            _openFolderId = null;

        BackButton.Visibility = openFolder is null ? Visibility.Collapsed : Visibility.Visible;
        HeaderText.Text = openFolder?.Name ?? "Pinned";
        HeaderText.Cursor = openFolder is null ? null : System.Windows.Input.Cursors.IBeam;
        HeaderText.ToolTip = openFolder is null ? null : "Click to rename";
        if (openFolder is null)
            EndRename(commit: false);

        if (openFolder is not null)
        {
            foreach (var item in openFolder.Items)
                TileHost.Children.Add(BuildItemTile(item, includeIcons));

            if (openFolder.Items.Count == 0)
                TileHost.Children.Add(CreateEmptyText("This folder is empty. Drag apps here, or drop them on the folder tile."));
        }
        else
        {
            foreach (var folder in config.Folders)
                TileHost.Children.Add(BuildFolderTile(folder, includeIcons));

            foreach (var item in config.RootItems)
                TileHost.Children.Add(BuildItemTile(item, includeIcons));

            if (config.Folders.Count == 0 && config.RootItems.Count == 0)
                TileHost.Children.Add(CreateEmptyText("Nothing pinned yet. Drag apps here from File Explorer, or open Manage to import from the Start menu."));
        }

        AppLog.Info("Flyout Reload end");
    }

    /// <summary>Back to the top-level Pinned grid (called before every show).</summary>
    public void ResetView() => _openFolderId = null;

    /// <summary>
    /// Show near the tray click. Converts WinForms physical pixels → WPF DIPs
    /// (without that, high-DPI trays place the window off-screen while IsVisible=true).
    /// Never call Window.Measure(∞) — FailFasts in GetWindowMinMax.
    /// </summary>
    public void ShowNearTray()
    {
        AppLog.Info("ShowNearTray begin");

        var physicalMouse = System.Windows.Forms.Control.MousePosition;
        var physicalWork = System.Windows.Forms.Screen.FromPoint(physicalMouse).WorkingArea;

        // Create HWND early so TransformFromDevice is real.
        _ = new WindowInteropHelper(this).EnsureHandle();
        var mouse = DpiHelper.PhysicalToDip(this, physicalMouse.X, physicalMouse.Y);
        var work = DpiHelper.PhysicalToDip(this, physicalWork);
        var scale = GetDpiScale();

        var (width, height) = EstimateContentSize();
        AppLog.Info(
            $"ShowNearTray dpiScale={scale.X:0.###}x{scale.Y:0.###} " +
            $"physMouse=({physicalMouse.X},{physicalMouse.Y}) dipMouse=({mouse.X:0},{mouse.Y:0}) " +
            $"physWork=[{physicalWork.Left},{physicalWork.Top}-{physicalWork.Right},{physicalWork.Bottom}] " +
            $"dipWork=[{work.Left:0},{work.Top:0}-{work.Right:0},{work.Bottom:0}] est={width:0}x{height:0}");

        var left = mouse.X - width / 2;
        var top = mouse.Y - height - 16;

        if (top < work.Top + 4)
            top = mouse.Y + 16;
        if (left < work.Left + 4)
            left = work.Left + 8;
        if (left + width > work.Right - 4)
            left = work.Right - width - 8;
        if (top + height > work.Bottom - 4)
            top = Math.Max(work.Top + 8, work.Bottom - height - 8);

        Left = left;
        Top = top;
        AppLog.Info($"ShowNearTray placeDIP=({left:0},{top:0}) sizeDIP={width:0}x{height:0}");

        ArmDeactivateGuard(TimeSpan.FromMilliseconds(500));

        try
        {
            Topmost = true;
            if (!IsVisible)
            {
                Show();
                AppLog.Info("Flyout Show() called");
            }
            else
            {
                Visibility = Visibility.Visible;
                AppLog.Info("Flyout set Visible on existing HWND");
            }

            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    ClampToDipWorkArea(mouse, work);
                    Activate();
                    Focus();
                    AppLog.Info(
                        $"Post-layout IsActive={IsActive} IsVisible={IsVisible} " +
                        $"boundsDIP=({Left:0},{Top:0}) {ActualWidth:0}x{ActualHeight:0} " +
                        $"onScreen={IsOnScreen(work)}");
                }
                catch (Exception ex)
                {
                    AppLog.Error("Post-layout clamp failed", ex);
                }
            }, DispatcherPriority.Loaded);

            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    AppLog.Info("Post-show icon enrich Reload");
                    Reload(includeIcons: true);
                }
                catch (Exception ex)
                {
                    AppLog.Error("Icon enrich failed", ex);
                }
            }, DispatcherPriority.Background);
        }
        catch (Exception ex)
        {
            AppLog.Error("ShowNearTray failed", ex);
            throw;
        }
    }

    private Point GetDpiScale()
    {
        var m = DpiHelper.GetTransformFromDevice(this);
        // TransformFromDevice scales physical→DIP; scale factors are M11/M22.
        var sx = m.M11 == 0 ? 1 : 1 / m.M11;
        var sy = m.M22 == 0 ? 1 : 1 / m.M22;
        return new Point(sx, sy);
    }

    private bool IsOnScreen(Rect workDip)
    {
        var r = new Rect(Left, Top, Math.Max(ActualWidth, 1), Math.Max(ActualHeight, 1));
        return r.IntersectsWith(workDip);
    }

    private (double Width, double Height) EstimateContentSize()
    {
        try
        {
            if (Content is FrameworkElement root)
            {
                // Measure content only (never the Window) — see handoff bug #1.
                root.Measure(new Size(FlyoutWidth, double.PositiveInfinity));
                var w = Math.Clamp(root.DesiredSize.Width, 260, FlyoutWidth);
                var h = Math.Clamp(root.DesiredSize.Height, 80, FlyoutMaxHeight);
                return (w, h);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Content measure failed: {ex.Message}");
        }

        return (FlyoutWidth, 320);
    }

    private void ClampToDipWorkArea(Point mouseDip, Rect workDip)
    {
        var width = ActualWidth > 0 ? ActualWidth : 280;
        var height = ActualHeight > 0 ? ActualHeight : 200;

        var left = Left;
        var top = Top;

        if (left < workDip.Left + 4)
            left = workDip.Left + 8;
        if (left + width > workDip.Right - 4)
            left = workDip.Right - width - 8;
        if (top < workDip.Top + 4)
            top = mouseDip.Y + 16;
        if (top + height > workDip.Bottom - 4)
            top = Math.Max(workDip.Top + 8, workDip.Bottom - height - 8);

        Left = left;
        Top = top;
    }

    public void HideFlyout(string reason)
    {
        AppLog.Info($"HideFlyout reason={reason}");
        _ignoreDeactivate = false;
        _armTimer?.Stop();
        _releaseWatch?.Stop();
        _releaseWatch = null;
        EndRename(commit: true);
        _openFolderId = null; // folders always reopen collapsed (handoff bug #4)
        Hide();
    }

    private void ArmDeactivateGuard(TimeSpan duration)
    {
        _ignoreDeactivate = true;
        _armTimer?.Stop();
        _armTimer = new DispatcherTimer { Interval = duration };
        _armTimer.Tick += (_, _) =>
        {
            _armTimer.Stop();
            _ignoreDeactivate = false;
            AppLog.Info("Deactivate guard cleared — clicks outside will dismiss");
        };
        _armTimer.Start();
        AppLog.Info($"Deactivate guard armed for {duration.TotalMilliseconds:0}ms");
    }

    private UIElement CreateEmptyText(string text) => new TextBlock
    {
        Text = text,
        Foreground = (Brush)FindResource("MutedBrush"),
        FontFamily = (FontFamily)FindResource("UiFont"),
        FontSize = 12,
        Margin = new Thickness(8, 12, 8, 12),
        TextWrapping = TextWrapping.Wrap
    };

    private TextBlock CreateTileLabel(string text) => new()
    {
        Text = text,
        FontFamily = (FontFamily)FindResource("UiFont"),
        FontSize = 12,
        Foreground = (Brush)FindResource("TextBrush"),
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxHeight = 34, // two lines, like Start
        Width = 80,
        Margin = new Thickness(0, 6, 0, 0)
    };

    private static UIElement IconSlot(UIElement? content) => new Border
    {
        Width = 32,
        Height = 32,
        HorizontalAlignment = HorizontalAlignment.Center,
        Child = content
    };

    private Button BuildItemTile(MenuItemEntry item, bool includeIcons)
    {
        Image? image = null;
        if (includeIcons)
        {
            var icon = IconService.GetIcon(item.Path, 32);
            if (icon is not null)
                image = new Image { Source = icon, Width = 32, Height = 32 };
        }

        var content = new StackPanel();
        content.Children.Add(IconSlot(image));
        content.Children.Add(CreateTileLabel(string.IsNullOrWhiteSpace(item.Name) ? item.Path : item.Name));

        var button = new Button
        {
            Content = content,
            Style = (Style)FindResource("TileButton"),
            Tag = item,
            ToolTip = string.IsNullOrWhiteSpace(item.Name) ? item.Path : $"{item.Name}\n{item.Path}",
            ContextMenu = BuildItemContextMenu(item)
        };
        button.Click += Item_Click;
        return button;
    }

    /// <summary>Folder tile: rounded plate with a 2×2 preview of the first four icons (Start-style group).</summary>
    private Button BuildFolderTile(MenuFolder folder, bool includeIcons)
    {
        var preview = new UniformGrid
        {
            Rows = 2,
            Columns = 2,
            Width = 26,
            Height = 26,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        foreach (var item in folder.Items.Take(4))
        {
            var icon = includeIcons ? IconService.GetIcon(item.Path, 16) : null;
            preview.Children.Add(icon is null
                ? new Border()
                : new Image { Source = icon, Width = 11, Height = 11, Margin = new Thickness(1) });
        }

        var plate = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)FindResource("HoverBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            Child = preview
        };

        var content = new StackPanel();
        content.Children.Add(plate);
        content.Children.Add(CreateTileLabel(folder.Name));

        var button = new Button
        {
            Content = content,
            Style = (Style)FindResource("TileButton"),
            Tag = folder,
            ToolTip = $"{folder.Name} ({folder.Items.Count})",
            ContextMenu = BuildFolderContextMenu(folder)
        };
        button.Click += Folder_Click;
        return button;
    }

    private ContextMenu BuildItemContextMenu(MenuItemEntry item)
    {
        var menu = new ContextMenu();
        var config = _controller.Config;
        var inRoot = config.RootItems.Any(i => i.Id == item.Id);

        menu.Items.Add(MenuEntry("Open", () => LaunchItem(item)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry("Move to front", () => _controller.MoveItemToFront(item.Id)));

        var moveTo = new MenuItem { Header = "Move to" };
        if (!inRoot)
            moveTo.Items.Add(MenuEntry("Pinned", () => _controller.MoveItem(item.Id, null)));
        foreach (var folder in config.Folders)
        {
            if (folder.Items.Any(i => i.Id == item.Id))
                continue;
            var folderId = folder.Id;
            moveTo.Items.Add(MenuEntry(folder.Name, () => _controller.MoveItem(item.Id, folderId)));
        }
        moveTo.IsEnabled = moveTo.Items.Count > 0;
        menu.Items.Add(moveTo);

        menu.Items.Add(MenuEntry("Open file location", () => OpenFileLocation(item.Path)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry("Unpin from QuickStart", () => _controller.RemoveItem(item.Id)));
        return menu;
    }

    private ContextMenu BuildFolderContextMenu(MenuFolder folder)
    {
        var menu = new ContextMenu();
        menu.Items.Add(MenuEntry("Open", () => OpenFolder(folder)));
        menu.Items.Add(MenuEntry("Rename", () =>
        {
            OpenFolder(folder);
            BeginRename();
        }));
        menu.Items.Add(MenuEntry("Move to front", () => _controller.MoveFolderToFront(folder.Id)));
        return menu;
    }

    private static MenuItem MenuEntry(string header, Action action)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) =>
        {
            try
            {
                AppLog.Info($"Flyout context menu → {header}");
                action();
            }
            catch (Exception ex)
            {
                AppLog.Error($"Context menu '{header}' failed", ex);
            }
        };
        return mi;
    }

    private void OpenFileLocation(string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (!System.IO.File.Exists(expanded) && !System.IO.Directory.Exists(expanded))
            return;

        HideFlyout("open-location");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"/select,\"{expanded}\"",
            UseShellExecute = true
        });
    }

    private void OpenFolder(MenuFolder folder)
    {
        AppLog.Info($"Open folder {folder.Name}");
        _openFolderId = folder.Id;
        Reload(includeIcons: true);
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (!_draggingTile && sender is Button { Tag: MenuFolder folder })
            OpenFolder(folder);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();

    private bool GoBack()
    {
        if (_openFolderId is null)
            return false;

        _openFolderId = null;
        Reload(includeIcons: true);
        return true;
    }

    private void Item_Click(object sender, RoutedEventArgs e)
    {
        if (!_draggingTile && sender is Button { Tag: MenuItemEntry item })
            LaunchItem(item);
    }

    private void LaunchItem(MenuItemEntry item)
    {
        AppLog.Info($"Launch click name={item.Name} path={item.Path}");
        try
        {
            LaunchService.Launch(item.Path, item.Arguments, item.WorkingDirectory);
            AppLog.Info("Launch started OK");
            HideFlyout("launch");
        }
        catch (Exception ex)
        {
            AppLog.Error("Launch failed", ex);
            MessageBox.Show(
                this,
                $"Could not launch:\n{item.Path}\n\n{ex.Message}",
                "QuickStart",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void Manage_Click(object sender, RoutedEventArgs e)
    {
        AppLog.Info("Flyout Manage button");
        HideFlyout("manage");
        if (System.Windows.Application.Current is App app)
            app.ShowManage();
    }

    private void OnDeactivated(object sender, EventArgs e)
    {
        if (_ignoreDeactivate)
        {
            AppLog.Info("OnDeactivated ignored (guard)");
            return;
        }

        if (DeferHideWhileMouseDown())
            return;

        AppLog.Info("OnDeactivated → hide");
        HideFlyout("deactivated");
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HeaderEdit.IsKeyboardFocusWithin)
            return; // Esc / Backspace belong to the rename box

        if (e.Key == Key.Escape || e.Key == Key.Back)
        {
            if (GoBack())
            {
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape)
        {
            AppLog.Info("Escape → hide");
            HideFlyout("escape");
        }
    }
}

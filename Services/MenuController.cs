using QuickStart.Models;

namespace QuickStart.Services;

public sealed class MenuController
{
    private readonly ConfigStore _store;
    private MenuConfig _config;

    public MenuController(ConfigStore store)
    {
        _store = store;
        _config = store.Load();
        StartupService.SetEnabled(_config.StartWithWindows);
    }

    public MenuConfig Config => _config;
    public string ConfigPath => _store.ConfigPath;

    public event EventHandler? Changed;

    public void Reload()
    {
        _config = _store.Load();
        RaiseChanged();
    }

    public void Save()
    {
        _store.Save(_config);
        RaiseChanged();
    }

    public void Replace(MenuConfig config)
    {
        _config = config;
        Save();
    }

    public void SetStartWithWindows(bool enabled)
    {
        _config.StartWithWindows = enabled;
        StartupService.SetEnabled(enabled);
        Save();
    }

    public void AddItem(MenuItemEntry item, string? folderId = null)
    {
        if (folderId is null)
        {
            _config.RootItems.Add(item);
        }
        else
        {
            var folder = _config.Folders.FirstOrDefault(f => f.Id == folderId);
            folder?.Items.Add(item);
        }

        Save();
    }

    public void AddFolder(string name)
    {
        _config.Folders.Add(new MenuFolder { Name = name });
        Save();
    }

    public int ImportPinnedApps(string? folderId = null)
    {
        var pins = PinnedAppsImporter.ImportTaskbarPins();
        if (pins.Count == 0)
            return 0;

        var existing = new HashSet<string>(
            _config.RootItems.Select(i => i.Path)
                .Concat(_config.Folders.SelectMany(f => f.Items.Select(i => i.Path))),
            StringComparer.OrdinalIgnoreCase);

        var added = 0;
        MenuFolder? folder = null;
        if (folderId is not null)
            folder = _config.Folders.FirstOrDefault(f => f.Id == folderId);

        foreach (var pin in pins)
        {
            if (existing.Contains(pin.Path))
                continue;

            if (folder is not null)
                folder.Items.Add(pin);
            else
                _config.RootItems.Add(pin);

            existing.Add(pin.Path);
            added++;
        }

        if (added > 0)
            Save();

        return added;
    }

    /// <summary>Remove an item (root or inside a folder) — flyout "Unpin".</summary>
    public bool RemoveItem(string itemId)
    {
        var (list, item) = FindItem(itemId);
        if (list is null || item is null)
            return false;

        list.Remove(item);
        Save();
        return true;
    }

    /// <summary>Move an item to Pinned (folderId null) or into a folder; appended at the end.</summary>
    public bool MoveItem(string itemId, string? targetFolderId)
    {
        var (list, item) = FindItem(itemId);
        if (list is null || item is null)
            return false;

        List<MenuItemEntry>? target = targetFolderId is null
            ? _config.RootItems
            : _config.Folders.FirstOrDefault(f => f.Id == targetFolderId)?.Items;
        if (target is null || ReferenceEquals(target, list))
            return false;

        list.Remove(item);
        target.Add(item);
        Save();
        return true;
    }

    /// <summary>Move an item to the front of whatever list it lives in.</summary>
    public bool MoveItemToFront(string itemId)
    {
        var (list, item) = FindItem(itemId);
        if (list is null || item is null || list.IndexOf(item) == 0)
            return false;

        list.Remove(item);
        list.Insert(0, item);
        Save();
        return true;
    }

    public bool MoveFolderToFront(string folderId)
    {
        var folder = _config.Folders.FirstOrDefault(f => f.Id == folderId);
        if (folder is null || _config.Folders.IndexOf(folder) == 0)
            return false;

        _config.Folders.Remove(folder);
        _config.Folders.Insert(0, folder);
        Save();
        return true;
    }

    /// <summary>
    /// Move an item to <paramref name="index"/> in Pinned (folderId null) or in a folder.
    /// The index is the position in the target list as the user sees it before the move.
    /// </summary>
    public bool MoveItemTo(string itemId, string? targetFolderId, int index)
    {
        var (list, item) = FindItem(itemId);
        var target = GetList(targetFolderId);
        if (list is null || item is null || target is null)
            return false;

        var oldIndex = list.IndexOf(item);
        if (ReferenceEquals(list, target) && oldIndex < index)
            index--; // removing it shifts everything after it left by one
        list.Remove(item);
        target.Insert(Math.Clamp(index, 0, target.Count), item);
        Save();
        return true;
    }

    /// <summary>Move a folder to <paramref name="index"/> among the folders.</summary>
    public bool MoveFolderTo(string folderId, int index)
    {
        var folder = _config.Folders.FirstOrDefault(f => f.Id == folderId);
        if (folder is null)
            return false;

        var oldIndex = _config.Folders.IndexOf(folder);
        if (oldIndex < index)
            index--;
        if (index == oldIndex)
            return false;
        _config.Folders.Remove(folder);
        _config.Folders.Insert(Math.Clamp(index, 0, _config.Folders.Count), folder);
        Save();
        return true;
    }

    /// <summary>
    /// Windows 11 Start-style merge: drop one pinned item on another to put both in a new folder.
    /// The folder takes the target item's place in the order. Returns the new folder's id.
    /// </summary>
    public string? MergeIntoNewFolder(string draggedItemId, string targetItemId, string name = "Folder")
    {
        if (draggedItemId == targetItemId)
            return null;
        var (draggedList, dragged) = FindItem(draggedItemId);
        var (targetList, target) = FindItem(targetItemId);
        if (dragged is null || target is null || draggedList is null || targetList is null)
            return null;

        // Folders are shown before loose items, so the new folder goes at the end of the folders.
        var folder = new MenuFolder { Name = name };
        targetList.Remove(target);
        draggedList.Remove(dragged);
        folder.Items.Add(target);
        folder.Items.Add(dragged);
        _config.Folders.Add(folder);
        Save();
        return folder.Id;
    }

    /// <summary>Add several items at once (one save), into Pinned or a folder, optionally at an index.</summary>
    public void AddItems(IEnumerable<MenuItemEntry> items, string? folderId = null, int? index = null)
    {
        var target = GetList(folderId);
        if (target is null)
            return;
        var at = Math.Clamp(index ?? target.Count, 0, target.Count);
        foreach (var item in items)
            target.Insert(at++, item);
        Save();
    }

    /// <summary>Find a folder by name (case-insensitive) or create it; does not save.</summary>
    public MenuFolder GetOrCreateFolder(string name)
    {
        var folder = _config.Folders.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        if (folder is not null)
            return folder;
        folder = new MenuFolder { Name = name };
        _config.Folders.Add(folder);
        return folder;
    }

    public bool RenameFolder(string folderId, string name)
    {
        var folder = _config.Folders.FirstOrDefault(f => f.Id == folderId);
        name = name.Trim();
        if (folder is null || name.Length == 0 || folder.Name == name)
            return false;
        folder.Name = name;
        Save();
        return true;
    }

    /// <summary>Every path already in the menu (for "already added" checks).</summary>
    public HashSet<string> ExistingPaths() => new(
        _config.RootItems.Select(i => i.Path)
            .Concat(_config.Folders.SelectMany(f => f.Items.Select(i => i.Path))),
        StringComparer.OrdinalIgnoreCase);

    private List<MenuItemEntry>? GetList(string? folderId) => folderId is null
        ? _config.RootItems
        : _config.Folders.FirstOrDefault(f => f.Id == folderId)?.Items;

    private (List<MenuItemEntry>? List, MenuItemEntry? Item) FindItem(string itemId)
    {
        var root = _config.RootItems.FirstOrDefault(i => i.Id == itemId);
        if (root is not null)
            return (_config.RootItems, root);

        foreach (var folder in _config.Folders)
        {
            var item = folder.Items.FirstOrDefault(i => i.Id == itemId);
            if (item is not null)
                return (folder.Items, item);
        }

        return (null, null);
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}

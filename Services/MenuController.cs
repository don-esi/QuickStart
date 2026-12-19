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

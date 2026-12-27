using SeafileSync.Local;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>
/// What is in a folder at one moment: every file with its size and date, and every folder. Tells whether anything changed
/// between two looks. Files that mean nothing by themselves are not in it.
/// </summary>
internal sealed class FolderContents
{
    /// <summary>What there is, by full path. A folder has no size and date, because Windows changes those by itself.</summary>
    private readonly Dictionary<string, (LocalKind Kind, long Size, long Modified)> _items;

    private FolderContents(Dictionary<string, (LocalKind Kind, long Size, long Modified)> items) => _items = items;

    /// <summary>Looks at a folder with everything in it, or at a single file.</summary>
    /// <exception cref="IOException">Part of it could not be read.</exception>
    public static FolderContents Of(string path)
    {
        Dictionary<string, (LocalKind Kind, long Size, long Modified)> items = new(StringComparer.OrdinalIgnoreCase);
        string folder = Path.GetDirectoryName(path) ?? path;
        string name = Path.GetFileName(path);

        foreach (ListedItem item in ListedItem.In(folder).Where(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Add(path, item, items);
        }

        return new FolderContents(items);
    }

    /// <summary>The part of it that is one of its files or folders.</summary>
    public FolderContents Below(string path) => new(_items
        .Where(item => item.Key.Equals(path, StringComparison.OrdinalIgnoreCase) || item.Key.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        .ToDictionary(StringComparer.OrdinalIgnoreCase));

    public bool IsSameAs(FolderContents other) =>
        _items.Count == other._items.Count && _items.All(item => other._items.TryGetValue(item.Key, out (LocalKind, long, long) there) && there == item.Value);

    private static void Add(string path, ListedItem item, Dictionary<string, (LocalKind Kind, long Size, long Modified)> items)
    {
        if (item.Kind == LocalKind.Folder)
        {
            items[path] = (item.Kind, 0, 0);

            foreach (ListedItem child in ListedItem.In(path))
            {
                Add(Path.Combine(path, child.Name), child, items);
            }
        }
        else if (item.Kind != LocalKind.File || !LocalNames.IsLeftover(item.Name))
        {
            items[path] = (item.Kind, item.Size, item.Modified);
        }
    }
}

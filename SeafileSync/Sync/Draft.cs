using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>A file or folder in a <see cref="Draft"/>.</summary>
internal sealed class DraftItem(FolderEntry entry)
{
    /// <summary>What it is. A folder's ID is out of date once something in it was changed.</summary>
    public FolderEntry Entry { get; set; } = entry;

    /// <summary>The name it had in the state the draft started from, whatever it was renamed to since.</summary>
    public string OriginalName { get; } = entry.Name;

    /// <summary>The folder it is in. Null for the top folder and for an item that was taken out.</summary>
    public DraftItem? Parent { get; set; }

    /// <summary>What is in it. Null for a file, and for a folder nobody looked into yet.</summary>
    public List<DraftItem>? Children { get; set; }

    /// <summary>What was in it in the state the draft started from.</summary>
    public IReadOnlyList<DraftItem> Original { get; set; } = [];

    /// <summary>Entries this app does not understand, kept as they are.</summary>
    public IReadOnlyList<FolderEntry> Others { get; set; } = [];

    /// <summary>True for a folder whose record has to be written again.</summary>
    public bool IsEdited { get; set; }
}

/// <summary>
/// The next state of a library: starts as the present one and is edited in place. Only the folders that are looked at
/// are read, so everything else stays exactly as it is on the server.
/// </summary>
internal sealed class Draft
{
    private readonly LibraryTree _tree;
    private readonly SyncedTree _synced;
    private readonly Dictionary<long, DraftItem?> _byKey = [];

    /// <param name="tree">Reads the library's folders.</param>
    /// <param name="synced">What both sides last agreed on.</param>
    /// <param name="rootId">The state to start from.</param>
    public Draft(LibraryTree tree, SyncedTree synced, string rootId)
    {
        (_tree, _synced) = (tree, synced);
        Top = new DraftItem(new FolderEntry(string.Empty, rootId, true, 0, 0, string.Empty));
        _byKey[SyncedTree.Top] = Top;
    }

    public DraftItem Top { get; }

    /// <summary>
    /// Finds what the server had for an item before the draft was edited. Null when there is nothing of its kind
    /// where the item was.
    /// </summary>
    public async Task<DraftItem?> FindAsync(long key, CancellationToken cancellation)
    {
        if (_byKey.TryGetValue(key, out DraftItem? known))
        {
            return known;
        }

        DraftItem? found = null;

        if (_synced.Find(key) is { } item && await FindAsync(item.Parent, cancellation).ConfigureAwait(false) is { } folder)
        {
            await LoadAsync(folder, cancellation).ConfigureAwait(false);
            found = folder.Original.FirstOrDefault(child => child.OriginalName == item.Name && child.Entry.IsFolder == item.IsFolder);
        }

        _byKey[key] = found;
        return found;
    }

    /// <summary>Reads what is in a folder, if that was not done yet.</summary>
    public async Task LoadAsync(DraftItem folder, CancellationToken cancellation)
    {
        if (folder.Children is not null)
        {
            return;
        }

        FolderObject contents = await _tree.ReadAsync(folder.Entry.Id, cancellation).ConfigureAwait(false);
        folder.Children = [.. contents.Entries.Select(entry => new DraftItem(entry) { Parent = folder })];
        folder.Original = [.. folder.Children];
        folder.Others = contents.Others;
    }

    /// <summary>Finds an item in a folder that was read, ignoring capital letters as Windows does.</summary>
    public static DraftItem? ChildNamed(DraftItem folder, string name) =>
        folder.Children!.Find(child => child.Entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Takes an item out of its folder.</summary>
    public static void Detach(DraftItem item)
    {
        if (item.Parent is { } folder)
        {
            folder.Children!.Remove(item);
            item.Parent = null;
            MarkEdited(folder);
        }
    }

    /// <summary>Puts an item that is in no folder into one that was read.</summary>
    public static void Attach(DraftItem folder, DraftItem item)
    {
        folder.Children!.Add(item);
        item.Parent = folder;
        MarkEdited(folder);
    }

    /// <summary>Gives a file or folder new details.</summary>
    public static void Edit(DraftItem item, FolderEntry entry)
    {
        item.Entry = entry;

        if (item.Parent is { } folder)
        {
            MarkEdited(folder);
        }
    }

    /// <summary>Makes an empty folder.</summary>
    public static DraftItem NewFolder(string name) =>
        new(new FolderEntry(name, ObjectId.Empty, true, 0, 0, string.Empty)) { Children = [], IsEdited = true };

    /// <summary>True when a folder is an item itself or somewhere inside it.</summary>
    public static bool IsAtOrIn(DraftItem folder, DraftItem item)
    {
        for (DraftItem? current = folder; current is not null; current = current.Parent)
        {
            if (current == item)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Writes the record of every folder that was edited.</summary>
    /// <param name="now">The date edited folders get, in seconds since 1970 (UTC).</param>
    /// <returns>The new top folder's ID, and the records that lead to it.</returns>
    public (string RootId, Dictionary<string, byte[]> Records) Write(long now)
    {
        Dictionary<string, byte[]> records = [];
        return (Write(Top, now, records), records);
    }

    private static string Write(DraftItem folder, long now, Dictionary<string, byte[]> records)
    {
        if (!folder.IsEdited)
        {
            return folder.Entry.Id;
        }

        foreach (DraftItem child in folder.Children!.Where(child => child.IsEdited))
        {
            string childId = Write(child, now, records);

            if (childId != child.Entry.Id || child.Entry.Modified == 0)
            {
                child.Entry = child.Entry with { Id = childId, Modified = now };
            }
        }

        (string id, byte[] contents) = new FolderObject([.. folder.Children!.Select(child => child.Entry)], folder.Others).Write();

        if (id != ObjectId.Empty)
        {
            records[id] = contents;
        }

        return id;
    }

    /// <summary>Marks a folder and every folder around it, because each one's record holds the ID of the next.</summary>
    private static void MarkEdited(DraftItem folder)
    {
        for (DraftItem? current = folder; current is { IsEdited: false }; current = current.Parent)
        {
            current.IsEdited = true;
        }
    }
}

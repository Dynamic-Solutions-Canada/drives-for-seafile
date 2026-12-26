using SeafileSync.Local;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>One item that was seen on this computer, and what it was when both sides last agreed.</summary>
internal sealed class LocalNode(LocalNode? parent, LocalItem item)
{
    /// <summary>The folder it is in. Null for the library's own folder.</summary>
    public LocalNode? Parent { get; set; } = parent;

    public LocalItem Item { get; set; } = item;

    /// <summary>What it was. Null for something new.</summary>
    public SyncedItem? Synced { get; set; }

    public bool IsFolder => Item.Kind == LocalKind.Folder;

    public string Path => Parent is null ? string.Empty : LibraryTree.Join(Parent.Path, Item.Name);

    /// <summary>The key it is known by, or null for something new.</summary>
    public long? Key => Parent is null ? SyncedTree.Top : Synced?.Key;

    public bool IsNew => Parent is not null && Synced is null && Item.Kind != LocalKind.Link;

    /// <summary>True when it was renamed or moved here since both sides last agreed.</summary>
    public bool IsMoved => Synced is not null && Item.Kind != LocalKind.Link && (Synced.Parent != Parent!.Key || Synced.Name != Item.Name);

    /// <summary>True for a file whose contents or date are not the ones both sides last agreed on.</summary>
    public bool IsChanged => Synced is not null && Item.Kind == LocalKind.File && (Item.ContentsId != Synced.Entry.Id || Item.NewDateStamp is not null);
}

/// <summary>
/// What is on this computer now, compared with what both sides last agreed on. Items are recognised by the key they
/// carry, so a file that was renamed, moved, or both is still the same file.
/// </summary>
internal sealed class LocalScan
{
    private readonly SyncedTree _synced;
    private readonly Dictionary<long, LocalNode> _byKey = [];
    private readonly List<LocalNode> _nodes = [];
    private readonly List<SyncedItem> _missing = [];
    private readonly HashSet<long> _missingKeys = [];
    private readonly IgnoreRules _ignored;
    private readonly HashSet<string> _leftOut = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What <see cref="HasOwnAt"/> looks up. Made when it is first asked.</summary>
    private HashSet<string>? _own;

    private LocalScan(SyncedTree synced, IgnoreRules ignored)
    {
        (_synced, _ignored) = (synced, ignored);
    }

    /// <summary>What was seen, each folder before what is in it.</summary>
    public IReadOnlyList<LocalNode> Nodes => _nodes;

    /// <summary>
    /// How much could not be found out: folders that could not be listed, and items that are gone from where they were but
    /// may be in one of those. Nothing of it counts as deleted.
    /// </summary>
    public int Uncertain { get; private set; }

    /// <summary>What is no longer anywhere on this computer. For a folder, only the folder itself is listed.</summary>
    public IReadOnlyList<SyncedItem> Missing => _missing;

    public bool HasChanges => _missing.Count > 0 || _nodes.Any(node => node.IsNew || node.IsMoved || node.IsChanged);

    /// <summary>Looks through the folder.</summary>
    /// <param name="local">The folder on this computer.</param>
    /// <param name="synced">What both sides last agreed on.</param>
    /// <param name="folders">The folders in which something may have changed, or null for all of them.</param>
    /// <param name="ignored">What to leave out of what is new. Nothing when null.</param>
    public static LocalScan Run(ILocalFolder local, SyncedTree synced, IReadOnlyCollection<string>? folders, IgnoreRules? ignored = null)
    {
        LocalScan scan = new(synced, ignored ?? IgnoreRules.None);

        if (!local.IsListed(string.Empty))
        {
            return scan;
        }

        scan.Walk(local, folders);

        if (folders is not null && scan._missing.Count > 0)
        {
            // Something is gone from one folder. Before that counts as a deletion, every other folder has to be
            // looked at, because it may only have been moved there.
            scan = new LocalScan(synced, scan._ignored);
            scan.Walk(local, null);
        }

        return scan;
    }

    /// <summary>The item with a key, or null when it was not seen. It may still be in a folder that was not looked at.</summary>
    public LocalNode? Find(long key) => _byKey.GetValueOrDefault(key);

    /// <summary>Where an item is on this computer now, or null when it is gone.</summary>
    public string? PathOf(long key)
    {
        if (key == SyncedTree.Top)
        {
            return string.Empty;
        }

        if (_byKey.TryGetValue(key, out LocalNode? node))
        {
            return node.Path;
        }

        // Not looked at, so it is where it was, unless a folder around it moved or is gone.
        return !_missingKeys.Contains(key) && _synced.Find(key) is { } item && PathOf(item.Parent) is { } folder
            ? LibraryTree.Join(folder, item.Name)
            : null;
    }

    /// <summary>Where something that is gone was, in words for a person: by the last known name when its folder is gone too.</summary>
    public string PlaceOf(SyncedItem gone) =>
        PathOf(gone.Parent) is { } folder ? LibraryTree.Join(folder, gone.Name) : _synced.PathOf(gone.Key) ?? gone.Name;

    /// <summary>What was seen in a place, ignoring capital letters, or null.</summary>
    public LocalNode? FindAt(string path) => _nodes.Find(node => node.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether something was in a place when it was looked at that the server does not know there. Quick, for asking about
    /// thousands of places.
    /// </summary>
    public bool HasOwnAt(string path)
    {
        _own ??= _nodes.Where(node => node.IsNew || node.IsMoved || node.Item.Kind == LocalKind.Link).Select(node => node.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _own.Contains(path);
    }

    /// <summary>Whether what is in a place is left out, so that nothing else can be there.</summary>
    public bool IsLeftOut(string path) => _leftOut.Contains(path);

    /// <summary>Notes that an item was moved after the scan.</summary>
    public void Moved(SyncedItem after)
    {
        if (_byKey.TryGetValue(after.Key, out LocalNode? node))
        {
            node.Parent = NodeFor(after.Parent);
            node.Item = node.Item with { Name = after.Name };
            node.Synced = after;
        }
    }

    /// <summary>A known folder, also when it was not looked at and so is still where it was.</summary>
    public LocalNode NodeFor(long folder)
    {
        if (_byKey.TryGetValue(folder, out LocalNode? node))
        {
            return node;
        }

        SyncedItem item = _synced.Find(folder)!;
        LocalNode made = new(NodeFor(item.Parent), new LocalItem(item.Name, LocalKind.Folder)) { Synced = item };
        _byKey.Add(folder, made);
        return made;
    }

    private void Walk(ILocalFolder local, IReadOnlyCollection<string>? folders)
    {
        HashSet<string>? wanted = folders is null ? null : WithFoldersAround(folders);
        LocalNode top = new(null, new LocalItem(string.Empty, LocalKind.Folder));
        _byKey.Add(SyncedTree.Top, top);
        Queue<LocalNode> unread = new([top]);
        List<(LocalNode Folder, IReadOnlyList<SyncedItem> Known, List<LocalNode> Unknown)> read = [];

        while (unread.TryDequeue(out LocalNode? folder))
        {
            IReadOnlyList<SyncedItem> known = folder.Key is { } key ? _synced.ChildrenOf(key) : [];
            List<LocalNode> unknown = [];

            if (!TryRead(local, folder, known, out IReadOnlyList<LocalItem> items))
            {
                Uncertain++;
                continue;
            }

            foreach (LocalItem item in items)
            {
                LocalNode node = new(folder, item) { Synced = Recognise(item) };

                if (node.Synced is not null)
                {
                    _byKey.Add(node.Synced.Key, node);
                }
                else if (item.Kind == LocalKind.File ? !LocalNames.IsToBeSent(item.Name) : !LocalNames.IsUsable(item.Name))
                {
                    continue;
                }
                else if (item.Key is null && item.Kind != LocalKind.Link && _ignored.Matches(node.Path, node.IsFolder))
                {
                    // Something that was synced before carries a key, and goes on being synced.
                    _leftOut.Add(node.Path);
                    continue;
                }
                else
                {
                    unknown.Add(node);
                }

                _nodes.Add(node);

                // What is in a new folder is new too. In a known one there is only something to see if it was named.
                if (node.IsFolder && item.IsListed && (node.Synced is null || wanted is null || wanted.Contains(node.Path)))
                {
                    unread.Enqueue(node);
                }
            }

            read.Add((folder, known, unknown));
        }

        List<SyncedItem> away = [];

        foreach ((LocalNode _, IReadOnlyList<SyncedItem> known, List<LocalNode> unknown) in read)
        {
            foreach (SyncedItem gone in known.Where(child => !_byKey.ContainsKey(child.Key)))
            {
                // Many programs save by writing a new file and giving it the old one's name. A link in the place of
                // something is left alone, together with what it replaced.
                LocalNode? replacement = unknown.Find(node =>
                    node.Item.Name == gone.Name
                    && node.Synced is null
                    && (node.Item.Kind == LocalKind.Link || (node.Item.Kind == LocalKind.File && !gone.IsFolder)));

                if (replacement is not null)
                {
                    replacement.Synced = gone;
                    _byKey.Add(gone.Key, replacement);
                }
                else
                {
                    _missingKeys.Add(gone.Key);
                    away.Add(gone);
                }
            }
        }

        if (Uncertain == 0)
        {
            _missing.AddRange(away);
        }
        else
        {
            Uncertain += away.Count;
        }
    }

    /// <summary>
    /// Lists a folder. One that cannot be listed, because of its rights or because it is just being moved, is taken to
    /// be as it was. Without the library's own folder there is nothing to go by.
    /// </summary>
    private static bool TryRead(ILocalFolder local, LocalNode folder, IReadOnlyList<SyncedItem> known, out IReadOnlyList<LocalItem> items)
    {
        try
        {
            items = local.Read(folder.Path, ByName(known));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && folder.Parent is not null)
        {
            items = [];
            return false;
        }
    }

    /// <summary>
    /// What may be found under each name. Something that was deleted here can still be known by the name that something
    /// else has by now, and then neither is expected.
    /// </summary>
    private static Dictionary<string, SyncedItem> ByName(IReadOnlyList<SyncedItem> known) => known
        .GroupBy(child => child.Name, StringComparer.OrdinalIgnoreCase)
        .Where(group => group.Count() == 1)
        .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);

    private SyncedItem? Recognise(LocalItem item) =>
        item.Key is { } key
        && !_byKey.ContainsKey(key)
        && _synced.Find(key) is { } known
        && known.IsFolder == (item.Kind == LocalKind.Folder)
            ? known
            : null;

    private static HashSet<string> WithFoldersAround(IReadOnlyCollection<string> folders)
    {
        HashSet<string> all = new(StringComparer.OrdinalIgnoreCase);

        foreach (string folder in folders)
        {
            for (string path = folder; path.Length > 0 && all.Add(path); path = path.LastIndexOf('/') is >= 0 and int slash ? path[..slash] : string.Empty)
            {
            }
        }

        return all;
    }
}

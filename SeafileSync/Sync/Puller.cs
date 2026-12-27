using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>How bringing in the server's changes ended.</summary>
/// <param name="Made">How many changes were made here.</param>
/// <param name="Waiting">
/// How many could not be made yet, or have to wait until this computer's own changes are sent. What a link stands in the
/// way of is not among them, because it never will be made.
/// </param>
/// <param name="MovedFolders">Whether folders have other paths than before.</param>
internal sealed record PullResult(int Made, int Waiting, bool MovedFolders)
{
    /// <summary>The paths of folders that got a file from another folder.</summary>
    public IReadOnlyCollection<string> MovedInto { get; init; } = [];

    /// <summary>How many files are still to be downloaded before they can be put in place.</summary>
    public int Coming { get; init; }

    /// <summary>How many files are to be deleted here, when that is so many that someone has to agree first.</summary>
    public int HeldRemovals { get; init; }
}

/// <summary>
/// Makes the changes here that were made on the server. Anything that was also changed here is left for
/// <see cref="Pusher"/>, which decides what happens to both.
/// </summary>
/// <param name="tree">Reads the library's folders.</param>
/// <param name="synced">What both sides last agreed on.</param>
/// <param name="local">The folder on this computer.</param>
/// <param name="scan">What changed here.</param>
/// <param name="nameCopy">Makes up a name for a second copy, given the first one's and whether a name is taken.</param>
/// <param name="contents">Brings contents here, for an ordinary folder. Null in a drive, which shows files without them.</param>
/// <param name="removals">Decides which deletions have to be agreed to first. Null when none has.</param>
internal sealed class Puller(
    LibraryTree tree,
    SyncedTree synced,
    ILocalFolder local,
    LocalScan scan,
    Func<string, Func<string, bool>, string> nameCopy,
    IArrivingContents? contents = null,
    DeletionGuard? removals = null)
{
    private static readonly Dictionary<string, SyncedItem> NothingKnown = [];

    private enum Outcome
    {
        Done,
        Waiting,

        /// <summary>A link or something that is not synced has the place, and those are never touched.</summary>
        LeftOut,

        /// <summary>Its contents are not here yet.</summary>
        Coming,
    }

    /// <summary>The folders that were compared, with the stored folder each will match once everything is made.</summary>
    private readonly Dictionary<long, string> _compared = [];

    /// <summary>The folders in which something is still different.</summary>
    private readonly HashSet<long> _different = [];

    private readonly HashSet<string> _touched = [];

    /// <summary>New folders whose place a link has. What is in them on the server stays there.</summary>
    private readonly HashSet<long> _leftOutFolders = [];

    /// <summary>What the server has in another place now, by key.</summary>
    private HashSet<long> _onTheirWay = [];

    private bool _movedFolders;

    /// <summary>The keys of folders that got a file from another folder.</summary>
    private readonly HashSet<long> _movedInto = [];
    private int _coming;
    private int _heldRemovals;

    /// <summary>How many files were deleted here without anyone having been asked.</summary>
    private int _removedFiles;

    /// <summary>Whether someone agreed to the deletion that is being made.</summary>
    private bool _isAgreed;

    /// <summary>Brings the folder up to a state of the library.</summary>
    /// <param name="rootId">The library's top folder in that state.</param>
    /// <param name="cancellation">Stops it. What was made stays, and the next time makes the rest.</param>
    public async Task<PullResult> RunAsync(string rootId, CancellationToken cancellation)
    {
        contents?.BeginLook();

        if (synced.RootId is null || !local.IsListed(string.Empty))
        {
            // Nothing is shown yet, so there is nothing to change.
            synced.ReplaceChildren(SyncedTree.Top, []);
            synced.RootId = rootId;
            return new PullResult(0, 0, false);
        }

        if (synced.RootId == rootId)
        {
            return new PullResult(0, 0, false);
        }

        IReadOnlyList<RemoteChange> changes = HoldRemovals(await CompareAsync(rootId, cancellation).ConfigureAwait(false));

        _onTheirWay = [.. changes.OfType<ItemMoved>().Select(move => move.Item.Key)];

        // From the first change to the last, the folders match no state of the library at all.
        synced.InTransaction(() =>
        {
            foreach (long folder in _compared.Keys)
            {
                synced.SetFolderId(folder, SyncedTree.Incomplete);
            }
        });

        (int made, int waiting) = Apply(changes, cancellation);
        Complete();
        local.Finish(_touched);
        removals?.Pass(_removedFiles);
        return new PullResult(made, waiting, _movedFolders)
        {
            MovedInto = [.. _movedInto.Select(synced.PathOf).OfType<string>()],
            Coming = _coming,
            HeldRemovals = _heldRemovals,
        };
    }

    /// <summary>
    /// Leaves out what is to be deleted here when it is so much that someone has to agree first, or when nothing would be
    /// left. The rest is made all the same.
    /// </summary>
    private IReadOnlyList<RemoteChange> HoldRemovals(IReadOnlyList<RemoteChange> changes)
    {
        if (removals is null)
        {
            return changes;
        }

        HashSet<long> moved = [.. changes.OfType<ItemMoved>().Select(move => move.Item.Key)];
        ItemRemoved[] asked = [.. changes.OfType<ItemRemoved>().Where(change => !removals.IsAllowed(change.Item.Key))];
        int files = asked.Sum(change => CountFiles(change.Item, moved));
        bool isEmptying = files > 0 && files == synced.CountFiles() && !changes.Any(change => change is ItemAdded { Item.IsFolder: false });

        // Once asked, the question stays until it is answered, also when a single file has come since.
        HashSet<long> held = [.. removals.Held];

        if (files <= removals.Allowance && !isEmptying && !(files > 0 && asked.Any(change => held.Contains(change.Item.Key))))
        {
            removals.Hold([]);
            return changes;
        }

        _heldRemovals = files;
        _different.UnionWith(asked.Select(change => change.Item.Parent));
        removals.Hold(asked.Select(change => change.Item.Key));
        return [.. changes.Except(asked, ReferenceEqualityComparer.Instance).Cast<RemoteChange>()];
    }

    /// <summary>Counts the files in something that is to be deleted, without those that only move out of it.</summary>
    private int CountFiles(SyncedItem item, HashSet<long> moved) =>
        moved.Contains(item.Key) ? 0 : item.IsFolder ? synced.ChildrenOf(item.Key).Sum(child => CountFiles(child, moved)) : 1;

    /// <summary>
    /// Works out what changed. Folders whose ID is the same are skipped without being fetched, so the work depends on
    /// how much changed and not on the size of the library.
    /// </summary>
    private async Task<IReadOnlyList<RemoteChange>> CompareAsync(string rootId, CancellationToken cancellation)
    {
        List<RemoteChange> changes = [];
        List<(long Key, string Id)> level = [(SyncedTree.Top, rootId)];

        // One level of folders at a time, so that a whole level is fetched in a single request.
        while (level.Count > 0)
        {
            await tree.FetchAsync(level.Select(folder => folder.Id), cancellation).ConfigureAwait(false);
            List<(long Key, string Id)> next = [];

            foreach ((long key, string id) in level)
            {
                _compared.Add(key, id);
                FolderView now = await tree.ViewAsync(id, string.Empty, cancellation).ConfigureAwait(false);

                foreach (RemoteChange change in RemoteChange.PairCapitals([.. RemoteChange.Between(key, synced.ChildrenOf(key), now)], IsShown))
                {
                    changes.Add(change);
                    (SyncedItem Folder, FolderEntry After)? kept = change switch
                    {
                        ItemChanged { Item.IsFolder: true } changed => (changed.Item, changed.After),
                        ItemMoved moved => (moved.Item, moved.After),
                        _ => null,
                    };

                    if (kept is var (folder, after) && folder.Entry.Id != after.Id && IsShown(folder))
                    {
                        next.Add((folder.Key, after.Id));
                    }
                }
            }

            level = next;
        }

        return contents is null
            ? RemoteChange.PairMoves(changes)
            : await new ExpandedChanges(tree, synced).FindAsync(changes, _compared, cancellation).ConfigureAwait(false);
    }

    /// <summary>Whether a folder is here with what is in it, so that this can be compared.</summary>
    private bool IsShown(SyncedItem folder) => scan.PathOf(folder.Key) is { } path && local.IsListed(path);

    /// <summary>
    /// Makes the changes in an order in which each is possible: nothing goes where something else still is, and no
    /// folder is removed before what moves out of it.
    /// </summary>
    private (int Made, int Waiting) Apply(IReadOnlyList<RemoteChange> changes, CancellationToken cancellation)
    {
        List<RemoteChange> left = [.. changes.OrderBy(change => change is ItemMoved ? 0 : change is ItemRemoved ? 1 : 2)];
        int made = 0;
        int waiting = 0;

        while (left.Count > 0)
        {
            Obstacles obstacles = new(synced, left);
            List<RemoteChange> blocked = [];

            foreach (RemoteChange change in left)
            {
                cancellation.ThrowIfCancellationRequested();

                if (obstacles.Block(change))
                {
                    blocked.Add(change);
                    continue;
                }

                Outcome outcome = Make(change);
                made += outcome == Outcome.Done ? 1 : 0;
                waiting += outcome == Outcome.Waiting ? 1 : 0;
                _coming += outcome == Outcome.Coming ? 1 : 0;

                if (outcome != Outcome.Done)
                {
                    _different.UnionWith(FoldersOf(change));
                }

                obstacles.Settled(change);
            }

            // Two items that swapped names block each other for ever. Showing them anew gets around that.
            left = blocked.Count < left.Count
                ? blocked
                : [.. blocked.OfType<ItemMoved>().Select(move => new ItemRemoved(move.Item)), .. blocked.OfType<ItemMoved>().Select(move => new ItemAdded(move.ToFolder, move.After)), .. blocked.Where(change => change is not ItemMoved)];
        }

        return (made, waiting);
    }

    private Outcome Make(RemoteChange change)
    {
        Outcome outcome;

        try
        {
            _isAgreed = change is ItemRemoved { Item.Key: { } key } && removals?.IsAllowed(key) == true;
            outcome = change switch
            {
                ItemAdded added => Add(added),
                ItemRemoved removed => Remove(removed.Item),
                ItemChanged changed => Change(changed),
                ItemMoved moved => Move(moved),
                _ => throw new InvalidOperationException($"Unknown change {change.GetType().Name}."),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // One folder that cannot be looked into holds up only what is in it.
            outcome = Outcome.Waiting;
        }

        if (outcome == Outcome.Done)
        {
            _touched.UnionWith(FoldersOf(change).Select(scan.PathOf).OfType<string>());
        }

        return outcome;
    }

    private Outcome Add(ItemAdded added)
    {
        SyncedItem item = new(added.Key, added.Folder, added.Item);
        Outcome outcome = _leftOutFolders.Contains(added.Folder) ? Outcome.LeftOut : Add(item);

        if (outcome == Outcome.LeftOut && item.IsFolder)
        {
            _leftOutFolders.Add(item.Key);
        }

        return outcome;
    }

    private Outcome Add(SyncedItem item)
    {
        if (scan.PathOf(item.Parent) is not { } folder)
        {
            return Outcome.Waiting;
        }

        string path = LibraryTree.Join(folder, item.Name);

        if (contents is not null && !item.IsFolder)
        {
            // Most often this computer has something new with the same name. Pusher finds out whether it is the same, and
            // until then it would be a waste to download it.
            if (scan.HasOwnAt(path) || scan.IsLeftOut(path))
            {
                return OutcomeWhenTaken(path);
            }

            if (!contents.IsHere(path, item.Entry))
            {
                return Outcome.Coming;
            }
        }

        if (!local.Add(folder, item) && !(item.IsFolder && StepsAside(path) && local.Add(folder, item)))
        {
            return OutcomeWhenTaken(path);
        }

        // What is in a folder that was followed is made on its own, and only after that does the folder match.
        synced.Save(WithoutId(item, _compared.ContainsKey(item.Key) || contents is not null));

        // One that was to be moved and is made anew instead was not followed. An ordinary folder has to have everything that
        // is in it, so the next round does that.
        return item.IsFolder && contents is not null && !_compared.ContainsKey(item.Key) ? Outcome.Waiting : Outcome.Done;
    }

    private Outcome Change(ItemChanged changed)
    {
        SyncedItem before = changed.Item;
        SyncedItem after = before with { Entry = changed.After };

        if (scan.Find(before.Key)?.Item.Kind == LocalKind.Link)
        {
            return Outcome.LeftOut;
        }

        Claim(before.Key);

        if (scan.PathOf(before.Key) is not { } path || (scan.Find(before.Key)?.IsChanged ?? false))
        {
            return Outcome.Waiting;
        }

        if (contents is not null && !after.IsFolder && after.Entry.Id != before.Entry.Id && !contents.IsHere(path, after.Entry))
        {
            return Outcome.Coming;
        }

        if (!local.Change(path, before, after))
        {
            return Outcome.Waiting;
        }

        // What is in a folder is compared on its own, and only once that is made does the folder match.
        synced.Save(WithoutId(after, _compared.ContainsKey(before.Key)));
        return Outcome.Done;
    }

    private Outcome Move(ItemMoved moved)
    {
        SyncedItem wanted = moved.Item with { Parent = moved.ToFolder, Entry = moved.After };

        // Another date is a change of its own, made once the move is written down. If a program opens the file in between, only
        // the date has to wait. The file would otherwise be looked for in its old place from then on.
        SyncedItem after = wanted.IsFolder ? wanted : wanted with { Entry = wanted.Entry with { Modified = moved.Item.Entry.Modified } };

        if (!Uncross(after) || !MoveHere(after))
        {
            return scan.PathOf(moved.ToFolder) is { } folder ? OutcomeWhenTaken(LibraryTree.Join(folder, after.Name)) : Outcome.Waiting;
        }

        synced.InTransaction(() =>
        {
            // The folder it leaves can be one that is about to be removed. Should that be interrupted and the folder come back
            // on the server, it must not pass for the same, or the item would stay missing in it.
            synced.MarkIncomplete(moved.Item.Parent);
            synced.Save(WithoutId(after, _compared.ContainsKey(after.Key)));
        });
        return after == wanted ? Outcome.Done : Change(new ItemChanged(after, wanted.Entry));
    }

    /// <summary>A folder's record, saying that it does not match the server when what is in it is still to be compared.</summary>
    private static SyncedItem WithoutId(SyncedItem item, bool isIncomplete) =>
        item.IsFolder && isIncomplete ? item with { Entry = item.Entry with { Id = SyncedTree.Incomplete } } : item;

    /// <summary>
    /// Moves an item to where it belongs from now on. Something that was added or moved into that place here steps aside,
    /// or both sides would wait for each other for ever.
    /// </summary>
    private bool MoveHere(SyncedItem after)
    {
        Claim(after.Key);

        for (bool hasRoom = false; ; hasRoom = true)
        {
            // Making room can have moved the item itself, so its path is looked up each time.
            if (scan.PathOf(after.Key) is not { } from || scan.PathOf(after.Parent) is not { } folder)
            {
                return false;
            }

            string to = LibraryTree.Join(folder, after.Name);

            if (local.Move(from, to, after))
            {
                scan.Moved(after);
                _movedFolders |= after.IsFolder;
                _movedInto.Add(after.Parent);
                return true;
            }

            if (hasRoom || !MakeRoom(to))
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Has a file that took an item's place say that it is that item. Until it does, it says that it is another one, and
    /// nothing is changed, moved or removed that is not what it says.
    /// </summary>
    private void Claim(long key)
    {
        if (scan.Find(key) is { Item.Key: { } carried, Synced: { } known } node && carried != key && local.Settle(node.Path, known, null, carried))
        {
            node.Item = node.Item with { Key = key };
        }
    }

    /// <summary>
    /// Gives another name to something that was moved here into the place of a new folder, while on the server it went
    /// elsewhere. It may have gone into that very folder, and then the two would wait for each other for ever.
    /// </summary>
    private bool StepsAside(string path) => scan.FindAt(path)?.Key is { } key && _onTheirWay.Contains(key) && MakeRoom(path);

    /// <summary>Gives another name to something that the server does not know in this place.</summary>
    private bool MakeRoom(string path)
    {
        if (scan.FindAt(path) is not { } node || !(node.IsNew || node.IsMoved))
        {
            return false;
        }

        HashSet<string> names = new(local.Read(node.Parent!.Path, NothingKnown).Select(item => item.Name), StringComparer.OrdinalIgnoreCase);
        string name = nameCopy(node.Item.Name, names.Contains);

        if (!local.Rename(path, name))
        {
            return false;
        }

        scan.Renamed(node, name);
        _movedFolders |= node.IsFolder;
        return true;
    }

    /// <summary>
    /// Makes it possible to move a folder into another one that was moved into it here. The move here is undone, since
    /// only one of the two can be.
    /// </summary>
    private bool Uncross(SyncedItem after)
    {
        while (after.IsFolder && scan.PathOf(after.Parent) is not null && MovedInto(after) is { } inside)
        {
            if (!MoveHere(inside.Synced!))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The outermost folder that was moved here from elsewhere into the item and leads to where the item goes.</summary>
    private LocalNode? MovedInto(SyncedItem after)
    {
        LocalNode? moved = null;

        for (LocalNode? current = scan.NodeFor(after.Parent); current is not null; current = current.Parent)
        {
            if (current.Key == after.Key)
            {
                return moved;
            }

            moved = current.Parent is not null && current.IsMoved ? current : moved;
        }

        return null;
    }

    private Outcome OutcomeWhenTaken(string path) =>
        scan.IsLeftOut(path) || scan.FindAt(path)?.Item.Kind == LocalKind.Link ? Outcome.LeftOut : Outcome.Waiting;

    /// <summary>
    /// Takes away something that is gone from the server. What was changed, added or put somewhere else here in the
    /// meantime stays, and counts as new from then on.
    /// </summary>
    private Outcome Remove(SyncedItem item)
    {
        Claim(item.Key);
        LocalNode? here = scan.Find(item.Key);

        // A folder that was never opened has nothing of its own in it, so another name is no reason to keep it.
        bool isMoved = here is { IsMoved: true } and not { IsFolder: true, Item.IsListed: false };

        if (scan.PathOf(item.Key) is not { } path || isMoved || here is { IsChanged: true } or { Item.Kind: LocalKind.Link })
        {
            synced.InTransaction(() =>
            {
                if (isMoved)
                {
                    NoteOutlived(item);
                }

                synced.Remove(item.Key);
            });
            return Outcome.Done;
        }

        if (item.IsFolder && local.IsListed(path))
        {
            Outcome inside = Outcome.Done;

            // From here on the folder is not what the server had. Should it come back there before all of it is gone here,
            // it must not pass for the same, or what is already gone would stay missing.
            synced.SetFolderId(item.Key, SyncedTree.Incomplete);

            foreach (SyncedItem child in synced.ChildrenOf(item.Key))
            {
                if (Remove(child) == Outcome.Waiting)
                {
                    inside = Outcome.Waiting;
                }
            }

            if (inside == Outcome.Waiting)
            {
                return Outcome.Waiting;
            }

            if (local.Read(path, NothingKnown).Any(left => left.Kind != LocalKind.File || !LocalNames.IsLeftover(left.Name)))
            {
                synced.Remove(item.Key);
                return Outcome.Done;
            }
        }

        if (!local.Remove(path, item))
        {
            return Outcome.Waiting;
        }

        _removedFiles += item.IsFolder || _isAgreed ? 0 : 1;
        synced.Remove(item.Key);
        return Outcome.Done;
    }

    /// <summary>
    /// Notes that something stays although the server deleted it, because it had another name or place here. Without this,
    /// its files would pass for old versions of others that have their names by now, and be replaced by them.
    /// </summary>
    private void NoteOutlived(SyncedItem item)
    {
        if (!item.IsFolder)
        {
            synced.Mark(item.Key, ItemMark.Outlived);
        }

        foreach (SyncedItem child in item.IsFolder ? synced.ChildrenOf(item.Key) : [])
        {
            NoteOutlived(child);
        }
    }

    /// <summary>Records which folders now match the server, leaving out those around something that does not.</summary>
    private void Complete() => synced.InTransaction(() =>
    {
        foreach (long folder in _different.ToArray())
        {
            for (long current = folder; current != SyncedTree.Top && synced.Find(current) is { } item; current = item.Parent)
            {
                _different.Add(item.Parent);
            }
        }

        foreach ((long folder, string id) in _compared.Where(folder => !_different.Contains(folder.Key)))
        {
            synced.SetFolderId(folder, id);
        }
    });

    private static IEnumerable<long> FoldersOf(RemoteChange change) => change switch
    {
        ItemAdded added => [added.Folder],
        ItemRemoved removed => [removed.Item.Parent],
        ItemChanged changed => [changed.Item.Parent],
        ItemMoved moved => [moved.Item.Parent, moved.ToFolder],
        _ => [],
    };

    /// <summary>Which of the changes still to be made stand in the way of others.</summary>
    private sealed class Obstacles
    {
        private readonly SyncedTree _synced;

        /// <summary>Places that something is still to leave.</summary>
        private readonly HashSet<(long Folder, string Name)> _occupied = [];

        /// <summary>New folders that are still to be made. Nothing can be put into them before.</summary>
        private readonly HashSet<long> _comingFolders = [];

        /// <summary>For each folder, how many items are still to move out from somewhere below it.</summary>
        private readonly Dictionary<long, int> _leaving = [];

        public Obstacles(SyncedTree synced, IEnumerable<RemoteChange> changes)
        {
            _synced = synced;

            foreach (RemoteChange change in changes)
            {
                Count(change, 1);
            }
        }

        public bool Block(RemoteChange change) => change switch
        {
            ItemAdded added => _comingFolders.Contains(added.Folder) || _occupied.Contains(Place(added.Folder, added.Item.Name)),
            ItemRemoved removed => _leaving.GetValueOrDefault(removed.Item.Key) > 0,
            ItemMoved moved => _comingFolders.Contains(moved.ToFolder) || IsInTheWay(moved) || Around(moved.ToFolder).Contains(moved.Item.Key),
            _ => false,
        };

        /// <summary>Notes that a change no longer stands in the way, whether it could be made or not.</summary>
        public void Settled(RemoteChange change) => Count(change, -1);

        private bool IsInTheWay(ItemMoved moved)
        {
            (long, string) target = Place(moved.ToFolder, moved.After.Name);
            return target != Place(moved.Item.Parent, moved.Item.Name) && _occupied.Contains(target);
        }

        private void Count(RemoteChange change, int by)
        {
            if (change is ItemAdded { Item.IsFolder: true } added)
            {
                _ = by > 0 ? _comingFolders.Add(added.Key) : _comingFolders.Remove(added.Key);
            }
            else if ((change as ItemRemoved)?.Item is { } removed)
            {
                Occupy(removed, by);
            }
            else if (change is ItemMoved moved)
            {
                Occupy(moved.Item, by);

                foreach (long folder in Around(moved.Item.Parent))
                {
                    _leaving[folder] = _leaving.GetValueOrDefault(folder) + by;
                }
            }
        }

        private void Occupy(SyncedItem item, int by)
        {
            if (by > 0)
            {
                _occupied.Add(Place(item.Parent, item.Name));
            }
            else
            {
                _occupied.Remove(Place(item.Parent, item.Name));
            }
        }

        /// <summary>A folder and every folder around it.</summary>
        private IEnumerable<long> Around(long folder)
        {
            for (long current = folder; current != SyncedTree.Top && _synced.Find(current) is { } item; current = item.Parent)
            {
                yield return current;
            }
        }

        private static (long Folder, string Name) Place(long folder, string name) => (folder, name.ToUpperInvariant());
    }
}

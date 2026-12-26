using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>One difference between what was last the same on both sides and what the server has now.</summary>
public abstract record RemoteChange
{
    /// <summary>Lists the differences directly inside one folder.</summary>
    /// <param name="folder">The folder's key.</param>
    /// <param name="before">What was in it.</param>
    /// <param name="after">What the server has in it now.</param>
    public static IEnumerable<RemoteChange> Between(long folder, IReadOnlyList<SyncedItem> before, FolderView after)
    {
        HashSet<string> kept = [];

        // Two items can be known by one name: one that is still to be deleted here, and a second copy that was saved
        // under the name it leaves. Whichever has the server's contents is the one that is there.
        foreach (SyncedItem old in before.OrderBy(item => after.Items.GetValueOrDefault(item.Name)?.Id != item.Entry.Id))
        {
            // A name that only changed its capitals counts as removed and added, which pairs up as a move. A file that
            // became a folder, or the other way round, is a different thing with the same name.
            if (!after.Items.TryGetValue(old.Name, out FolderEntry? now) || now.Name != old.Name || now.IsFolder != old.IsFolder || !kept.Add(old.Name))
            {
                yield return new ItemRemoved(old);
                continue;
            }

            if (now != old.Entry)
            {
                yield return new ItemChanged(old, now);
            }
        }

        foreach (FolderEntry now in after.Items.Values.Where(now => !kept.Contains(now.Name)))
        {
            yield return new ItemAdded(folder, now);
        }
    }

    /// <summary>
    /// Recognises folders of which only the capital letters in the name changed, whatever else changed in them. As a deletion
    /// and a new folder, the two would stand in each other's way, because here both have the same name.
    /// </summary>
    /// <param name="changes">The differences directly inside one folder.</param>
    /// <param name="isShown">Whether a folder is here with what is in it. Any other holds nothing worth keeping.</param>
    public static IReadOnlyList<RemoteChange> PairCapitals(IReadOnlyCollection<RemoteChange> changes, Func<SyncedItem, bool> isShown)
    {
        Dictionary<string, ItemRemoved> removed = new(StringComparer.OrdinalIgnoreCase);

        foreach (ItemRemoved change in changes.OfType<ItemRemoved>().Where(change => change.Item.IsFolder))
        {
            removed.TryAdd(change.Item.Name, change);
        }

        HashSet<RemoteChange> replaced = new(ReferenceEqualityComparer.Instance);
        List<RemoteChange> moves = [];

        foreach (ItemAdded added in changes.OfType<ItemAdded>().Where(change => change.Item.IsFolder))
        {
            if (removed.TryGetValue(added.Item.Name, out ItemRemoved? source) && isShown(source.Item) && replaced.Add(source))
            {
                replaced.Add(added);
                moves.Add(new ItemMoved(source.Item, added.Folder, added.Item));
            }
        }

        return [.. moves, .. changes.Where(change => !replaced.Contains(change))];
    }

    /// <summary>
    /// Recognises renamed and moved items: one that disappeared and one that appeared with the same contents. Moving
    /// what is already on the computer keeps files that were downloaded, instead of fetching them again.
    /// </summary>
    public static IReadOnlyList<RemoteChange> PairMoves(IReadOnlyCollection<RemoteChange> changes)
    {
        // Everything empty has the same ID, and a folder shown only in part has none that means anything.
        Dictionary<(string Id, bool IsFolder), List<ItemRemoved>> removed = changes
            .OfType<ItemRemoved>()
            .Where(change => change.Item.Entry.Id is not (ObjectId.Empty or SyncedTree.Incomplete))
            .GroupBy(change => (change.Item.Entry.Id, change.Item.IsFolder))
            .ToDictionary(group => group.Key, group => group.ToList());

        HashSet<RemoteChange> replaced = new(ReferenceEqualityComparer.Instance);
        List<RemoteChange> moves = [];

        foreach (ItemAdded added in changes.OfType<ItemAdded>())
        {
            if (!removed.TryGetValue((added.Item.Id, added.Item.IsFolder), out List<ItemRemoved>? sources) || sources.Count == 0)
            {
                continue;
            }

            // Several copies may have the same contents; one that kept its name is the likeliest origin.
            ItemRemoved source = sources.Find(candidate => candidate.Item.Name == added.Item.Name) ?? sources[0];
            sources.Remove(source);
            replaced.Add(source);
            replaced.Add(added);
            moves.Add(new ItemMoved(source.Item, added.Folder, added.Item));
        }

        return [.. moves, .. changes.Where(change => !replaced.Contains(change))];
    }
}

/// <param name="Folder">The key of the folder it is in.</param>
/// <param name="Item">The new item.</param>
public sealed record ItemAdded(long Folder, FolderEntry Item) : RemoteChange
{
    /// <summary>The key it gets here. What is in a new folder refers to that before the folder is made.</summary>
    public long Key { get; init; } = SyncedTree.NewKey();
}

public sealed record ItemRemoved(SyncedItem Item) : RemoteChange;

/// <summary>The item kept its name and place, but its contents or date changed.</summary>
public sealed record ItemChanged(SyncedItem Item, FolderEntry After) : RemoteChange;

/// <summary>
/// The same contents are now in another folder, under another name, or both. What is in a folder can have changed too when
/// only the capital letters of its name did; that is then compared on its own.
/// </summary>
/// <param name="Item">The item as it was.</param>
/// <param name="ToFolder">The key of the folder it is in now.</param>
/// <param name="After">What it is there.</param>
public sealed record ItemMoved(SyncedItem Item, long ToFolder, FolderEntry After) : RemoteChange;

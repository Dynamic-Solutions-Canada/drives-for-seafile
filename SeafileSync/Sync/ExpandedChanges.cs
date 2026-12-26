using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>
/// The server's changes for an ordinary folder, which has to have everything at once: a new folder is followed into, down to
/// each file in it. Every new file is looked for among those that are gone, so that moving a thousand pictures into a new
/// folder on one computer does not download a thousand pictures on the next.
/// </summary>
/// <param name="tree">Reads the library's folders.</param>
/// <param name="synced">What both sides last agreed on.</param>
internal sealed class ExpandedChanges(LibraryTree tree, SyncedTree synced)
{
    /// <summary>What is gone from its place, also inside folders that are gone, by contents.</summary>
    private readonly Dictionary<(string Id, bool IsFolder), List<SyncedItem>> _gone = [];

    /// <summary>What was found to have moved.</summary>
    private readonly HashSet<long> _taken = [];

    /// <summary>The folders out of which something moved.</summary>
    private readonly HashSet<long> _partly = [];

    /// <summary>Follows new folders, and finds out what only moved.</summary>
    /// <param name="changes">The changes in the folders that both sides had.</param>
    /// <param name="compared">Receives each new folder that is followed, with its record.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    /// <returns>The changes. Each folder comes before what is in it.</returns>
    public async Task<IReadOnlyList<RemoteChange>> FindAsync(IReadOnlyCollection<RemoteChange> changes, Dictionary<long, string> compared, CancellationToken cancellation)
    {
        foreach (ItemRemoved removed in changes.OfType<ItemRemoved>())
        {
            NoteGone(removed.Item);
        }

        List<RemoteChange> moves = [];
        List<ItemAdded> added = [];
        List<ItemAdded> level = [.. changes.OfType<ItemAdded>()];

        while (level.Count > 0)
        {
            List<ItemAdded> followed = [];

            foreach (ItemAdded item in level)
            {
                if (TakeGone(item.Item) is { } source)
                {
                    moves.Add(new ItemMoved(source, item.Folder, item.Item));
                    continue;
                }

                added.Add(item);

                if (item.Item.IsFolder)
                {
                    followed.Add(item);
                }
            }

            // One level of folders at a time, so that a whole level is fetched in a single request.
            await tree.FetchAsync(followed.Select(folder => folder.Item.Id), cancellation).ConfigureAwait(false);
            level = [];

            foreach (ItemAdded folder in followed)
            {
                compared.Add(folder.Key, folder.Item.Id);
                FolderView contents = await tree.ViewAsync(folder.Item.Id, string.Empty, cancellation).ConfigureAwait(false);
                level.AddRange(contents.Items.Values.Select(entry => new ItemAdded(folder.Key, entry)));
            }
        }

        HashSet<long> moved = [.. moves.OfType<ItemMoved>().Select(move => move.Item.Key)];
        return
        [
            .. moves,
            .. changes.Where(change => change is not ItemAdded && !(change is ItemRemoved removed && moved.Contains(removed.Item.Key))),
            .. added,
        ];
    }

    private void NoteGone(SyncedItem item)
    {
        // Everything empty has the same ID, and a folder shown only in part has none that means anything.
        if (item.Entry.Id is not (ObjectId.Empty or SyncedTree.Incomplete))
        {
            (string, bool) contents = (item.Entry.Id, item.IsFolder);

            if (!_gone.TryGetValue(contents, out List<SyncedItem>? same))
            {
                _gone.Add(contents, same = []);
            }

            same.Add(item);
        }

        if (item.IsFolder)
        {
            foreach (SyncedItem child in synced.ChildrenOf(item.Key))
            {
                NoteGone(child);
            }
        }
    }

    /// <summary>
    /// Finds something gone with the same contents. A folder out of which something was taken is not whole any more, and what
    /// is in a folder that moves goes with that. Neither may be taken after that, or something would be missing in the end.
    /// </summary>
    private SyncedItem? TakeGone(FolderEntry item)
    {
        if (!_gone.TryGetValue((item.Id, item.IsFolder), out List<SyncedItem>? same))
        {
            return null;
        }

        SyncedItem[] free = [.. same.Where(IsFree)];
        SyncedItem? source = Array.Find(free, candidate => candidate.Name == item.Name) ?? free.FirstOrDefault();

        if (source is not null)
        {
            _taken.Add(source.Key);
            _partly.UnionWith(Around(source));
        }

        return source;
    }

    private bool IsFree(SyncedItem item) => !_taken.Contains(item.Key) && !_partly.Contains(item.Key) && !Around(item).Any(_taken.Contains);

    /// <summary>The folders around an item, from the inside out.</summary>
    private IEnumerable<long> Around(SyncedItem item)
    {
        for (SyncedItem? folder = synced.Find(item.Parent); folder is not null; folder = synced.Find(folder.Parent))
        {
            yield return folder.Key;
        }
    }
}

using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>
/// Keeps folders that nobody ever looked into from being taken for deleted. Windows takes such a folder for empty, so
/// a program that clears away empty folders removes it by mistake, and it may also have been moved away as a whole
/// while this app was not running. Its files were never on this computer, so deleting them on the server would lose
/// them. Only when someone is known to have meant it does the folder go.
/// </summary>
internal static class UnseenFolders
{
    /// <summary>Has every such folder shown again by the next comparison with the server.</summary>
    /// <param name="tree">Reads the library's folders.</param>
    /// <param name="synced">What both sides last agreed on.</param>
    /// <param name="scan">What is gone from this computer.</param>
    /// <param name="isMeant">Whether someone deleted a folder knowing that it was not empty.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    /// <returns>True when there was any, so that the scan is out of date.</returns>
    public static async Task<bool> PutBackAsync(LibraryTree tree, SyncedTree synced, LocalScan scan, Func<long, bool> isMeant, CancellationToken cancellation)
    {
        bool found = false;

        foreach (SyncedItem gone in scan.Missing.Where(item => !isMeant(item.Key)))
        {
            if (await HasUnseenAsync(tree, synced, scan, gone, cancellation).ConfigureAwait(false))
            {
                Forget(synced, gone);
                found = true;
            }
        }

        return found;
    }

    /// <summary>Forgets an item, so that it counts as new on the server and is shown again.</summary>
    public static void Forget(SyncedTree synced, SyncedItem item) => synced.InTransaction(() =>
    {
        synced.MarkIncomplete(item.Parent);
        synced.Remove(item.Key);
    });

    /// <summary>
    /// Forgets that folders are being listed once they are, or once they are gone for good. An app that was stopped in
    /// between could not do so itself.
    /// </summary>
    public static void ForgetListed(SyncedTree synced, LocalScan scan)
    {
        foreach (long key in synced.MarkedAs(ItemMark.BeingListed).Where(key => scan.Find(key) is { Item.IsListed: true } || synced.Find(key) is null))
        {
            synced.Unmark(key, ItemMark.BeingListed);
        }
    }

    /// <summary>Whether an item is a folder that was never listed here, or has one in it.</summary>
    private static async Task<bool> HasUnseenAsync(LibraryTree tree, SyncedTree synced, LocalScan scan, SyncedItem item, CancellationToken cancellation)
    {
        if (!item.IsFolder || scan.Find(item.Key) is not null)
        {
            return false;
        }

        if (synced.MarkedAs(ItemMark.BeingListed).Contains(item.Key))
        {
            return true;
        }

        IReadOnlyList<SyncedItem> children = synced.ChildrenOf(item.Key);

        foreach (SyncedItem child in children)
        {
            if (await HasUnseenAsync(tree, synced, scan, child, cancellation).ConfigureAwait(false))
            {
                return true;
            }
        }

        // A listed folder can look empty too, when everything in it has a name that Windows cannot show.
        return children.Count == 0
            && item.Entry.Id is not (ObjectId.Empty or SyncedTree.Incomplete)
            && await HasItemsAsync(tree, item.Entry.Id, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether a folder has anything in it that can be shown. A server clears out what no state of the library needs any
    /// more, and then nobody can tell. Showing the folder again does no harm, and waiting for an answer would be for ever.
    /// </summary>
    private static async Task<bool> HasItemsAsync(LibraryTree tree, string id, CancellationToken cancellation)
    {
        try
        {
            return (await tree.ViewAsync(id, string.Empty, cancellation).ConfigureAwait(false)).Items.Count > 0;
        }
        catch (SeafileException e) when (e.Error is SeafileError.NotFound or SeafileError.ServerFault or SeafileError.UnexpectedAnswer)
        {
            return true;
        }
    }
}

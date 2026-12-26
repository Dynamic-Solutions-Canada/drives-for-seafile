using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>
/// The items that were moved here, on their way to their new places in a <see cref="Draft"/>. They are taken out of it first
/// and put in again last, so that nothing is deleted together with the folder it was in. One whose new place is not to be had
/// yet stays where it was, and then so does the folder around it.
/// </summary>
/// <param name="draft">The library's next state.</param>
/// <param name="synced">What both sides last agreed on.</param>
internal sealed class DraftMoves(Draft draft, SyncedTree synced)
{
    /// <summary>What was taken out of the draft, and what each stands for there.</summary>
    private readonly Dictionary<LocalNode, DraftItem> _taken = [];

    /// <summary>What stays where it is on the server for now.</summary>
    private readonly HashSet<LocalNode> _staying = [];

    /// <summary>How many moves have to wait.</summary>
    public int Waiting { get; private set; }

    /// <summary>Whether an item was taken out and is to be put into its new place.</summary>
    public bool Contains(LocalNode node) => _taken.ContainsKey(node);

    /// <summary>
    /// Takes every moved item out of the folder it was in. One whose old place the server no longer has is not among them; the
    /// server's own change to it has to be brought in first.
    /// </summary>
    /// <param name="nodes">The items that were moved and may be.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    public async Task TakeOutAsync(IEnumerable<LocalNode> nodes, CancellationToken cancellation)
    {
        foreach (LocalNode node in nodes)
        {
            if (await draft.FindAsync(node.Synced!.Key, cancellation).ConfigureAwait(false) is not { } item)
            {
                // There is nothing left of it that could be deleted with a folder.
                Waiting++;
            }
            else if (await CanHoldAsync(node.Parent!, cancellation).ConfigureAwait(false))
            {
                _taken.Add(node, item);
            }
            else
            {
                Stay(node);
            }
        }

        foreach (DraftItem item in _taken.Values)
        {
            Draft.Detach(item);
        }
    }

    /// <summary>
    /// Puts back every item whose new place cannot be had, and takes the folders that such an item is still in from what is to
    /// be deleted.
    /// </summary>
    /// <param name="going">What is to be deleted.</param>
    /// <param name="held">What stays on the server although it is gone here. Nothing new can take its place.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    public async Task SettleAsync(List<SyncedItem> going, HashSet<DraftItem> held, CancellationToken cancellation)
    {
        // Each one that stays can be in the way of others.
        while (await KeepFoldersAsync(going, held, cancellation).ConfigureAwait(false) || await PutBackAsync(held, cancellation).ConfigureAwait(false))
        {
        }
    }

    /// <summary>
    /// Makes sure that everything taken out was put in again somewhere. Anything left over would be deleted from the server.
    /// </summary>
    /// <exception cref="SyncBlockedException">Something was not.</exception>
    public void CheckNothingIsLost()
    {
        if (_taken.Values.Any(item => item.Parent is not { } folder || !Draft.IsAtOrIn(folder, draft.Top)))
        {
            throw new SyncBlockedException("A moved item has no place yet.");
        }
    }

    private void Stay(LocalNode node)
    {
        _staying.Add(node);
        Waiting++;
    }

    /// <summary>Whether a folder here has, or is about to get, a folder on the server that things can be put into.</summary>
    private async Task<bool> CanHoldAsync(LocalNode folder, CancellationToken cancellation)
    {
        for (LocalNode? current = folder; current is not null; current = current.Parent)
        {
            if (current.Key is { } key && await draft.FindAsync(key, cancellation).ConfigureAwait(false) is null)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Keeps every folder that something is in which has yet to move out of it.</summary>
    /// <returns>Whether there were any.</returns>
    private async Task<bool> KeepFoldersAsync(List<SyncedItem> going, HashSet<DraftItem> held, CancellationToken cancellation)
    {
        SyncedItem[] kept = [.. going.Where(gone => _staying.Any(node => synced.IsAtOrIn(node.Synced!.Key, gone.Key)))];

        foreach (SyncedItem folder in kept)
        {
            going.Remove(folder);

            if (await draft.FindAsync(folder.Key, cancellation).ConfigureAwait(false) is { } there)
            {
                held.Add(there);
            }
        }

        return kept.Length > 0;
    }

    /// <summary>Puts items back where they were whose new place is not to be had.</summary>
    /// <returns>Whether there were any.</returns>
    private async Task<bool> PutBackAsync(HashSet<DraftItem> held, CancellationToken cancellation)
    {
        bool isAny = false;

        foreach ((LocalNode node, DraftItem item) in _taken.ToArray())
        {
            if (await HasPlaceAsync(node, held, cancellation).ConfigureAwait(false))
            {
                continue;
            }

            Draft.Attach((await draft.FindAsync(node.Synced!.Parent, cancellation).ConfigureAwait(false))!, item);
            _taken.Remove(node);
            Stay(node);
            isAny = true;
        }

        return isAny;
    }

    /// <summary>
    /// Whether an item can be put into its new folder: nothing that stays is in the way of that folder, and it does not end up
    /// inside the item itself because some other move has to wait.
    /// </summary>
    private async Task<bool> HasPlaceAsync(LocalNode node, HashSet<DraftItem> held, CancellationToken cancellation)
    {
        DraftItem known = await FindKnownFolderAsync(node, cancellation).ConfigureAwait(false);

        return !await IsInTheWayAsync(known, NewFoldersAround(node), held, cancellation).ConfigureAwait(false)
            && await LeadsToTopAsync(known, _taken[node], cancellation).ConfigureAwait(false);
    }

    /// <summary>The folders around an item that the server does not know yet, the outermost first.</summary>
    private static Stack<LocalNode> NewFoldersAround(LocalNode node)
    {
        Stack<LocalNode> folders = [];

        for (LocalNode folder = node.Parent!; folder.Key is null; folder = folder.Parent!)
        {
            folders.Push(folder);
        }

        return folders;
    }

    /// <summary>What stands in the draft for the nearest folder around an item that the server knows.</summary>
    private async Task<DraftItem> FindKnownFolderAsync(LocalNode node, CancellationToken cancellation)
    {
        LocalNode folder = node.Parent!;

        while (folder.Key is null)
        {
            folder = folder.Parent!;
        }

        return (await draft.FindAsync(folder.Key.Value, cancellation).ConfigureAwait(false))!;
    }

    /// <summary>Whether something that stays has the name of one of these new folders.</summary>
    /// <param name="around">The folder that the outermost of them is in.</param>
    /// <param name="folders">The new folders, the outermost first.</param>
    /// <param name="held">What stays on the server although it is gone here.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    private async Task<bool> IsInTheWayAsync(DraftItem around, Stack<LocalNode> folders, HashSet<DraftItem> held, CancellationToken cancellation)
    {
        DraftItem current = around;

        foreach (LocalNode folder in folders)
        {
            await draft.LoadAsync(current, cancellation).ConfigureAwait(false);

            if (Draft.ChildNamed(current, folder.Item.Name) is not { } there)
            {
                return false;
            }

            if (held.Contains(there))
            {
                return true;
            }

            if (!there.Entry.IsFolder)
            {
                return false;
            }

            // Both sides made the same folder, so the next one goes into the server's.
            current = there;
        }

        return false;
    }

    /// <summary>Whether a folder is, or will be, somewhere in the library without going through an item.</summary>
    private async Task<bool> LeadsToTopAsync(DraftItem folder, DraftItem item, CancellationToken cancellation)
    {
        HashSet<DraftItem> seen = [];

        for (DraftItem current = folder; current != draft.Top;)
        {
            if (current == item || !seen.Add(current))
            {
                return false;
            }

            // One that was taken out goes to its own new place.
            current = current.Parent ?? await FindKnownFolderAsync(_taken.First(taken => taken.Value == current).Key, cancellation).ConfigureAwait(false);
        }

        return true;
    }
}

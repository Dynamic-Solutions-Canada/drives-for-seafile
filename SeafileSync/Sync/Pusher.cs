using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>A file that was sent and is still to be put into the library.</summary>
/// <param name="Id">Its contents.</param>
/// <param name="Size">Its length.</param>
/// <param name="Modified">When it was last changed, in seconds since 1970 (UTC).</param>
/// <param name="Stamp">Tells whether the file is still as it was sent. Null when it was never opened.</param>
internal sealed record SentFile(string Id, long Size, long Modified, string? Stamp)
{
    /// <summary>The key of the item it was sent for. Something else may have that item's name by now.</summary>
    public long? Key { get; init; }

    /// <summary>
    /// Whether it had come from the server, but the server no longer had it. It is then not merely an old version of what
    /// the server has.
    /// </summary>
    public bool WasForgotten { get; init; }
}

/// <summary>How saving this computer's changes ended.</summary>
/// <param name="HeadId">The state the library is in now. Null when nothing had to be saved.</param>
/// <param name="Saved">How many items were saved.</param>
/// <param name="Waiting">How many could not be saved yet.</param>
/// <param name="Deleted">How many files were deleted from the server.</param>
/// <param name="HeldDeletions">How many files would be deleted, when that is so many that someone has to agree first.</param>
internal sealed record PushResult(string? HeadId, int Saved, int Waiting, int Deleted, int HeldDeletions);

/// <summary>
/// Saves this computer's changes as the library's next state. It starts from the server's present state, so what other
/// people changed stays, and nothing of theirs is ever replaced: where both changed the same file, this computer's
/// version is added beside it under another name.
/// </summary>
internal sealed class Pusher(
    SyncClient client,
    LibraryTree tree,
    SyncedTree synced,
    ILocalFolder local,
    LocalScan scan,
    HeldChanges held,
    DeletionGuard deletions,
    Author? author,
    TimeProvider clock)
{
    private readonly ChangeSummary _summary = new();

    /// <summary>
    /// What each saved item is from now on, under the name the server has it by. Each folder comes before what is in it.
    /// </summary>
    private readonly List<(LocalNode Node, FolderEntry Entry, string? Stamp)> _placed = [];

    /// <summary>What stands for each folder seen here in the draft. A folder that is missing cannot be saved into yet.</summary>
    private readonly Dictionary<LocalNode, DraftItem> _folders = [];

    /// <summary>What was deleted here and stays on the server, until someone agrees or until it may be deleted.</summary>
    private readonly HashSet<DraftItem> _held = [];

    /// <summary>What is deleted from the server.</summary>
    private readonly List<SyncedItem> _gone = [];

    private Draft _draft = null!;
    private int _waiting;

    /// <summary>Saves everything that can be saved now.</summary>
    /// <param name="present">The state the server is in, which has already been brought in here.</param>
    /// <param name="sent">The files that were sent, by path.</param>
    /// <param name="cancellation">Stops it before the change is saved.</param>
    public async Task<PushResult> RunAsync(Commit present, IReadOnlyDictionary<string, SentFile> sent, CancellationToken cancellation)
    {
        _draft = new Draft(tree, synced, present.RootId);

        // What moved is taken out first, so that nothing is deleted together with the folder it was in.
        HashSet<LocalNode> moved = await TakeOutMovedAsync(cancellation).ConfigureAwait(false);
        SyncedItem[] counted = [.. scan.Missing.Where(gone => !held.HoldsDeletion(gone) && !deletions.IsAllowed(gone.Key))];
        int allowance = deletions.Allowance;
        int files = await CountFilesAsync(counted, allowance, cancellation).ConfigureAwait(false);
        bool isHeld = files > allowance;
        deletions.Hold(isHeld ? counted.Select(gone => gone.Key) : []);

        foreach (SyncedItem gone in scan.Missing)
        {
            if (!held.HoldsDeletion(gone) && (!isHeld || deletions.IsAllowed(gone.Key)))
            {
                await DeleteAsync(gone, isNamed: true, cancellation).ConfigureAwait(false);
                _gone.Add(gone);
            }
            else if (await _draft.FindAsync(gone.Key, cancellation).ConfigureAwait(false) is { } there)
            {
                _held.Add(there);
            }
        }

        foreach (LocalNode node in scan.Nodes.Where(node => node.IsNew || node.IsMoved || node.IsChanged))
        {
            await PlaceAsync(node, moved, sent, cancellation).ConfigureAwait(false);
        }

        await CheckNothingIsLostAsync(moved, cancellation).ConfigureAwait(false);

        (string rootId, Dictionary<string, byte[]> records) = _draft.Write(clock.GetUtcNow().ToUnixTimeSeconds());
        SaveRecord agreed = Agree(present.Id);
        string? headId = rootId == present.RootId ? null : await SaveAsync(present, rootId, records, agreed, cancellation).ConfigureAwait(false);
        agreed.WriteDown(synced, local, item => item.Path);
        return new PushResult(headId, _placed.Count + _gone.Count, _waiting, isHeld ? 0 : files, isHeld ? files : 0);
    }

    /// <summary>
    /// Takes every moved item out of the folder it was in. One whose old place the server no longer has is not
    /// among them; the server's own change to it has to be brought in first.
    /// </summary>
    private async Task<HashSet<LocalNode>> TakeOutMovedAsync(CancellationToken cancellation)
    {
        HashSet<LocalNode> moved = [];

        foreach (LocalNode node in scan.Nodes.Where(node => node.IsMoved && !held.HoldsMove(node)))
        {
            if (await _draft.FindAsync(node.Synced!.Key, cancellation).ConfigureAwait(false) is null || !await CanHoldAsync(node.Parent!, cancellation).ConfigureAwait(false))
            {
                _waiting++;
                continue;
            }

            moved.Add(node);
        }

        foreach (LocalNode node in moved)
        {
            Draft.Detach((await _draft.FindAsync(node.Synced!.Key, cancellation).ConfigureAwait(false))!);
        }

        return moved;
    }

    /// <summary>
    /// Makes sure that everything taken out was put back somewhere. Anything left over would be deleted from the server.
    /// </summary>
    private async Task CheckNothingIsLostAsync(IEnumerable<LocalNode> moved, CancellationToken cancellation)
    {
        foreach (LocalNode node in moved)
        {
            if (await _draft.FindAsync(node.Synced!.Key, cancellation).ConfigureAwait(false) is not { Parent: { } folder } || !Draft.IsAtOrIn(folder, _draft.Top))
            {
                throw new SyncBlockedException("A moved item has no place yet.");
            }
        }
    }

    /// <summary>Whether a folder here has, or is about to get, a folder on the server that things can be put into.</summary>
    private async Task<bool> CanHoldAsync(LocalNode folder, CancellationToken cancellation)
    {
        for (LocalNode? current = folder; current is not null; current = current.Parent)
        {
            if (current.Key is { } key && await _draft.FindAsync(key, cancellation).ConfigureAwait(false) is null)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Puts one item that was seen here into the draft, if it is not there already.</summary>
    private async Task PlaceAsync(LocalNode node, HashSet<LocalNode> moved, IReadOnlyDictionary<string, SentFile> sent, CancellationToken cancellation)
    {
        bool isHeldNew = node.IsNew && held.HoldsContents(node);

        if (isHeldNew && node.Item.Key is null)
        {
            return;
        }

        if (await FolderForAsync(node.Parent!, cancellation).ConfigureAwait(false) is not { } folder)
        {
            _waiting += !isHeldNew && (node.IsNew || node.IsChanged) ? 1 : 0;
            return;
        }

        if (isHeldNew)
        {
            await RecogniseAsync(node, folder, cancellation).ConfigureAwait(false);
            return;
        }

        if (node.IsNew)
        {
            await PlaceNewAsync(node, folder, SentFor(node, sent), cancellation).ConfigureAwait(false);
            return;
        }

        DraftItem? item = await _draft.FindAsync(node.Synced!.Key, cancellation).ConfigureAwait(false);

        if (item is null)
        {
            _waiting += node.IsChanged ? 1 : 0;
            return;
        }

        bool isMoved = node.IsMoved && moved.Contains(node);

        if (isMoved)
        {
            PutMoved(node, item, folder);
        }

        if (node.IsChanged && !held.HoldsContents(node))
        {
            PlaceChanged(node, item, folder, SentFor(node, sent), isMoved);
        }
        else if (isMoved)
        {
            _placed.Add((node, node.Synced.Entry with { Name = item.Entry.Name }, null));
        }
    }

    /// <summary>What was sent for an item, unless something else took its name since.</summary>
    private static SentFile? SentFor(LocalNode node, IReadOnlyDictionary<string, SentFile> sent) =>
        sent.TryGetValue(node.Path, out SentFile? file) && file.Key == node.Key ? file : null;

    private void PutMoved(LocalNode node, DraftItem item, DraftItem folder)
    {
        // Moves that wait can leave a folder inside the very thing that is to be put into it.
        if (Draft.IsAtOrIn(folder, item))
        {
            throw new SyncBlockedException("A folder would end up inside itself.");
        }

        string before = item.Entry.Name;

        // A second copy whose name could not be changed here yet still looks like it was renamed. It keeps its name.
        bool isCopy = ConflictNames.IsCopyOf(before, node.Item.Name) && Draft.ChildNamed(folder, node.Item.Name) is not null;
        item.Entry = item.Entry with { Name = FreeName(folder, isCopy ? before : node.Item.Name) };
        Draft.Attach(folder, item);

        if (!isCopy)
        {
            _summary.Moved(node.Item.Name, node.Synced!.Parent == node.Parent!.Key);
        }
    }

    private void PlaceChanged(LocalNode node, DraftItem item, DraftItem folder, SentFile? file, bool isMoved)
    {
        if (file is null)
        {
            _waiting++;

            if (isMoved)
            {
                // The new name is saved now and the new contents once they can be read.
                _placed.Add((node, node.Synced!.Entry with { Name = item.Entry.Name }, null));
            }

            return;
        }

        FolderEntry known = node.Synced!.Entry;
        FolderEntry entry = EntryFor(item.Entry.Name, file) with { Mode = item.Entry.Mode };

        if (item.Entry.Id == known.Id)
        {
            if (item.Entry.Id != file.Id || (file.Modified != item.Entry.Modified && !LocalNames.IsDatedByReading(node.Item.Name)))
            {
                Draft.Edit(item, entry);
                _summary.Modified(node.Item.Name);
            }
            else
            {
                entry = item.Entry;
            }
        }
        else if (file.Id == known.Id)
        {
            // Only the date changed here, and somebody wrote to it there. Theirs comes in next.
            entry = known with { Name = item.Entry.Name };
        }
        else if (item.Entry.Id != file.Id)
        {
            entry = AddCopy(folder, node, entry);
        }

        _placed.Add((node, entry, file.Stamp));
    }

    private async Task PlaceNewAsync(LocalNode node, DraftItem folder, SentFile? file, CancellationToken cancellation)
    {
        DraftItem? there = Draft.ChildNamed(folder, node.Item.Name);

        if (there is not null && _held.Contains(there))
        {
            // It takes the place of something whose deletion is held, so it has to wait for that.
            _waiting++;
            return;
        }

        if (node.IsFolder)
        {
            await PlaceNewFolderAsync(node, folder, there, cancellation).ConfigureAwait(false);
            return;
        }

        if (file is null)
        {
            _waiting++;
            return;
        }

        FolderEntry entry = EntryFor(there?.Entry.Name ?? node.Item.Name, file);

        if (there is null)
        {
            Draft.Attach(folder, new DraftItem(entry));
            _summary.Added(node.Item.Name, isFolder: false);
        }
        else if (there.Entry.Id != file.Id && (there.Entry.IsFolder || node.Item.ContentsId is null || file.WasForgotten))
        {
            // Contents that came from the server and were not changed since are merely old, and need no copy.
            entry = AddCopy(folder, node, entry);
        }

        _placed.Add((node, entry, file.Stamp));
    }

    /// <summary>
    /// Takes something this app once put here for what the server has under the same name, without changing anything
    /// there. An older version of a file is recognised as that, and the next look at the server brings the new one.
    /// </summary>
    private async Task RecogniseAsync(LocalNode node, DraftItem folder, CancellationToken cancellation)
    {
        if (Draft.ChildNamed(folder, node.Item.Name) is not { } there || there.Entry.IsFolder != node.IsFolder)
        {
            RemoveUnopened(node);
            return;
        }

        if (node.IsFolder)
        {
            await _draft.LoadAsync(there, cancellation).ConfigureAwait(false);
            _folders[node] = there;
            _placed.Add((node, node.Item.IsListed ? there.Entry with { Id = SyncedTree.Incomplete } : there.Entry, null));
        }
        else if (node.Item.ContentsId is { } known)
        {
            _placed.Add((node, there.Entry with { Id = known, Size = node.Item.Size, Modified = node.Item.Modified }, null));
        }
    }

    private async Task PlaceNewFolderAsync(LocalNode node, DraftItem folder, DraftItem? there, CancellationToken cancellation)
    {
        if (there is { Entry.IsFolder: true })
        {
            // Both sides made the same folder, so what is in them goes together.
            await _draft.LoadAsync(there, cancellation).ConfigureAwait(false);
            _folders[node] = there;
            _placed.Add((node, node.Item.IsListed ? there.Entry with { Id = SyncedTree.Incomplete } : there.Entry, null));
            return;
        }

        if (!node.Item.IsListed)
        {
            RemoveUnopened(node);
            return;
        }

        DraftItem made = Draft.NewFolder(FreeName(folder, node.Item.Name));
        Draft.Attach(folder, made);
        _folders[node] = made;
        _summary.Added(node.Item.Name, isFolder: true);
        _placed.Add((node, made.Entry with { Id = SyncedTree.Incomplete }, null));
    }

    /// <summary>
    /// Takes away a folder that this app once put here, that nobody ever opened, and that the server does not have. It has
    /// nothing in it, and could never be opened again. One that was on its way here from another library is shown there
    /// again.
    /// </summary>
    private void RemoveUnopened(LocalNode node)
    {
        if (node is { IsFolder: true, Item.IsListed: false })
        {
            local.RemoveUnopened(node.Path);
        }
    }

    /// <summary>Puts this computer's version of a file beside the server's, under a name that says so.</summary>
    private FolderEntry AddCopy(DraftItem folder, LocalNode node, FolderEntry entry)
    {
        FolderEntry copy = entry with { Name = FreeName(folder, node.Item.Name) };
        Draft.Attach(folder, new DraftItem(copy));
        _summary.Added(copy.Name, isFolder: false);
        return copy;
    }

    private FolderEntry EntryFor(string name, SentFile file) => new(name, file.Id, false, file.Size, file.Modified, author!.Account);

    /// <summary>The name itself when nothing in the folder has it, otherwise the name of a second copy.</summary>
    private string FreeName(DraftItem folder, string name) => Draft.ChildNamed(folder, name) is null
        ? name
        : ConflictNames.For(name, author!.DeviceName, clock.GetLocalNow(), candidate => Draft.ChildNamed(folder, candidate) is not null);

    private async Task<DraftItem?> FolderForAsync(LocalNode node, CancellationToken cancellation)
    {
        if (_folders.TryGetValue(node, out DraftItem? known))
        {
            return known;
        }

        if (node.Key is not { } key || await _draft.FindAsync(key, cancellation).ConfigureAwait(false) is not { } found)
        {
            return null;
        }

        await _draft.LoadAsync(found, cancellation).ConfigureAwait(false);
        _folders[node] = found;
        return found;
    }

    /// <summary>Deletes what is gone here and was not changed on the server since.</summary>
    private async Task DeleteAsync(SyncedItem item, bool isNamed, CancellationToken cancellation)
    {
        if (await _draft.FindAsync(item.Key, cancellation).ConfigureAwait(false) is not { Parent: not null } there || scan.Find(item.Key) is not null)
        {
            return;
        }

        if (there.Entry.Id != item.Entry.Id && item.IsFolder)
        {
            await DeleteUnchangedAsync(item, there, cancellation).ConfigureAwait(false);
        }
        else if (there.Entry.Id == item.Entry.Id)
        {
            // Nobody else touched it. Whatever is left in it cannot be shown on Windows, and goes with the folder.
            Draft.Detach(there);
        }

        if (isNamed && there.Parent is null)
        {
            _summary.Deleted(item.Name, item.IsFolder);
        }
    }

    /// <summary>Deletes from a folder that changed on the server only what is still as it was here.</summary>
    private async Task DeleteUnchangedAsync(SyncedItem item, DraftItem there, CancellationToken cancellation)
    {
        await _draft.LoadAsync(there, cancellation).ConfigureAwait(false);

        foreach (SyncedItem child in synced.ChildrenOf(item.Key))
        {
            await DeleteAsync(child, isNamed: false, cancellation).ConfigureAwait(false);
        }

        if (there.Children!.All(child => !child.Entry.IsFolder && LocalNames.IsPerComputerFile(child.Entry.Name)) && there.Others.Count == 0)
        {
            Draft.Detach(there);
        }
    }

    /// <summary>Counts the files in what would be deleted, giving up once there are more than this.</summary>
    private async Task<int> CountFilesAsync(IEnumerable<SyncedItem> all, int most, CancellationToken cancellation)
    {
        int count = 0;
        Queue<DraftItem> unread = [];

        foreach (SyncedItem gone in all)
        {
            if (await _draft.FindAsync(gone.Key, cancellation).ConfigureAwait(false) is { Parent: not null } there)
            {
                unread.Enqueue(there);
            }
        }

        while (count <= most && unread.TryDequeue(out DraftItem? item))
        {
            if (!item.Entry.IsFolder)
            {
                count++;
                continue;
            }

            await _draft.LoadAsync(item, cancellation).ConfigureAwait(false);
            await tree.FetchAsync(item.Children!.Where(child => child.Entry.IsFolder && !child.IsEdited).Select(child => child.Entry.Id), cancellation).ConfigureAwait(false);
            item.Children!.ForEach(unread.Enqueue);
        }

        return count;
    }

    /// <summary>Saves the draft as the library's next state.</summary>
    /// <returns>The state the library is in afterwards, which also has what others saved at the same moment.</returns>
    private async Task<string> SaveAsync(Commit present, string rootId, Dictionary<string, byte[]> records, SaveRecord agreed, CancellationToken cancellation)
    {
        IReadOnlySet<string> missing = await client.FindMissingObjectsAsync(records.Keys, cancellation).ConfigureAwait(false);
        await client.SendObjectsAsync(records.Where(record => missing.Contains(record.Key)), cancellation).ConfigureAwait(false);
        tree.Keep(records);

        if (_gone.Count > 0 && !local.IsIntact)
        {
            throw new FolderLostException();
        }

        Commit next = present.Next(rootId, author!, _summary.ToString(), clock.GetUtcNow().ToUnixTimeSeconds());

        // From here on the change may be saved even if no answer comes, so it is written down first and no longer stopped.
        (agreed with { CommitId = next.Id }).Keep(synced);
        return await client.SaveAsync(next, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// What both sides agree on once this is saved. What other people changed meanwhile still differs, and is brought in
    /// afterwards by comparing with this.
    /// </summary>
    private SaveRecord Agree(string baseId)
    {
        Dictionary<LocalNode, long> keys = [];
        List<AgreedItem> items = [];

        foreach ((LocalNode node, FolderEntry entry, string? stamp) in _placed)
        {
            long parent = node.Parent!.Key ?? keys[node.Parent];
            SyncedItem item = new(node.Synced?.Key ?? SyncedTree.NewKey(), parent, entry);
            keys[node] = item.Key;
            items.Add(new AgreedItem(node.Path, item, node.Synced?.Parent ?? parent, stamp, node.Item.Key));
        }

        return new SaveRecord(string.Empty, baseId, items, _gone);
    }
}

/// <summary>This computer's changes cannot be saved in their present order. Nothing was saved, and trying again helps.</summary>
internal sealed class SyncBlockedException(string message) : IOException(message);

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
internal sealed record PushResult(string? HeadId, int Saved, int Waiting, int Deleted, int HeldDeletions)
{
    /// <summary>Whether a folder got another name here because of the save. Paths that were noted before are wrong then.</summary>
    public bool RenamedFolders { get; init; }
}

/// <summary>
/// Saves this computer's changes as the library's next state. It starts from the server's present state, so what other
/// people changed stays, and nothing of theirs is ever replaced: where both changed the same file, this computer's
/// version is added beside it under another name.
/// </summary>
internal sealed class Pusher(
    SyncClient client,
    LibraryTree tree,
    CloudPlace place,
    SyncedTree synced,
    ILocalFolder local,
    LocalScan scan,
    HeldChanges held,
    DeletionGuard deletions,
    bool isOrdinary,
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

    /// <summary>What the server deleted while it had another name here. See <see cref="ItemMark.Outlived"/>.</summary>
    private readonly HashSet<long> _outlived = [.. synced.MarkedAs(ItemMark.Outlived)];

    private Draft _draft = null!;
    private int _waiting;

    /// <summary>Saves everything that can be saved now.</summary>
    /// <param name="present">The state the server is in, which has already been brought in here.</param>
    /// <param name="folderId">The synced folder in that state.</param>
    /// <param name="sent">The files that were sent, by path.</param>
    /// <param name="cancellation">Stops it before the change is saved.</param>
    public async Task<PushResult> RunAsync(Commit present, string folderId, IReadOnlyDictionary<string, SentFile> sent, CancellationToken cancellation)
    {
        _draft = new Draft(tree, synced, folderId);

        // What moved is taken out first, so that nothing is deleted together with the folder it was in.
        DraftMoves moves = new(_draft, synced);
        await moves.TakeOutAsync(scan.Nodes.Where(node => node.IsMoved && !held.HoldsMove(node)), cancellation).ConfigureAwait(false);
        SyncedItem[] counted = [.. scan.Missing.Where(gone => !held.HoldsDeletion(gone) && !deletions.IsAllowed(gone.Key))];
        int allowance = deletions.Allowance;
        int files = await CountFilesAsync(counted, allowance, cancellation).ConfigureAwait(false);
        bool isEmptying = isOrdinary && !scan.Nodes.Any(node => node.Item.Kind == LocalKind.File);

        // Once asked, the question stays until it is answered, also when a single file has come since.
        HashSet<long> heldBefore = [.. deletions.Held];
        bool isHeld = files > allowance || (files > 0 && (isEmptying || counted.Any(gone => heldBefore.Contains(gone.Key))));

        // While a folder cannot be read, nothing counts as missing. That answers no question.
        if (scan.Uncertain == 0)
        {
            deletions.Hold(isHeld ? counted.Select(gone => gone.Key) : []);
        }

        List<SyncedItem> going = [];

        foreach (SyncedItem gone in scan.Missing)
        {
            if (!held.HoldsDeletion(gone) && (!isHeld || deletions.IsAllowed(gone.Key)))
            {
                going.Add(gone);
            }
            else if (await _draft.FindAsync(gone.Key, cancellation).ConfigureAwait(false) is { } there)
            {
                _held.Add(there);
            }
        }

        await moves.SettleAsync(going, _held, cancellation).ConfigureAwait(false);
        _waiting += moves.Waiting;

        foreach (SyncedItem gone in going)
        {
            await DeleteAsync(gone, isNamed: true, cancellation).ConfigureAwait(false);
            _gone.Add(gone);
        }

        foreach (LocalNode node in scan.Nodes.Where(node => node.IsNew || node.IsMoved || node.IsChanged))
        {
            await PlaceAsync(node, moves, sent, cancellation).ConfigureAwait(false);
        }

        moves.CheckNothingIsLost();

        (string nextId, Dictionary<string, byte[]> records) = _draft.Write(clock.GetUtcNow().ToUnixTimeSeconds());
        SaveRecord agreed = Agree(present.Id);
        string? headId = nextId == folderId ? null : await SaveAsync(present, nextId, records, agreed, cancellation).ConfigureAwait(false);
        bool renamedFolders = agreed.WriteDown(synced, local, item => item.Path);
        ForgetOutlived();
        return new PushResult(headId, _placed.Count + _gone.Count, _waiting, isHeld ? 0 : files, isHeld ? files : 0) { RenamedFolders = renamedFolders };
    }

    private bool IsOutlived(LocalNode node) => node.Item.Key is { } key && _outlived.Contains(key);

    /// <summary>Forgets the marks of what the server has again. It has another key from now on.</summary>
    private void ForgetOutlived()
    {
        foreach (LocalNode node in _placed.Select(placed => placed.Node).Where(IsOutlived))
        {
            synced.Unmark(node.Item.Key!.Value, ItemMark.Outlived);
        }
    }

    /// <summary>Puts one item that was seen here into the draft, if it is not there already.</summary>
    private async Task PlaceAsync(LocalNode node, DraftMoves moves, IReadOnlyDictionary<string, SentFile> sent, CancellationToken cancellation)
    {
        bool isHeldNew = node.IsNew && held.HoldsContents(node);

        if (isHeldNew && node.Item.Key is null && !isOrdinary)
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
            await RecogniseAsync(node, folder, SentFor(node, sent), cancellation).ConfigureAwait(false);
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

        bool isMoved = node.IsMoved && moves.Contains(node);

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
        item.Entry = item.Entry with { Name = FreeName(folder, isCopy ? before : node.Item.Name, node) };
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
        else if (there.Entry.Id != file.Id && (there.Entry.IsFolder || node.Item.ContentsId is null || file.WasForgotten || IsOutlived(node)))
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
    /// <param name="node">What is here.</param>
    /// <param name="folder">The folder it is in, as the server has it.</param>
    /// <param name="same">What was found out about a file that says nothing itself: that the server has the same.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    private async Task RecogniseAsync(LocalNode node, DraftItem folder, SentFile? same, CancellationToken cancellation)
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
        else if (node.Item.ContentsId is { } known && !IsOutlived(node))
        {
            _placed.Add((node, there.Entry with { Id = known, Size = node.Item.Size, Modified = node.Item.Modified }, null));
        }
        else if (same is not null && same.Id == there.Entry.Id)
        {
            _placed.Add((node, there.Entry, same.Stamp));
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

        DraftItem made = Draft.NewFolder(FreeName(folder, node.Item.Name, node));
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
        FolderEntry copy = entry with { Name = FreeName(folder, node.Item.Name, node) };
        Draft.Attach(folder, new DraftItem(copy));
        _summary.Added(copy.Name, isFolder: false);
        return copy;
    }

    private FolderEntry EntryFor(string name, SentFile file) => new(name, file.Id, false, file.Size, file.Modified, author!.Account);

    /// <summary>The name itself when nothing in the folder has it, otherwise the name of a second copy.</summary>
    /// <param name="folder">The folder, as the server has it.</param>
    /// <param name="name">The name.</param>
    /// <param name="node">What gets the name. It is renamed here as well, so the name of a copy has to be free here too.</param>
    private string FreeName(DraftItem folder, string name, LocalNode node)
    {
        if (Draft.ChildNamed(folder, name) is null)
        {
            return name;
        }

        string around = node.Parent?.Path ?? string.Empty;
        return ConflictNames.For(name, author!.DeviceName, clock.GetLocalNow(), IsTaken);

        bool IsTaken(string candidate) =>
            Draft.ChildNamed(folder, candidate) is not null
            || (scan.FindAt(LibraryTree.Join(around, candidate)) is { } here && here != node);
    }

    private async Task<DraftItem?> FolderForAsync(LocalNode node, CancellationToken cancellation)
    {
        if (_folders.TryGetValue(node, out DraftItem? known))
        {
            return known;
        }

        // A folder that is not in the draft any more is one that this very save deletes. What is put into it would not be saved,
        // but would be written down as if it was, and then be deleted here.
        if (node.Key is not { } key
            || await _draft.FindAsync(key, cancellation).ConfigureAwait(false) is not { } found
            || !Draft.IsAtOrIn(found, _draft.Top))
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
    private async Task<string> SaveAsync(Commit present, string folderId, Dictionary<string, byte[]> records, SaveRecord agreed, CancellationToken cancellation)
    {
        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        (string rootId, Dictionary<string, byte[]> around) = await place.PutAsync(present.RootId, folderId, now, cancellation).ConfigureAwait(false);

        foreach ((string id, byte[] contents) in around)
        {
            records[id] = contents;
        }

        IReadOnlySet<string> missing = await client.FindMissingObjectsAsync(records.Keys, cancellation).ConfigureAwait(false);
        await client.SendObjectsAsync(records.Where(record => missing.Contains(record.Key)), cancellation).ConfigureAwait(false);
        tree.Keep(records);

        if (_gone.Count > 0 && !local.IsIntact)
        {
            throw new FolderLostException();
        }

        Commit next = present.Next(rootId, author!, _summary.ToString(), present.TimeAfter(now));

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

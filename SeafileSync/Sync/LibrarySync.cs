using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>How one round of syncing a library ended. It describes the present state and replaces the one before.</summary>
/// <param name="Received">How many of the server's changes were made here.</param>
/// <param name="Saved">How many of this computer's changes were saved on the server.</param>
/// <param name="Waiting">How many changes have to wait, mostly because a program has a file open. The next round tries again.</param>
/// <param name="HeldDeletions">
/// How many files were deleted here and are not yet deleted on the server, because there are so many that someone has to
/// agree first. Zero when nothing is held.
/// </param>
/// <param name="HasMore">True when there is more to send, so the next round should follow at once.</param>
public sealed record SyncResult(int Received, int Saved, int Waiting, int HeldDeletions, bool HasMore)
{
    /// <summary>True when some files could not be sent because the server has no space left for them.</summary>
    public bool NoSpace { get; init; }

    /// <summary>
    /// How many of this computer's changes may not be sent for now, because somebody else has the file locked or the
    /// folder may only be read. They are not waited for: a new round only makes sense once the rules are others.
    /// </summary>
    public int NotAllowed { get; init; }

    /// <summary>How many files are being downloaded. A round after that puts them in place.</summary>
    public int Coming { get; init; }

    /// <summary>
    /// How many files were deleted on the server and are still here, because there are so many that someone has to agree
    /// first. Zero when nothing is held.
    /// </summary>
    public int HeldRemovals { get; init; }

    /// <summary>True when both sides have the same.</summary>
    public bool IsComplete => Waiting == 0 && HeldDeletions == 0 && Coming == 0 && HeldRemovals == 0 && !HasMore;
}

/// <summary>Keeps one library's folder on this computer and the library on the server the same, in both directions.</summary>
/// <remarks>
/// Each round first brings in what changed on the server and then sends what changed here, so what is saved always
/// builds on what everyone else already saved.
/// </remarks>
public sealed class LibrarySync : IDisposable
{
    /// <summary>How many files may be deleted from the server within ten minutes before someone has to agree.</summary>
    public const int MostDeletions = 500;

    /// <summary>
    /// How many files may be deleted from an ordinary folder within ten minutes although they are more than half of what is
    /// in it. One more, and someone has to agree. Without this, tidying up a folder with a handful of files would ask.
    /// </summary>
    public const int FewDeletions = 19;

    /// <summary>
    /// How often to look through the whole folder although nothing was reported. It finds what Windows failed to report,
    /// which would otherwise stay unsent until the next start.
    /// </summary>
    private static readonly TimeSpan LookAtAllEvery = TimeSpan.FromHours(6);

    /// <summary>
    /// How long something the server refused is left alone. After that it is tried again, because nothing tells when such
    /// a refusal ends.
    /// </summary>
    private static readonly TimeSpan BelieveRefusal = TimeSpan.FromMinutes(5);

    private readonly SyncClient _client;
    private readonly SyncedTree _synced;
    private readonly ILocalFolder _local;
    private readonly Author? _author;
    private readonly TimeProvider _clock;
    private readonly LibraryTree _tree;
    private readonly CloudPlace _place;
    private readonly PairedFolder? _paired;
    private readonly IgnoreFile? _ignoreFile;
    private readonly FileUploads _uploads;
    private readonly DeletionGuard _deletions;

    /// <summary>The same for what is to be deleted here. Null in a drive, where files are only shown.</summary>
    private readonly DeletionGuard? _removals;

    private readonly Func<IReadOnlyCollection<long>?> _findElsewhere;
    private readonly Pause _pause = new();

    /// <summary>
    /// Held while the folder, or what is remembered about it, is changed. Never held while files are sent, because
    /// opening a folder for the first time has to wait for it.
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Held for a whole round.</summary>
    private readonly SemaphoreSlim _round = new(1, 1);

    /// <summary>Where something may have changed here.</summary>
    private readonly NoticedFolders _noticed;

    /// <summary>Where the last look found something that is not settled. Once a round ends, only this has to be looked at again.</summary>
    private HashSet<string> _unsettled = [];

    /// <summary>What was last found out to be unsent. See <see cref="FindUnsentAsync"/>.</summary>
    private volatile IReadOnlyList<UnsentItem> _unsent = [];

    /// <summary>Whether the last round held deletions back.</summary>
    private volatile bool _holdsDeletions;

    /// <summary>Whether the last round left something to do.</summary>
    private volatile bool _isUnfinished;

    /// <summary>The folders in which something changed here that may not be sent. Each round looks at them again.</summary>
    private volatile IReadOnlySet<string> _heldFolders = new HashSet<string>();

    /// <summary>What the library says to leave out, as it was last read.</summary>
    private volatile IgnoreRules _ignored = IgnoreRules.None;

    /// <summary>Whether it was read since the start. The first round looks everywhere in any case.</summary>
    private bool _isListKnown;

    private volatile string? _libraryName;

    private volatile SyncChoices _choices = new();

    private volatile ChangeRules _rules = ChangeRules.None;

    /// <summary>What the last round went by, which includes what the server refused without having named a rule.</summary>
    private volatile ChangeRules? _applied;

    /// <summary>
    /// What the server refused although its rules did not say so, and when, as a timestamp of the clock. It is believed for
    /// <see cref="BelieveRefusal"/>.
    /// </summary>
    private readonly Dictionary<string, (bool IsLock, long At)> _refused = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When the first of <see cref="_refused"/> was refused, as a timestamp of the clock. The largest number when none was.</summary>
    private long _firstRefusal = long.MaxValue;

    /// <param name="client">The connection to the library.</param>
    /// <param name="state">Where what is shown is remembered. It has to have a <see cref="MirrorState"/> for the library.</param>
    /// <param name="driveKey">The drive the folder is in.</param>
    /// <param name="local">The folder.</param>
    /// <param name="author">Who changes are saved as. Null when the account may only read the library.</param>
    /// <param name="clock">Tells the time. The computer's own when null.</param>
    /// <param name="findElsewhere">
    /// Finds what was moved from this library to another one and is not on the server there yet, by key. It is asked when
    /// something is gone, and answers null when it cannot tell now. None is when null.
    /// </param>
    /// <param name="paired">What is special about an ordinary folder. Null for a library in a drive.</param>
    /// <param name="transfers">Counts what is being sent. Null when nobody wants to know.</param>
    public LibrarySync(
        SyncClient client,
        StateDatabase state,
        string driveKey,
        ILocalFolder local,
        Author? author,
        TimeProvider? clock = null,
        Func<IReadOnlyCollection<long>?>? findElsewhere = null,
        PairedFolder? paired = null,
        Transfers? transfers = null)
    {
        _findElsewhere = findElsewhere ?? (() => []);
        (_client, _local, _author, _clock) = (client, local, author, clock ?? TimeProvider.System);
        _synced = state.OpenTree(driveKey, client.LibraryId);
        _isUnfinished = _synced.RootId is SyncedTree.Incomplete;
        _tree = new LibraryTree(client, state);
        _uploads = new FileUploads(client, local, new KnownContents(client, _tree, _synced), _clock, transfers ?? new Transfers(_clock));
        _deletions = new DeletionGuard(_clock, _synced, ItemMark.DeletionHeld, asksForMost: paired is not null);
        _paired = paired;
        _place = new CloudPlace(_tree, paired?.CloudPath ?? string.Empty);

        if (paired is not null)
        {
            _removals = new DeletionGuard(_clock, _synced, ItemMark.RemovalHeld, asksForMost: true);
            _ignoreFile = new IgnoreFile(client, _tree, local, paired.CloudPath);
        }

        _noticed = new NoticedFolders(_clock, LookAtAllEvery);
    }

    public string LibraryId => _client.LibraryId;

    /// <summary>
    /// What the library is called, as the state says that the last round saw. Null before the first one. Someone who renames
    /// a library makes a new state of it.
    /// </summary>
    public string? LibraryName => _libraryName;

    public void Dispose()
    {
        _gate.Dispose();
        _round.Dispose();
    }

    /// <summary>
    /// What may not be changed on the server for now, with paths relative to the folder that is synced. It is set with those
    /// of the whole library. Setting it has what was held back looked at again, if it may be sent.
    /// </summary>
    public ChangeRules Rules
    {
        get => _rules;
        set
        {
            ChangeRules rules = value.Within(_place.Path);

            if (rules.IsSameAs(_rules))
            {
                return;
            }

            _rules = rules;

            foreach (string folder in _heldFolders)
            {
                Notice(folder);
            }
        }
    }

    /// <summary>
    /// What the person chose about files that are left out otherwise. Other choices have the whole folder looked through,
    /// because what was left out until now can be anywhere.
    /// </summary>
    public SyncChoices Choices
    {
        get => _choices;
        set
        {
            if (value != _choices)
            {
                _choices = value;
                Notice(null);
            }
        }
    }

    /// <summary>What stays here of what is new.</summary>
    private LeftOutRules LeftOut => new(_ignored, _choices);

    /// <summary>
    /// True when something is still to be done although the library did not change on the server: something changed
    /// here, or an earlier round could not do everything.
    /// </summary>
    public bool HasWork =>
        _isUnfinished
        || _noticed.IsAny
        || (Volatile.Read(ref _firstRefusal) is var first and not long.MaxValue && _clock.GetElapsedTime(first) >= BelieveRefusal);

    /// <summary>Notes that something may have changed here.</summary>
    /// <param name="folder">The folder it is in, or null when it could be anywhere.</param>
    public void Notice(string? folder) => _noticed.Notice(folder is null ? null : [folder]);

    /// <summary>
    /// Notes that something was deleted or moved away here just now. Deletions are only saved once that stops for a
    /// moment, because until then nobody knows how much it will be.
    /// </summary>
    /// <param name="folder">The folder it was in.</param>
    public void NoticeDeletion(string folder)
    {
        _deletions.Notice();
        Notice(folder);
    }

    /// <summary>
    /// Notes that a folder nobody opened is being deleted by someone who knows that it is not empty. Without this, such
    /// a folder is shown again when it is gone.
    /// </summary>
    /// <param name="key">The folder.</param>
    public void MeanDeletion(long key) => _deletions.Mean(key);

    /// <summary>
    /// Has rounds wait while a folder is on its way to another library. Its files belong to this one until they are
    /// sent, and <see cref="ListAsync"/> still lists what nobody opened yet.
    /// </summary>
    /// <param name="patience">How long to wait for a round that is just looking at the folder.</param>
    /// <returns>Lets the rounds go on once it is disposed.</returns>
    public async Task<IDisposable> HoldAsync(TimeSpan patience)
    {
        IDisposable pause = _pause.Begin();

        try
        {
            if (await _gate.WaitAsync(patience).ConfigureAwait(false))
            {
                _gate.Release();
            }

            return pause;
        }
        catch
        {
            // Nobody else could let go of it.
            pause.Dispose();
            throw;
        }
    }

    /// <summary>Agrees to the deletions that are held. They are saved in the next round.</summary>
    public void AllowDeletions()
    {
        _deletions.Allow();
        Notice(null);
    }

    /// <summary>Takes back the deletions that are held. The next round shows the files here again.</summary>
    /// <exception cref="IOException">A folder cannot be looked into. The deletions stay held.</exception>
    public async Task UndoDeletionsAsync(CancellationToken cancellation = default)
    {
        await EnterAsync(cancellation).ConfigureAwait(false);

        try
        {
            LocalScan scan = LocalScan.Run(_local, _synced, null, LeftOut);

            if (scan.Uncertain > 0)
            {
                // Nothing counts as missing then, so nothing would come back. Without the hold, it would be deleted next.
                throw new IOException("A folder cannot be looked into, so the deletions stay held.");
            }

            foreach (SyncedItem missing in scan.Missing)
            {
                UnseenFolders.Forget(_synced, missing);
            }

            // Last, so that they are still held if this is stopped before all of it is back.
            _deletions.Keep();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Agrees to deleting here what was deleted on the server. The next round does it.</summary>
    public void AllowRemovals()
    {
        _removals?.Allow();
        _isUnfinished = true;
    }

    /// <summary>
    /// Keeps the files that were deleted on the server and are still here. The next round sends them there again.
    /// </summary>
    public async Task KeepRemovedAsync(CancellationToken cancellation = default)
    {
        if (_removals is null)
        {
            return;
        }

        await EnterAsync(cancellation).ConfigureAwait(false);

        try
        {
            foreach (SyncedItem item in _removals.Held.Select(_synced.Find).OfType<SyncedItem>().ToArray())
            {
                UnseenFolders.Forget(_synced, item);
            }

            _removals.Keep();
            Notice(null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Lists what changed here and is not on the server yet, without asking the server. Only folders in which something was
    /// noticed are looked at, so it is quick when there is nothing.
    /// </summary>
    /// <param name="patience">How long to wait while the folder is being changed. After that the last list is given again.</param>
    /// <param name="cancellation">Stops it.</param>
    public async Task<IReadOnlyList<UnsentItem>> FindUnsentAsync(TimeSpan patience, CancellationToken cancellation = default)
    {
        if (_noticed.FindUnsent(_heldFolders) is { Count: 0 })
        {
            return _unsent = [];
        }

        if (!await _gate.WaitAsync(patience, cancellation).ConfigureAwait(false))
        {
            return _unsent;
        }

        try
        {
            // Asked for once more, because a round may just have ended.
            LocalScan scan = LocalScan.Run(_local, _synced, _noticed.FindUnsent(_heldFolders), LeftOut);

            if (scan.Missing.Count == 0 || _local.IsIntact)
            {
                HeldChanges held = new(_applied ?? _rules, _synced);
                held.NoteStaying(scan);
                _unsent = UnsentList.From(scan, held, _uploads.Reasons, _holdsDeletions);
            }

            return _unsent;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return _unsent;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Lists a folder that is being opened for the first time, and shows its contents.</summary>
    /// <param name="key">The folder's key, or <see cref="SyncedTree.Top"/>.</param>
    /// <param name="listing">Shows the contents. No round comes between that and the folder counting as listed.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    /// <returns>False when the folder is not known.</returns>
    public async Task<bool> ListAsync(long key, IFolderListing listing, CancellationToken cancellation = default)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            return await ShowContentsAsync(key, listing, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Does what <see cref="ListAsync"/> says, for whoever keeps everyone else away already.</summary>
    private async Task<bool> ShowContentsAsync(long key, IFolderListing listing, CancellationToken cancellation)
    {
        if (listing.IsListed)
        {
            listing.Complete();
            _synced.Unmark(key, ItemMark.BeingListed);
            return true;
        }

        if (key == SyncedTree.Top && string.IsNullOrEmpty(_synced.RootId))
        {
            string head = await _client.GetHeadAsync(cancellation).ConfigureAwait(false);
            Commit present = await _client.GetCommitAsync(head, cancellation).ConfigureAwait(false);
            _synced.RootId = await _place.FindAsync(present.RootId, cancellation).ConfigureAwait(false);
        }

        if (_synced.FolderIdOf(key) is not { Length: > 0 } id)
        {
            return false;
        }

        FolderView folder = await _tree.ViewAsync(id, string.Empty, cancellation).ConfigureAwait(false);

        // A listing that was interrupted left some of these here already, and they have to keep their keys.
        Dictionary<(string, bool), long> keys = _synced.ChildrenOf(key).ToDictionary(item => (item.Name, item.IsFolder), item => item.Key);
        SyncedItem[] items = [.. folder.Items.Values.Select(entry =>
            new SyncedItem(keys.TryGetValue((entry.Name, entry.IsFolder), out long known) ? known : SyncedTree.NewKey(), key, entry))];
        _synced.InTransaction(() =>
        {
            // From here on the folder does not count as one that nobody looked into, although it may never be shown whole.
            _synced.Mark(key, ItemMark.BeingListed);
            _synced.ReplaceChildren(key, items);
        });

        foreach (SyncedItem refused in listing.Show(items))
        {
            UnseenFolders.Forget(_synced, refused);
        }

        listing.Complete();
        _synced.Unmark(key, ItemMark.BeingListed);
        _deletions.Keep(key);
        return true;
    }

    /// <summary>Makes both sides the same, as far as that is possible now.</summary>
    /// <param name="headId">The state the server says the library is in. Asked for when null.</param>
    /// <param name="cancellation">Stops the round. What was done stays, and the next round does the rest.</param>
    public async Task<SyncResult> RunAsync(string? headId = null, CancellationToken cancellation = default)
    {
        await _round.WaitAsync(cancellation).ConfigureAwait(false);
        _noticed.Begin(_heldFolders);

        try
        {
            SyncResult result = await RunOnceAsync(headId, cancellation).ConfigureAwait(false);
            _isUnfinished = !result.IsComplete;
            _holdsDeletions = result.HeldDeletions > 0;

            if (_isUnfinished)
            {
                _noticed.Notice([.. _noticed.UnderWay ?? [], .. _unsettled]);
            }
            else
            {
                _synced.WasPutBack = false;
            }

            return result;
        }
        catch (Exception e)
        {
            // A request that failed changed nothing here. Anything else can have stopped the round after it moved folders.
            _isUnfinished = true;
            _noticed.Notice(e is SeafileException ? _noticed.UnderWay : null);

            if (e is OperationCanceledException)
            {
                // After a pause nobody looks again for a long time, so what was in the way just now must not stay in the list.
                _uploads.Forget();
            }

            throw;
        }
        finally
        {
            _noticed.End();
            _round.Release();
        }
    }

    private async Task<SyncResult> RunOnceAsync(string? headId, CancellationToken cancellation)
    {
        CaughtUp now;
        _applied = CurrentRules();
        HeldChanges held = new(_applied, _synced);

        await EnterAsync(cancellation).ConfigureAwait(false);

        try
        {
            // A state other than the last one is asked for afresh. Whoever names it asked before this round began, and an
            // earlier round can have saved something since: following it would delete here what was just sent.
            now = await CatchUpAsync(headId == _synced.LastState?.Id ? headId : null, held, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        int received = now.Received;

        if (!held.LeavesAny(now.Scan) && !held.HasForgotten(now.Scan, _paired is not null))
        {
            if (now.Scan.Uncertain == 0)
            {
                _deletions.Hold([]);
            }

            return now.Result(received, waiting: now.Waiting) with { NotAllowed = NoteHeld(held, now.Scan) };
        }

        if (IsStillDeleting(now.Scan))
        {
            return now.Result(received, waiting: now.Waiting + 1);
        }

        LocalNode[] unsent = [.. now.Scan.Nodes.Where(node => node.Item.Kind == LocalKind.File && (node.IsNew || node.IsChanged) && !held.HoldsContents(node))];
        UploadedFiles uploaded = await _uploads.SendAsync(unsent, now.FolderId, _synced.WasPutBack, cancellation).ConfigureAwait(false);
        (Dictionary<string, SentFile> sent, Dictionary<string, string> others) = await _uploads.CompareAsync(FindUnsendable(now.Scan, held), now.FolderId, cancellation).ConfigureAwait(false);

        foreach ((string path, SentFile file) in uploaded.Sent)
        {
            sent[path] = file;
        }

        await EnterAsync(cancellation).ConfigureAwait(false);

        try
        {
            RemoveGone(uploaded.Gone);
            MakeRoom(others);

            // Sending may have taken long, so both sides are looked at once more.
            now = await CatchUpAsync(null, held, cancellation).ConfigureAwait(false);
            received += now.Received;

            if (IsStillDeleting(now.Scan))
            {
                return now.Result(received, waiting: now.Waiting + 1);
            }

            Pusher pusher = new(_client, _tree, _place, _synced, _local, now.Scan, held, _deletions, _paired is not null, _author, _clock);
            PushResult pushed;

            try
            {
                pushed = await pusher.RunAsync(now.Present, now.FolderId, sent, cancellation).ConfigureAwait(false);
            }
            catch (SeafileException e) when (IsNewRefusal(e))
            {
                // Nothing was saved. The next round leaves out what the server objects to, and saves the rest.
                return now.Result(received, waiting: now.Waiting + 1) with { HasMore = true };
            }
            catch (SeafileException e) when (e.Error == SeafileError.QuotaExceeded)
            {
                // Once an account is full, the server takes no save at all, not even one that only deletes.
                return now.Result(received, waiting: now.Waiting + 1) with { NoSpace = true };
            }

            _deletions.Pass(pushed.Deleted);

            if (pushed.RenamedFolders)
            {
                _noticed.ForgetPaths();
            }

            // What other people saved at the same moment, and what the server had under a name used here, comes in now.
            now = await CatchUpAsync(pushed.HeadId ?? now.Present.Id, held, cancellation).ConfigureAwait(false);
            int unsaved = Math.Max(pushed.Waiting, held.LeavesAny(now.Scan) && pushed.HeldDeletions == 0 ? 1 : 0);
            return now.Result(received + now.Received, waiting: uploaded.HasMore ? now.Waiting : Math.Max(now.Waiting, unsaved)) with
            {
                Saved = pushed.Saved,
                HeldDeletions = pushed.HeldDeletions,
                HasMore = uploaded.HasMore,
                NoSpace = uploaded.NoSpace,
                NotAllowed = NoteHeld(held, now.Scan),
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// New files in an ordinary folder that may not be sent. The server can have the same ones, and nothing on them says so.
    /// </summary>
    private LocalNode[] FindUnsendable(LocalScan scan, HeldChanges held) => _paired is null
        ? []
        : [.. scan.Nodes.Where(node => node is { IsNew: true, Item: { Kind: LocalKind.File, ContentsId: null } } && held.HoldsContents(node))];

    /// <summary>
    /// Gives files that may not be sent, and of which the server has another version, the name of a second copy. Otherwise
    /// each would keep the other out for ever.
    /// </summary>
    /// <param name="files">Their stamps by path.</param>
    private void MakeRoom(Dictionary<string, string> files)
    {
        foreach ((string path, string stamp) in files)
        {
            int slash = path.LastIndexOf('/');
            HashSet<string> names = new(_local.Read(slash < 0 ? string.Empty : path[..slash], new Dictionary<string, SyncedItem>()).Select(item => item.Name), StringComparer.OrdinalIgnoreCase);

            if (_local.IsStill(path, stamp))
            {
                _local.Rename(path, NameCopy(path[(slash + 1)..], names.Contains));
            }
        }
    }

    /// <summary>The server's rules, and what it refused lately without having named a rule.</summary>
    private ChangeRules CurrentRules()
    {
        if (_author is null)
        {
            return ChangeRules.ReadingOnly;
        }

        foreach (string path in _refused.Where(refused => _clock.GetElapsedTime(refused.Value.At) >= BelieveRefusal).Select(refused => refused.Key).ToArray())
        {
            _refused.Remove(path);
        }

        NoteFirstRefusal();
        return _refused.Aggregate(_rules, (rules, refused) => rules.With(refused.Key, refused.Value.IsLock));
    }

    /// <summary>
    /// Notes what the server objects to, when it says so. What was left out already cannot be the reason again, and then
    /// something is wrong that trying again does not solve.
    /// </summary>
    private bool IsNewRefusal(SeafileException e)
    {
        bool isNew = e is { Error: SeafileError.FileLocked or SeafileError.FolderReadOnly, Item: { } item }
            && _refused.TryAdd(ChangeRules.RelativeTo(_place.Path, item), (e.Error == SeafileError.FileLocked, _clock.GetTimestamp()));
        NoteFirstRefusal();
        return isNew;
    }

    private void NoteFirstRefusal() =>
        Volatile.Write(ref _firstRefusal, _refused.Count == 0 ? long.MaxValue : _refused.Values.Min(refused => refused.At));

    /// <summary>Notes where something may not be sent, so that the next round looks there again.</summary>
    private int NoteHeld(HeldChanges held, LocalScan scan)
    {
        _heldFolders = held.FindFolders(scan, out int count);
        return count;
    }

    /// <summary>Brings in what changed on the server, and looks at what changed here.</summary>
    private async Task<CaughtUp> CatchUpAsync(
        string? headId,
        HeldChanges held,
        CancellationToken cancellation)
    {
        headId ??= await _client.GetHeadAsync(cancellation).ConfigureAwait(false);
        Commit present = await _client.GetCommitAsync(headId, cancellation).ConfigureAwait(false);
        _libraryName = present.LibraryName;

        if (await SaveRecord.FinishLastAsync(_client, present, _synced, _local, cancellation).ConfigureAwait(false))
        {
            _noticed.ForgetPaths();
        }

        await NoteStateAsync(present, cancellation).ConfigureAwait(false);
        string folderId = await _place.FindAsync(present.RootId, cancellation).ConfigureAwait(false);

        if (_ignoreFile is not null)
        {
            IgnoreRules ignored = await _ignoreFile.ReadAsync(present.RootId, cancellation).ConfigureAwait(false);

            if (!ignored.IsSameAs(_ignored))
            {
                _ignored = ignored;

                if (_isListKnown)
                {
                    // What was left out until now can be anywhere.
                    Notice(null);
                }
            }

            _isListKnown = true;
        }

        LocalScan scan = Scan();

        if (await ListFilledAsync(cancellation).ConfigureAwait(false))
        {
            scan = Scan();
        }

        UnseenFolders.ForgetListed(_synced, scan);

        if (await UnseenFolders.PutBackAsync(_tree, _synced, scan, _deletions.IsMeant, cancellation).ConfigureAwait(false))
        {
            scan = Scan();
        }

        PullResult pulled = await new Puller(_tree, _synced, _local, scan, NameCopy, _paired?.Contents, _removals).RunAsync(folderId, cancellation).ConfigureAwait(false);

        if (pulled.MovedFolders)
        {
            _noticed.ForgetPaths();
        }
        else
        {
            // A change that was noticed in a file just before it was moved has the folder it was in.
            _noticed.Add(pulled.MovedInto);
            _noticed.Notice(pulled.MovedInto);
        }

        if (pulled.Made > 0 || pulled.MovedFolders)
        {
            scan = Scan();
        }

        held.NoteStaying(scan);
        _unsettled = scan.FindUnsettledFolders();

        // This round can save a new folder without everything in it. From then on it is a known one, and those are only looked
        // into when they are named.
        _noticed.Add(_unsettled);
        int away = CountElsewhere(scan, held);
        return new CaughtUp(present, folderId, scan, pulled.Made, pulled.Waiting + scan.Uncertain + away) { Coming = pulled.Coming, HeldRemovals = pulled.HeldRemovals };
    }

    /// <summary>What there is on both sides once the server's changes were brought in.</summary>
    /// <param name="Present">The state the server is in.</param>
    /// <param name="FolderId">The synced folder in that state.</param>
    /// <param name="Scan">What is here.</param>
    /// <param name="Received">How many of the server's changes were made here.</param>
    /// <param name="Waiting">How many have to wait.</param>
    private sealed record CaughtUp(Commit Present, string FolderId, LocalScan Scan, int Received, int Waiting)
    {
        public int Coming { get; init; }

        public int HeldRemovals { get; init; }

        /// <summary>How a round ends that saves nothing.</summary>
        public SyncResult Result(int received, int waiting) => new(received, 0, waiting, 0, HasMore: false) { Coming = Coming, HeldRemovals = HeldRemovals };
    }

    /// <summary>
    /// Lists every folder that nobody opened and that something was moved into. This comes after looking at what is gone:
    /// whatever was gone by then is where it went by now.
    /// </summary>
    /// <param name="cancellation">Stops any requests this needs.</param>
    /// <returns>Whether there was any, so that the scan is out of date.</returns>
    private async Task<bool> ListFilledAsync(CancellationToken cancellation)
    {
        IReadOnlyList<FilledFolder> filled = _local.FindFilled();

        foreach (FilledFolder folder in filled)
        {
            await ShowContentsAsync(folder.Key, folder.Listing, cancellation).ConfigureAwait(false);
            _noticed.Add([folder.Path]);
        }

        return filled.Count > 0;
    }

    /// <summary>
    /// Finds out about what is gone whether it only went to another library, and has not reached the server there yet.
    /// </summary>
    /// <returns>How much of it did.</returns>
    private int CountElsewhere(LocalScan scan, HeldChanges held)
    {
        if (scan.Missing.Count == 0)
        {
            return 0;
        }

        held.NoteElsewhere(_findElsewhere());
        return scan.Missing.Count(held.IsElsewhere);
    }

    /// <summary>
    /// Notes which state the server is in. When it was put back to an earlier one, everything is compared afresh, which
    /// keeps what is newer here. Someone who may only read has nothing to send, and simply follows the server.
    /// </summary>
    private async Task NoteStateAsync(Commit present, CancellationToken cancellation)
    {
        if (_synced.LastState is { } last)
        {
            if (last.Id == present.Id)
            {
                return;
            }

            if (_author is not null && await ServerHistory.WentBackAsync(_client, last, present, cancellation).ConfigureAwait(false))
            {
                _synced.WasPutBack = true;
                _synced.ForgetAll();
            }
        }

        _synced.LastState = (present.Id, present.Created);
    }

    /// <summary>
    /// Whether to leave everything here for later because something is being deleted. What takes its place waits too:
    /// a folder that is deleted and made anew at once would otherwise meet its old self on the server.
    /// </summary>
    private bool IsStillDeleting(LocalScan scan) => scan.Missing.Count > 0 && _deletions.IsUnderWay;

    /// <summary>Takes hold of the folder for part of a round, once nothing is on its way to another library.</summary>
    private async Task EnterAsync(CancellationToken cancellation)
    {
        while (true)
        {
            await _pause.WaitAsync(cancellation).ConfigureAwait(false);
            await _gate.WaitAsync(cancellation).ConfigureAwait(false);

            if (!_pause.IsOn)
            {
                return;
            }

            _gate.Release();
        }
    }

    private string NameCopy(string name, Func<string, bool> isTaken) =>
        ConflictNames.For(name, _author?.DeviceName ?? string.Empty, _clock.GetLocalNow(), isTaken);

    /// <summary>
    /// Looks at what is here now where something may have changed, or everywhere from the moment a folder turns out to have
    /// moved.
    /// </summary>
    /// <exception cref="FolderLostException">Something is gone because the folder is no longer this app's.</exception>
    private LocalScan Scan()
    {
        IReadOnlyCollection<string>? folders = _noticed.UnderWay;

        if (folders is null)
        {
            _noticed.LookAtAll();
        }

        LocalScan scan = LocalScan.Run(_local, _synced, folders, LeftOut);

        if (scan.HasMovedFolders)
        {
            _noticed.Widen();
        }

        // Another ordinary folder in the place of this one, such as a restored copy, can have files of all the same names.
        // Nothing would be missing then, but older files would be sent over newer ones.
        bool isCertain = _paired is null && scan.Missing.Count == 0;
        return isCertain || _local.IsIntact ? scan : throw new FolderLostException();
    }

    /// <summary>Takes away what is shown here although its contents are nowhere any more.</summary>
    private void RemoveGone(IEnumerable<LocalNode> gone)
    {
        foreach (LocalNode node in gone)
        {
            LocalItem item = node.Item;
            _local.Remove(node.Path, new SyncedItem(item.Key ?? 0, SyncedTree.Top, new FolderEntry(item.Name, item.ContentsId!, false, item.Size, item.Modified, string.Empty)));
        }
    }
}

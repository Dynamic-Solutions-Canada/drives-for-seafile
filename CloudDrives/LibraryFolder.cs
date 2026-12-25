using NLog;
using SeafileSync.Contents;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace CloudDrives;

/// <summary>What the libraries of an account share.</summary>
/// <param name="State">What is remembered between runs.</param>
/// <param name="Blocks">Parts of files that were read lately.</param>
/// <param name="Connect">Makes the connection to a library.</param>
/// <param name="Device">This computer.</param>
/// <param name="Author">Who changes are saved as.</param>
/// <param name="Slots">Limits how many libraries are synced side by side.</param>
internal sealed record LibraryServices(
    StateDatabase State,
    BlockCache Blocks,
    Func<string, SyncClient> Connect,
    Device Device,
    Author Author,
    SemaphoreSlim Slots);

/// <summary>
/// One library as a drive shows it: its folder, how its files are read, and the rounds that keep it the same as on the
/// server. Rounds go on by themselves, one at a time, so that a long one holds up no other library.
/// </summary>
internal sealed class LibraryFolder : IDisposable
{
    /// <summary>A round shorter than this is not worth showing.</summary>
    private static readonly TimeSpan ShowAfter = TimeSpan.FromSeconds(1);

    /// <summary>How long the list of unsent changes waits for a round that is just changing the folder.</summary>
    private static readonly TimeSpan ListPatience = TimeSpan.FromSeconds(1);

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly LibraryServices _services;
    private readonly SyncClient _client;
    private readonly LibrarySync _sync;
    private readonly SyncedTree _synced;
    private readonly DocumentLocks _documents;
    private readonly ItemProtection _protection;
    private readonly CancellationTokenSource _stop = new();
    private readonly RetryDelay _retry = new();

    private Task _round = Task.CompletedTask;

    /// <summary>Stops the round that is going on, but none after it.</summary>
    private volatile CancellationTokenSource? _roundStop;

    private volatile bool _isPaused;
    private SyncResult? _last;
    private LibraryTrouble _trouble;
    private volatile bool _isShownBusy;
    private volatile bool _isGone;

    /// <summary>Whether something changed here since the last round began.</summary>
    private volatile bool _isNoticed;

    /// <summary>Whether a round was due for such a change while one was still going on.</summary>
    private volatile bool _isDue;

    /// <summary>The state of the library on the server that the last complete round brought here.</summary>
    private string? _shownHead;

    private bool _isAnnounced;

    /// <param name="driveKey">The drive it is in.</param>
    /// <param name="driveFolder">The drive's folder.</param>
    /// <param name="shown">What was shown of it before.</param>
    /// <param name="canWrite">Whether the account may change it.</param>
    /// <param name="services">What all libraries share.</param>
    /// <param name="download">Told about files that are to be kept on this computer and are not here.</param>
    /// <param name="moved">Knows what was moved between the drive's libraries.</param>
    public LibraryFolder(string driveKey, string driveFolder, MirrorState shown, bool canWrite, LibraryServices services, Action<string> download, MovedItems moved)
    {
        (DriveKey, FolderName, CanWrite, _services) = (driveKey, shown.FolderName, canWrite, services);
        _client = services.Connect(shown.LibraryId);
        Path = System.IO.Path.Combine(driveFolder, shown.FolderName);
        Local = new PlaceholderFolder(Path, shown.LibraryId, download);
        Reader = new FileReader(_client, services.Blocks);
        _synced = services.State.OpenTree(driveKey, shown.LibraryId);
        _documents = new DocumentLocks(_client, _synced, Local);
        _protection = new ItemProtection(_synced, Local);
        Local.OwnerFilesSeen += _documents.NoticeFolder;
        Local.Moving += () => moved.Stir(FolderName);
        _sync = new LibrarySync(_client, services.State, driveKey, Local, canWrite ? services.Author : null, null, () => moved.FindFrom(shown.LibraryId));

        // Something may have been moved here while the app was not running.
        moved.Expect(shown.FolderName);
    }

    /// <summary>
    /// Raised on any thread when a document that is open here turned out to be locked by someone else, which the server's
    /// rules did not say yet.
    /// </summary>
    public event Action? RulesOutdated;

    /// <summary>Raised on any thread when <see cref="State"/> may have changed. The argument tells whether a round ended.</summary>
    public event Action<LibraryFolder, bool>? Changed;

    public string DriveKey { get; }

    public string LibraryId => _client.LibraryId;

    /// <summary>The folder's name in the drive.</summary>
    public string FolderName { get; }

    public string Path { get; }

    /// <summary>False when the account may only look at the library.</summary>
    public bool CanWrite { get; }

    public PlaceholderFolder Local { get; }

    public FileReader Reader { get; }

    /// <summary>Whether the next round should follow at once instead of at the next check.</summary>
    public bool IsUrgent => _retry.IsOver && (_isDue || _last?.HasMore == true);

    public LibraryState State => new(DriveKey, LibraryId, FolderName)
    {
        IsSyncing = _isShownBusy,
        Waiting = _last?.Waiting ?? 0,
        NotAllowed = CanWrite ? _last?.NotAllowed ?? 0 : 0,
        HoldsDeletions = _last?.HeldDeletions > 0,
        Trouble = IsGone ? LibraryTrouble.Gone : _trouble,
    };

    /// <summary>
    /// Whether the server no longer has the library, or no longer shows it to this account, while it is still shown here.
    /// </summary>
    public bool IsGone
    {
        get => _isGone;
        set => _isGone = value;
    }

    /// <summary>
    /// Whether to let everything wait that is sent or brought in by itself. A round that is going on is stopped, and does the
    /// rest later. Opening files and folders goes on, and so do locks, which protect what waits here.
    /// </summary>
    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            _isPaused = value;

            if (value)
            {
                StopRound();
            }
        }
    }

    /// <summary>What nobody here may change for now, as the server last said it.</summary>
    public ChangeRules Rules
    {
        get => _sync.Rules;
        set => _sync.Rules = value;
    }

    /// <summary>Whether something may be deleted, as far as the server's rules go.</summary>
    /// <param name="item">What it stands for. Null for something this app did not make.</param>
    /// <param name="relative">Where it is, with forward slashes.</param>
    public bool MayDelete(PlaceholderIdentity? item, string relative) => Rules.IsEmpty || Rules.MayDelete(OnServer(item, relative));

    /// <summary>Whether something may be renamed, or moved to another place in the library.</summary>
    /// <param name="item">What it stands for. Null for something this app did not make.</param>
    /// <param name="relative">Where it is, with forward slashes.</param>
    /// <param name="target">Where it is to be.</param>
    public bool MayMove(PlaceholderIdentity? item, string relative, string target) =>
        Rules.IsEmpty || (Rules.MayChange(OnServer(item, relative)) && !Rules.IsReadOnly(target));

    /// <summary>Notes that a program made or deleted a file that says who has a document open.</summary>
    /// <param name="relative">The file, with forward slashes.</param>
    /// <param name="isGone">Whether it was deleted.</param>
    public void NoticeOwnerFile(string relative, bool isGone)
    {
        if (!isGone)
        {
            _documents.NoticeCreated(relative);
        }

        _ = Task.Run(UpdateDocumentsAsync);
    }

    /// <summary>Protects what may not be changed here, and locks or unlocks documents. Never fails.</summary>
    public async Task UpdateDocumentsAsync()
    {
        if (!CanWrite)
        {
            return;
        }

        try
        {
            _protection.Update(Rules);

            if (_documents.HasWork && await _documents.UpdateAsync(Rules, _stop.Token).ConfigureAwait(false))
            {
                RulesOutdated?.Invoke();
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
            // The library is being closed.
        }
        catch (Exception e)
        {
            Logger.Warn(e, "Locks could not be looked after");
        }
    }

    /// <summary>What the person can do now about the lock of a file.</summary>
    /// <param name="relative">Where it is, with forward slashes.</param>
    public LockOffer FindLockOffer(string relative) => CanWrite ? _documents.OfferFor(Rules, OnServer(relative)) : LockOffer.None;

    /// <summary>Locks a file, or ends its lock, because the person chose to.</summary>
    /// <param name="relative">Where it is, with forward slashes.</param>
    /// <param name="isLock">Whether to lock it.</param>
    /// <exception cref="SeafileException">The server refused, or could not be reached.</exception>
    public Task SetLockAsync(string relative, bool isLock) => _documents.SetByHandAsync(OnServer(relative), isLock, _stop.Token);

    /// <summary>Finds out what the server knows something as.</summary>
    /// <param name="relative">Where it is here, with forward slashes. Empty for the library itself.</param>
    /// <returns>Null when there is nothing.</returns>
    public DriveItem? Describe(string relative)
    {
        string name = relative.Length == 0 ? FolderName : relative[(relative.LastIndexOf('/') + 1)..];

        if (relative.Length == 0)
        {
            return new DriveItem(LibraryId, string.Empty, name, IsFolder: true, IsOnServer: true);
        }

        using OpenedItem? item = OpenedItem.Open(Local.FullPath(relative), Others.MayWrite);

        if (item is null)
        {
            return null;
        }

        string? path = item.Identity is { } identity && identity.LibraryId == LibraryId ? _synced.PathOf(identity.Key) : null;
        return new DriveItem(LibraryId, path ?? relative, name, item.Attributes.HasFlag(FileAttributes.Directory), path is not null)
        {
            UnchangedContents = item.IsUnchanged ? item.Identity?.FileId : null,
        };
    }

    /// <summary>Lists what changed here and is not on the server yet. Empty for a library that may only be read.</summary>
    public async Task<IReadOnlyList<UnsentFile>> FindUnsentAsync()
    {
        try
        {
            IReadOnlyList<UnsentItem> items = CanWrite ? await _sync.FindUnsentAsync(ListPatience, _stop.Token).ConfigureAwait(false) : [];
            return [.. items.Select(item => new UnsentFile(Local.FullPath(item.Path), $"{FolderName}/{item.Path}", item))];
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException || PlaceholderFolder.IsExpected(e))
        {
            // The library is being closed, or its folder cannot be looked at now.
            return [];
        }
    }

    /// <summary>The name the server knows a file by that has this name here.</summary>
    private string OnServer(string relative)
    {
        using OpenedItem? item = OpenedItem.Open(System.IO.Path.Combine(Path, relative.Replace('/', '\\')), Others.MayWrite);
        return OnServer(item?.Identity, relative);
    }

    /// <summary>
    /// The name the server knows something by. It can be another than here for a moment, until a new name was sent.
    /// </summary>
    private string OnServer(PlaceholderIdentity? item, string relative) =>
        item?.LibraryId == LibraryId && item.Key != SyncedTree.Top && _synced.PathOf(item.Key) is { } path ? path : relative;

    /// <summary>Notes that something may have changed here.</summary>
    /// <param name="folder">The folder it is in, with forward slashes, or null when it could be anywhere.</param>
    public void Notice(string? folder)
    {
        if (folder is not null)
        {
            Local.ExpectIn(folder);
        }

        _sync.Notice(folder);
        _isNoticed = true;
    }

    /// <inheritdoc cref="LibrarySync.NoticeDeletion"/>
    public void NoticeDeletion(string folder)
    {
        _sync.NoticeDeletion(folder);
        _isNoticed = true;
    }

    /// <inheritdoc cref="LibrarySync.MeanDeletion"/>
    public void MeanDeletion(long key) => _sync.MeanDeletion(key);

    /// <inheritdoc cref="LibrarySync.HoldAsync"/>
    public Task<IDisposable> HoldAsync(TimeSpan patience) => _sync.HoldAsync(patience);

    /// <summary>Tries again now what failed, for when the person asks for it or the connection is back.</summary>
    public void Refresh() => _retry.Reset();

    /// <inheritdoc cref="LibrarySync.ListAsync"/>
    public Task<bool> ListAsync(long key, IFolderListing listing, CancellationToken cancellation) => _sync.ListAsync(key, listing, cancellation);

    /// <summary>Agrees to the deletions that are held.</summary>
    public void AllowDeletions()
    {
        _sync.AllowDeletions();
        _isNoticed = true;
    }

    /// <summary>
    /// Takes back the deletions that are held. The files are shown again shortly after. When that is not possible now,
    /// they stay held.
    /// </summary>
    public async Task UndoDeletionsAsync()
    {
        try
        {
            await _sync.UndoDeletionsAsync(_stop.Token).ConfigureAwait(false);
            Notice(null);
        }
        catch (Exception e) when (e is OperationCanceledException || PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("Deletions could not be taken back now: {0}", e.Message);
        }
    }

    /// <summary>Starts a round if there is anything to do and none is going on.</summary>
    /// <param name="head">The state the server says the library is in.</param>
    public void StartRound(string head)
    {
        Local.MarkClosed();
        _ = Task.Run(UpdateDocumentsAsync);

        if (_isPaused)
        {
            return;
        }

        if (!_round.IsCompleted)
        {
            _isDue = _isNoticed;
        }
        else if (_retry.IsOver && (head != _shownHead || _sync.HasWork))
        {
            _round = Task.Run(() => RunAsync(head, isLast: false));
        }
    }

    /// <summary>
    /// Sends what is still unsent before the library is taken away. It gives up after a while, since what was not sent
    /// stays on this computer anyway.
    /// </summary>
    public async Task FinishAsync(TimeSpan limit)
    {
        try
        {
            await _round.WaitAsync(limit).ConfigureAwait(false);

            if (CanWrite && _sync.HasWork)
            {
                _round = Task.Run(() => RunAsync(null, isLast: true));
                await _round.WaitAsync(limit).ConfigureAwait(false);
            }
        }
        catch (TimeoutException)
        {
            Logger.Info("Sending the last changes took too long");
        }

        await EndLocksAsync(limit).ConfigureAwait(false);
    }

    /// <summary>Gives free what this computer locked, because nobody will do it later.</summary>
    private async Task EndLocksAsync(TimeSpan limit)
    {
        try
        {
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            stop.CancelAfter(limit);
            await _documents.EndAllAsync(stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or SeafileException)
        {
            // The server lets them run out by itself.
            Logger.Info("Not every lock could be ended: {0}", e.Message);
        }
    }

    /// <summary>Stops a round that is going on, and lets no other start.</summary>
    public async Task StopAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _round.ConfigureAwait(false);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _sync.Dispose();
        _documents.Dispose();
        _stop.Dispose();
    }

    private void StopRound()
    {
        try
        {
            _roundStop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It just ended by itself.
        }
    }

    /// <summary>One round. Never fails: what went wrong shows in <see cref="State"/>.</summary>
    /// <param name="head">The state the server says the library is in. Asked for when null.</param>
    /// <param name="isLast">Whether the library is taken away next, so that this goes on during a pause too.</param>
    private async Task RunAsync(string? head, bool isLast)
    {
        bool hasSlot = false;
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _roundStop = isLast ? null : stop;

        if (_isPaused && !isLast)
        {
            // It was paused just before the line above.
            return;
        }

        try
        {
            await _services.Slots.WaitAsync(stop.Token).ConfigureAwait(false);
            hasSlot = true;
            _isNoticed = false;
            _isDue = false;
            using CancellationTokenSource shown = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            _ = ShowBusyAsync(shown.Token);

            try
            {
                await AnnounceAsync().ConfigureAwait(false);
                _last = await _sync.RunAsync(head, stop.Token).ConfigureAwait(false);
                Logger.Info("Synced a library: {0}", _last);
                _trouble = _last.NoSpace ? LibraryTrouble.NoSpace : LibraryTrouble.None;
                _shownHead = head;

                if (_last.NoSpace)
                {
                    _retry.Fail();
                }
                else
                {
                    _retry.Reset();
                }
            }
            finally
            {
                await shown.CancelAsync().ConfigureAwait(false);
                _isShownBusy = false;
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Logger.Info("A library was paused in the middle of a round");
        }
        catch (Exception e)
        {
            Fail(e);
        }
        finally
        {
            if (hasSlot)
            {
                _services.Slots.Release();
            }
        }

        // What was just sent may have been the last of a closed document.
        await UpdateDocumentsAsync().ConfigureAwait(false);
        Changed?.Invoke(this, true);
    }

    private void Fail(Exception e)
    {
        _retry.Fail();
        _trouble = TroubleFor(e);

        if (e is SeafileException { IsTemporary: true } || PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("A library has to wait: {0}", e.Message);
        }
        else
        {
            Logger.Warn(e, "A library could not be synced");
        }
    }

    /// <summary>
    /// What to show for a failure. A server that cannot be reached is not the library's trouble, and is shown for the
    /// whole account.
    /// </summary>
    private static LibraryTrouble TroubleFor(Exception e) => e switch
    {
        SeafileException { IsTemporary: true } or SeafileException { Error: SeafileError.SignInRejected } => LibraryTrouble.None,
        SeafileException { Error: SeafileError.QuotaExceeded } => LibraryTrouble.NoSpace,
        SeafileException { Error: SeafileError.PermissionDenied or SeafileError.FileLocked or SeafileError.FolderReadOnly } => LibraryTrouble.NotAllowed,

        // The drive is made anew at the next check.
        FolderLostException => LibraryTrouble.None,
        SeafileException { Error: SeafileError.LibraryCorrupted } => LibraryTrouble.Damaged,
        SeafileException { Error: SeafileError.WebsiteOnly } => LibraryTrouble.WebsiteOnly,
        SeafileException { Error: SeafileError.LibraryDeleted or SeafileError.NotFound } => LibraryTrouble.None,
        _ => LibraryTrouble.Other,
    };

    private async Task ShowBusyAsync(CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(ShowAfter, cancellation).ConfigureAwait(false);
            _isShownBusy = true;
            Changed?.Invoke(this, false);
        }
        catch (OperationCanceledException)
        {
            // It was over before that.
        }
    }

    /// <summary>
    /// Has the server list this computer among those that use the library. Syncing does not depend on it, so a server
    /// that will not is not an error.
    /// </summary>
    private async Task AnnounceAsync()
    {
        if (_isAnnounced)
        {
            return;
        }

        try
        {
            await _client.AnnounceAsync(_services.Device, _stop.Token).ConfigureAwait(false);
        }
        catch (SeafileException e) when (e.Error == SeafileError.UnexpectedAnswer)
        {
            Logger.Warn("The server did not list this computer for a library: {0}", e.Message);
        }

        _isAnnounced = true;
    }
}

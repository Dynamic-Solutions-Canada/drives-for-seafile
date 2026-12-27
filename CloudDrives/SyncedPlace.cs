using NLog;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Protocol;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>What keeps one place on this computer the same as its place on the server.</summary>
/// <param name="Client">The connection to the library.</param>
/// <param name="Sync">Makes both sides the same.</param>
/// <param name="Documents">Locks documents that are open here.</param>
/// <param name="Protection">Protects what may not be changed here.</param>
internal sealed record SyncParts(SyncClient Client, LibrarySync Sync, DocumentLocks Documents, ItemProtection Protection);

/// <summary>
/// A folder on this computer and what it is the same as on the server: a library in a drive, or an ordinary folder. Rounds
/// keep it so. They go on by themselves, one at a time, so that a long one holds up no other place.
/// </summary>
internal abstract class SyncedPlace : IDisposable
{
    /// <summary>A round shorter than this is not worth showing.</summary>
    private static readonly TimeSpan ShowAfter = TimeSpan.FromSeconds(1);

    /// <summary>How long the list of unsent changes waits for a round that is just changing the folder.</summary>
    private static readonly TimeSpan ListPatience = TimeSpan.FromSeconds(1);

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly LibraryServices _services;
    private readonly SyncClient _client;
    private readonly LibrarySync _sync;
    private readonly DocumentLocks _documents;
    private readonly ItemProtection _protection;
    private readonly CancellationTokenSource _stop = new();
    private readonly RetryDelay _retry = new();

    private Task _round = Task.CompletedTask;

    /// <summary>Stops the round that is going on, but none after it.</summary>
    private volatile CancellationTokenSource? _roundStop;

    private volatile bool _isPaused;
    private volatile bool _isGone;
    private SyncResult? _last;
    private LibraryTrouble _trouble;
    private volatile bool _isShownBusy;

    /// <summary>Whether something changed here since the last round began.</summary>
    private volatile bool _isNoticed;

    /// <summary>Whether a round was due for such a change while one was still going on.</summary>
    private volatile bool _isDue;

    /// <summary>The state of the library on the server that the last complete round brought here.</summary>
    private string? _shownHead;

    /// <summary>The state that the last round was started for, whether or not it is over.</summary>
    private string? _startedHead;

    private bool _isAnnounced;

    /// <param name="services">What all of the account's libraries share.</param>
    /// <param name="parts">What keeps both sides the same.</param>
    /// <param name="canWrite">Whether the account may change the library.</param>
    protected SyncedPlace(LibraryServices services, SyncParts parts, bool canWrite)
    {
        (_services, CanWrite) = (services, canWrite);
        (_client, _sync, _documents, _protection) = parts;
    }

    /// <summary>
    /// Raised on any thread when a document that is open here turned out to be locked by someone else, which the server's
    /// rules did not say yet.
    /// </summary>
    public event Action? RulesOutdated;

    /// <summary>Raised on any thread when <see cref="State"/> may have changed. The argument tells whether a round ended.</summary>
    public event Action<SyncedPlace, bool>? Changed;

    /// <summary>The drive it is in, or what a synced folder is remembered by.</summary>
    public abstract string DriveKey { get; }

    /// <summary>What it is called here.</summary>
    public abstract string Name { get; }

    /// <summary>Its folder on this computer.</summary>
    public abstract string Path { get; }

    public string LibraryId => _client.LibraryId;

    /// <inheritdoc cref="LibrarySync.LibraryName"/>
    public string? LibraryName => _sync.LibraryName;

    /// <summary>False when the account may only look at the library.</summary>
    public bool CanWrite { get; }

    /// <summary>Whether the next round should follow at once instead of at the next check.</summary>
    public bool IsUrgent => _retry.IsOver && (_isDue || _last?.HasMore == true);

    public virtual LibraryState State => new(DriveKey, LibraryId, Name)
    {
        IsSyncing = _isShownBusy,
        Waiting = _last?.Waiting ?? 0,
        NotAllowed = TellsOfUnsent ? _last?.NotAllowed ?? 0 : 0,
        HoldsDeletions = _last?.HeldDeletions > 0,
        HoldsRemovals = _last?.HeldRemovals > 0,
        Trouble = _isGone ? LibraryTrouble.Gone : _trouble,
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
                OnPaused();
            }
        }
    }

    /// <summary>What nobody here may change for now, as the server last said it.</summary>
    public ChangeRules Rules
    {
        get => _sync.Rules;
        set => _sync.Rules = value;
    }

    /// <summary>What the person chose about files that are left out otherwise. Another choice has the next round look everywhere.</summary>
    public SyncChoices Choices
    {
        get => _sync.Choices;
        set
        {
            if (value != _sync.Choices)
            {
                _sync.Choices = value;
                _isNoticed = true;
            }
        }
    }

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
        if (!CanWrite || !IsThere)
        {
            return;
        }

        try
        {
            UpdateProtection();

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
    /// <param name="relative">Where it is here, with forward slashes. Empty for the folder itself.</param>
    /// <returns>Null when there is nothing.</returns>
    public abstract DriveItem? Describe(string relative);

    /// <summary>Lists what changed here and is not on the server yet.</summary>
    public async Task<IReadOnlyList<UnsentFile>> FindUnsentAsync()
    {
        try
        {
            IReadOnlyList<UnsentItem> items = TellsOfUnsent ? await _sync.FindUnsentAsync(ListPatience, _stop.Token).ConfigureAwait(false) : [];
            return [.. items.Select(item => new UnsentFile(FullPath(item.Path), $"{Name}/{item.Path}", item))];
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException || PlaceholderFolder.IsExpected(e))
        {
            // The library is being closed, or its folder cannot be looked at now.
            return [];
        }
    }

    /// <summary>Notes that something may have changed here.</summary>
    /// <param name="folder">The folder it is in, with forward slashes, or null when it could be anywhere.</param>
    public virtual void Notice(string? folder)
    {
        _sync.Notice(folder);
        _isNoticed = true;
    }

    /// <inheritdoc cref="LibrarySync.NoticeDeletion"/>
    public void NoticeDeletion(string folder)
    {
        _sync.NoticeDeletion(folder);
        _isNoticed = true;
    }

    /// <summary>Notes that something was made, changed, or is gone.</summary>
    /// <param name="relative">Where it is or was, with forward slashes.</param>
    /// <param name="isGone">Whether it was deleted or moved away.</param>
    public void NoticeItem(string relative, bool isGone)
    {
        int slash = relative.LastIndexOf('/');
        string folder = slash >= 0 ? relative[..slash] : string.Empty;

        if (OwnerFiles.IsOwnerFile(relative[(slash + 1)..]))
        {
            NoticeOwnerFile(relative, isGone);
        }
        else if (isGone)
        {
            NoticeDeletion(folder);
        }
        else
        {
            Notice(folder);
        }
    }

    /// <summary>Tries again now what failed, for when the person asks for it or the connection is back.</summary>
    public virtual void Refresh() => _retry.Reset();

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
        bool isReady = GetReady();
        _ = Task.Run(UpdateDocumentsAsync);

        if (_isPaused || !isReady)
        {
            return;
        }

        if (!_round.IsCompleted)
        {
            // What came in after it started is not in it, whichever side it is from.
            _isDue = _isNoticed || head != _startedHead;
        }
        else if (_retry.IsOver && (_isDue || head != _shownHead || _sync.HasWork))
        {
            _startedHead = head;
            _round = Task.Run(() => RunAsync(head, isLast: false));
        }
    }

    /// <summary>
    /// Sends what is still unsent before the library is taken away. It gives up after a while, since what was not sent
    /// stays on this computer anyway.
    /// </summary>
    public virtual async Task FinishAsync(TimeSpan limit)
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
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool isDisposing)
    {
        _stop.Cancel();
        _sync.Dispose();
        _documents.Dispose();
        _stop.Dispose();
    }

    /// <summary>Cancelled when the place is let go.</summary>
    protected CancellationToken Closing => _stop.Token;

    /// <summary>Looks after what has to be right before a round.</summary>
    /// <returns>Whether one can be started now.</returns>
    protected virtual bool GetReady() => true;

    /// <summary>Whether the folder is there. Nobody looks at what is open in it, or protects anything, while it is not.</summary>
    protected virtual bool IsThere => true;

    /// <summary>
    /// Whether to say what is not on the server. A drive has no need to for a library that may only be read, because Windows
    /// refuses every change in it.
    /// </summary>
    protected virtual bool TellsOfUnsent => CanWrite;

    /// <summary>One round. It is given up when the app is closed or the person pauses syncing.</summary>
    protected virtual Task<SyncResult> RunRoundAsync(string? head, CancellationToken cancellation) => _sync.RunAsync(head, cancellation);

    /// <summary>Stops whatever goes on by itself besides the rounds.</summary>
    protected virtual void OnPaused()
    {
    }

    /// <summary>The rules by which files here are protected from being changed.</summary>
    protected virtual ChangeRules ProtectedBy => Rules;

    /// <summary>Protects what <see cref="ProtectedBy"/> says, and nothing else.</summary>
    protected void UpdateProtection() => _protection.Update(ProtectedBy);

    /// <summary>The full path of something in the folder.</summary>
    /// <param name="relative">Where it is, with forward slashes.</param>
    protected abstract string FullPath(string relative);

    /// <summary>The name the server knows a file by that has this name here, seen from the folder.</summary>
    protected abstract string OnServer(string relative);

    /// <summary>What to show for a failure.</summary>
    protected virtual LibraryTrouble TroubleFor(Exception e) => SharedTroubleFor(e);

    /// <summary>Has another round follow, even when one is going on that may be past what this is about.</summary>
    protected void MarkDue()
    {
        _isNoticed = true;
        _isDue = true;
    }

    protected void RaiseChanged(bool isRoundOver) => Changed?.Invoke(this, isRoundOver);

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
                _last = await RunRoundAsync(head, stop.Token).ConfigureAwait(false);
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
    private static LibraryTrouble SharedTroubleFor(Exception e) => e switch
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

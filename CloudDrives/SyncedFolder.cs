using NLog;
using SeafileSync.Folders;
using SeafileSync.Protocol;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>
/// An ordinary folder of this computer, such as Documents, that is kept the same as a folder on the server. It belongs to the
/// person: nothing here ever takes it away.
/// </summary>
internal sealed class SyncedFolder : SyncedPlace, IAsyncDisposable
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly FolderSync _folder;
    private readonly IDisk _disk;

    /// <summary>Null while the folder is not there.</summary>
    private ChangeWatcher? _watcher;

    /// <summary>What is wrong with the folder itself, as of the last look at it.</summary>
    private volatile LibraryTrouble _folderTrouble;

    /// <summary>Whether it is about to be let go, so that nothing in it may be protected any more.</summary>
    private volatile bool _isEnding;

    private SyncedFolder(FolderPair pair, FolderSync folder, SyncClient client, IDisk disk, bool canWrite, LibraryServices services)
        : base(services, new SyncParts(client, folder.Sync, folder.Documents, folder.Protection), canWrite)
    {
        (Pair, _folder, _disk) = (pair, folder, disk);
        _folder.Downloads.Arrived += OnArrived;
        _folder.Downloads.Refused += (path, e) => Logger.Info("A file could not be downloaded: {0} {1}", System.IO.Path.GetExtension(path), e.Message);
    }

    /// <summary>Raised, on any thread, when a round is due because of something that happened here.</summary>
    public event Action? RoundDue;

    public FolderPair Pair { get; }

    public override string DriveKey => Pair.StateKey;

    public override string Name => System.IO.Path.GetFileName(Pair.Folder);

    public override string Path => Pair.Folder;

    public override LibraryState State
    {
        get
        {
            LibraryState state = base.State;
            FileDownloads downloads = _folder.Downloads;
            LibraryTrouble trouble = _folderTrouble != LibraryTrouble.None ? _folderTrouble : state.Trouble;

            return state with
            {
                IsSyncing = state.IsSyncing || downloads.IsWorking,
                NotDownloaded = downloads.Failed,
                IsReadOnly = !CanWrite,
                Trouble = trouble == LibraryTrouble.None && downloads.IsShortOfRoom ? LibraryTrouble.DiskFull : trouble,
            };
        }
    }

    /// <summary>Starts looking after a folder. Nothing is compared before the first round.</summary>
    /// <param name="pair">The folder, and what it is synced with.</param>
    /// <param name="canWrite">Whether the account may change the library.</param>
    /// <param name="services">What all of the account's libraries share.</param>
    public static SyncedFolder Open(FolderPair pair, bool canWrite, LibraryServices services)
    {
        SyncClient client = services.Connect(pair.LibraryId);
        WindowsDisk disk = new();
        FolderSync folder = new(client, services.State, services.Blocks, disk, pair, canWrite ? services.Author : null, transfers: services.Transfers);
        return new SyncedFolder(pair, folder, client, disk, canWrite, services);
    }

    /// <summary>Whether something is in the folder.</summary>
    /// <param name="fullPath">The full path.</param>
    /// <param name="relative">Where in the folder it is, with forward slashes. Empty for the folder itself.</param>
    public bool Contains(string fullPath, out string relative)
    {
        bool isInside = fullPath.StartsWith(Path + "\\", StringComparison.OrdinalIgnoreCase);
        relative = isInside ? fullPath[(Path.Length + 1)..].Replace('\\', '/') : string.Empty;
        return isInside || fullPath.Equals(Path, StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public override DriveItem? Describe(string relative)
    {
        string name = relative.Length == 0 ? Name : relative[(relative.LastIndexOf('/') + 1)..];
        DiskItem? item = Find(relative);

        if (item is null or { Kind: LocalKind.Link })
        {
            return null;
        }

        string? place = relative.Length == 0 ? string.Empty : _folder.PlaceOnServer(relative);
        string path = string.Join('/', new[] { Pair.CloudPath, place ?? relative }.Where(part => part.Length > 0));
        return new DriveItem(LibraryId, path, name, item.Kind == LocalKind.Folder, IsOnServer: place is not null);
    }

    public override void Refresh()
    {
        base.Refresh();
        _folder.Downloads.Refresh();
    }

    /// <summary>Agrees that what was deleted on the server, and is held, is deleted here too.</summary>
    public void AllowRemovals()
    {
        _folder.Sync.AllowRemovals();
        Notice(null);
    }

    /// <summary>
    /// Keeps what was deleted on the server, and is held. It is sent there again. When that is not possible now, it stays held.
    /// </summary>
    public async Task KeepRemovedAsync()
    {
        try
        {
            await _folder.Sync.KeepRemovedAsync(Closing).ConfigureAwait(false);
            Notice(null);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException || PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("Files could not be kept now: {0}", e.Message);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Files that others have locked were made read-only here. They are the person's own again after this.</remarks>
    public override async Task FinishAsync(TimeSpan limit)
    {
        await base.FinishAsync(limit).ConfigureAwait(false);
        _isEnding = true;

        try
        {
            // Also when Windows uses another folder now: this one is still the person's.
            if (FindFolderTrouble() is LibraryTrouble.None or LibraryTrouble.FolderMoved)
            {
                UpdateProtection();
            }
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("Locked files may have stayed read-only: {0}", e.Message);
        }
    }

    /// <summary>Stops looking after the folder. All that is in it stays, apart from downloads that were not finished.</summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _watcher?.Dispose();
        await _folder.DisposeAsync().ConfigureAwait(false);
        Dispose();
    }

    protected override bool IsThere => _folder.IsIntact;

    /// <inheritdoc/>
    /// <remarks>Nothing keeps the person from changing files in their own folder, so they have to know that these stay here.</remarks>
    protected override bool TellsOfUnsent => true;

    protected override ChangeRules ProtectedBy => _isEnding ? ChangeRules.None : base.ProtectedBy;

    /// <inheritdoc/>
    /// <remarks>
    /// While the folder is not there, there is nothing to sync, and that is no failure to wait longer and longer after: the
    /// disk may be connected again at any moment.
    /// </remarks>
    protected override bool GetReady()
    {
        LibraryTrouble before = _folderTrouble;
        _folderTrouble = FindFolderTrouble();

        if (_folderTrouble != LibraryTrouble.None)
        {
            _watcher?.Dispose();
            _watcher = null;
        }
        else if (_watcher is not { IsWatching: true })
        {
            StartWatching();
        }

        if (_folderTrouble != before)
        {
            RaiseChanged(isRoundOver: false);
        }

        return _folderTrouble == LibraryTrouble.None && !_isEnding;
    }

    protected override async Task<SyncResult> RunRoundAsync(string? head, CancellationToken cancellation)
    {
        SyncResult result = await _folder.RunAsync(head, cancellation).ConfigureAwait(false);

        if (IsPaused)
        {
            _folder.Downloads.Pause();
        }

        _ = TellWhenDownloadedAsync();
        return result;
    }

    protected override void OnPaused() => _folder.Downloads.Pause();

    protected override LibraryTrouble TroubleFor(Exception e) => e switch
    {
        // The next look at the folder says what it is.
        FolderLostException => LibraryTrouble.None,
        CloudFolderGoneException => LibraryTrouble.CloudFolderGone,
        _ => base.TroubleFor(e),
    };

    protected override string FullPath(string relative) => _folder.FullPath(relative);

    protected override string OnServer(string relative) => _folder.PlaceOnServer(relative) ?? relative;

    private DiskItem? Find(string relative)
    {
        try
        {
            return _disk.Find(_folder.FullPath(relative));
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            return null;
        }
    }

    private LibraryTrouble FindFolderTrouble()
    {
        if (_folder.IsIntact)
        {
            return LibraryTrouble.None;
        }

        try
        {
            string? present = _disk.IdentityOf(Pair.Folder);
            return present is null ? LibraryTrouble.FolderMissing : present == Pair.Identity ? LibraryTrouble.FolderMoved : LibraryTrouble.FolderReplaced;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nobody may look into it now, which does not make it another folder.
            return LibraryTrouble.FolderMissing;
        }
    }

    /// <summary>Has Windows tell about changes, and looks at everything once, because nobody told about those before.</summary>
    private void StartWatching()
    {
        _watcher?.Dispose();
        _watcher = null;

        try
        {
            _watcher = new ChangeWatcher(Pair.Folder, OnNoticed, () => RoundDue?.Invoke());
            _watcher.Start();
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // It went away just now. The next check finds out.
            Logger.Info("A folder cannot be watched: {0}", e.Message);
        }

        Notice(null);
    }

    /// <param name="path">What changed, relative to the folder, or null when it could be anything.</param>
    /// <param name="isGone">Whether it was deleted or moved away.</param>
    /// <returns>False for this app's own downloads. A long one would otherwise have the server asked every few seconds.</returns>
    private bool OnNoticed(string? path, bool isGone)
    {
        if (path is null)
        {
            Notice(null);
            return true;
        }

        if (DownloadNames.IsDownload(System.IO.Path.GetFileName(path)))
        {
            return false;
        }

        string relative = path.Replace('\\', '/');
        _folder.NoticeItem(relative, isGone);
        NoticeItem(relative, isGone);
        return true;
    }

    private void OnArrived()
    {
        MarkDue();
        RoundDue?.Invoke();
    }

    /// <summary>Has the app show that nothing is being downloaded any more.</summary>
    private async Task TellWhenDownloadedAsync()
    {
        if (_folder.Downloads.IsWorking)
        {
            await _folder.Downloads.WhenIdleAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            RaiseChanged(isRoundOver: false);
        }
    }
}

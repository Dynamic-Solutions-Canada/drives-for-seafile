using NLog;
using SeafileSync.Contents;
using SeafileSync.Local;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace CloudDrives;

/// <summary>What a drive needs to know to be shown.</summary>
/// <param name="AccountId">The account it belongs to.</param>
/// <param name="Key">Which of the account's drives it is.</param>
/// <param name="Label">Its name in Explorer's sidebar.</param>
/// <param name="ParentFolder">Where its folder is made when it is new.</param>
/// <param name="Icon">Its icon, as "file,index".</param>
/// <param name="TakesNewLibraries">Whether a new folder directly in it becomes a new library.</param>
internal sealed record DriveOptions(string AccountId, string Key, string Label, string ParentFolder, string Icon, bool TakesNewLibraries);

/// <summary>
/// One drive in Explorer: a folder registered with Windows that has a folder for each of its libraries, and folders around
/// those that others shared.
/// </summary>
internal sealed class MountedDrive : IDriveContents, IAsyncDisposable
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>How long to wait for a round that is looking at a folder before that folder may move to another library.</summary>
    private static readonly TimeSpan RoundPatience = TimeSpan.FromSeconds(2);

    /// <summary>How long a move may take once it is allowed. Within a drive nothing is copied, so it is quick.</summary>
    private static readonly TimeSpan MovePatience = TimeSpan.FromSeconds(10);

    private readonly DriveOptions _options;
    private readonly LibraryServices _services;
    private readonly KeptFiles _keptFiles;
    private readonly LibrarySet _libraries;
    private readonly MovedItems _moved;
    private readonly DriveConnection _connection;
    private readonly ChangeWatcher _watcher;
    private readonly CancellationTokenSource _stop = new();

    private MountedDrive(DriveOptions options, string folder, LibraryServices services)
    {
        (_options, _services, Folder) = (options, services, folder);
        _keptFiles = new KeptFiles(folder, ListNow, services.Transfers);
        _moved = new MovedItems(new MovedPlaces(folder));
        _libraries = new LibrarySet(options, folder, services, _keptFiles.Download, _moved);
        _libraries.Changed += OnLibraryChanged;
        _watcher = new ChangeWatcher(
            folder,
            (path, isGone) =>
            {
                OnNoticed(path, isGone);
                return true;
            },
            () => ChangesSettled?.Invoke());
        _connection = DriveConnection.Open(folder, this);
        _connection.Failed += e => Failed?.Invoke(e);
    }

    /// <summary>Raised when the server could not supply something.</summary>
    public event Action<Exception>? Failed;

    /// <summary>Raised once things are quiet after something was changed on this computer.</summary>
    public event Action? ChangesSettled;

    /// <summary>Raised when a library's state may have changed. The argument tells whether a round ended.</summary>
    public event Action<LibraryFolder, bool>? LibraryChanged;

    public string Label => _options.Label;

    public string Folder { get; }

    public bool TakesNewLibraries => _options.TakesNewLibraries;

    public LibrarySet Libraries => _libraries;

    /// <inheritdoc cref="DriveConnection.IsDiskShort"/>
    public bool IsDiskShort => _connection.IsDiskShort;

    /// <summary>Registers a drive if need be, and connects it.</summary>
    /// <param name="options">The drive.</param>
    /// <param name="services">What all libraries share.</param>
    /// <param name="cancellation">Stops waiting for Windows to register it.</param>
    /// <exception cref="DriveObstacleException">The person has to do something about it first.</exception>
    public static async Task<MountedDrive> MountAsync(DriveOptions options, LibraryServices services, CancellationToken cancellation)
    {
        string id = SyncRoots.IdFor(options.AccountId, options.Key);
        RegisteredRoot? registered = SyncRoots.Find(id);
        string? last = registered?.Folder ?? services.State.GetDriveFolder(options.Key);

        string? identity = services.State.GetDriveFolderIdentity(options.Key);

        if (last is not null && LostFolder.BringBack(last, identity))
        {
            // Windows does not list a drive while its folder is missing, although it still has it.
            registered = SyncRoots.Find(id);
        }

        if (registered is not null && Directory.Exists(registered.Folder))
        {
            if (registered.Label != options.Label)
            {
                await SyncRoots.RegisterAsync(registered with { Label = options.Label }, options.Icon, cancellation).ConfigureAwait(false);
            }
        }
        else
        {
            // Either new, or something took it away without this app. What was not downloaded is gone then. What is left in
            // its folder is compared with the server from the start, because starting from what was remembered would take
            // everything missing for something that was deleted.
            string folder = DrivePlace.FolderFor(options, last, services.State);
            services.State.RemoveMirrors(options.Key);
            Directory.CreateDirectory(folder);
            registered = new RegisteredRoot(id, folder, options.Label);

            try
            {
                await SyncRoots.RegisterAsync(registered, options.Icon, cancellation).ConfigureAwait(false);
            }
            catch (Exception e) when (PlaceholderFolder.IsExpected(e))
            {
                throw new DriveObstacleException(new DriveObstacle(folder, DriveObstacleKind.Refused), e);
            }
        }

        // Its number is only asked for once it is connected. Until then the last one stays, in case it does not get that far.
        services.State.SaveDriveFolder(options.Key, registered.Folder, registered.Folder == last ? identity : null);
        MountedDrive drive = new(options, registered.Folder, services);

        try
        {
            drive.Start();
            services.State.SaveDriveFolder(options.Key, registered.Folder, LostFolder.IdentityOf(registered.Folder));
            return drive;
        }
        catch
        {
            // Or the next attempt would find it connected already.
            await drive.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Opens the libraries that were shown last, and answers what Windows asked meanwhile.</summary>
    private void Start()
    {
        FolderProtection.RefuseNewItems(Folder, foldersToo: !_options.TakesNewLibraries);
        _watcher.Start();
        _libraries.OpenKnown();
        _connection.StartAnswering();
        _keptFiles.Start();
    }

    /// <summary>Stops the drive working until the next start. Its files stay where they are.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _watcher.Dispose();
        _keptFiles.Dispose();
        await _libraries.StopAsync().ConfigureAwait(false);
        _connection.Dispose();
    }

    /// <summary>Finds which library something is in, and where in it.</summary>
    /// <param name="fullPath">The file or folder.</param>
    /// <returns>The library and the place in it, with forward slashes. Null for anything that is not inside a library.</returns>
    public (LibraryFolder Library, string Relative)? Find(string fullPath)
    {
        if (!fullPath.StartsWith(Folder + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return _libraries.Locate(fullPath[(Folder.Length + 1)..]) is { Below.Length: > 0 } found ? (found.Library, ToRelative(found.Below)) : null;
    }

    /// <summary>Finds out what the server knows a file, a folder or a library in this drive as. Null for anything else.</summary>
    public DriveItem? FindItem(string fullPath)
    {
        return fullPath.StartsWith(Folder + "\\", StringComparison.OrdinalIgnoreCase) && _libraries.Locate(fullPath[(Folder.Length + 1)..]) is { } found
            ? found.Library.Describe(ToRelative(found.Below))
            : null;
    }

    /// <summary>Lets everything wait that is sent or downloaded by itself, or no longer.</summary>
    public void SetPaused(bool isPaused)
    {
        foreach (LibraryFolder library in _libraries.All.Where(library => library.IsPaused != isPaused))
        {
            library.IsPaused = isPaused;
        }

        if (_keptFiles.IsPaused != isPaused)
        {
            _keptFiles.IsPaused = isPaused;
            _keptFiles.Retry();
        }
    }

    /// <summary>Tries again to download or free files that could not be before.</summary>
    public void RetryKeptFiles() => _keptFiles.Retry();

    public async Task<bool> ListAsync(PlaceholderIdentity folder, string path, Question question, CancellationToken cancellation)
    {
        if (_libraries.Find(folder.LibraryId) is not { } library)
        {
            return false;
        }

        FolderListing listing = new(library.Local, Path.Combine(Folder, path), question);
        bool isKnown = await library.ListAsync(folder.Key, listing, cancellation).ConfigureAwait(false);

        if (!isKnown && _libraries.Locate(path)?.Library != library)
        {
            // A move to this library was cut short, and what was in the folder is shown again where it came from.
            question.CompleteFolder();
            return true;
        }

        return isKnown;
    }

    public async Task ReadAsync(
        PlaceholderIdentity identity,
        long offset,
        long length,
        Func<long, ReadOnlyMemory<byte>, CancellationToken, ValueTask> deliver,
        CancellationToken cancellation)
    {
        // A file that was moved here still has its contents in the library it came from until it was sent, whether or
        // not that library is in this drive.
        FileReader reader = _libraries.Find(identity.LibraryId)?.Reader ?? new FileReader(_services.Connect(identity.LibraryId), _services.Blocks);

        // Windows asks for a large file in several parts.
        using (_services.Transfers.Begin(TransferDirection.Download, (identity.LibraryId, identity.Key)))
        {
            await reader.ReadAsync(identity.FileId!, offset, length, deliver, cancellation).ConfigureAwait(false);
        }
    }

    public bool MayDelete(PlaceholderIdentity? item, string path, bool isMeant)
    {
        if (_libraries.Locate(path) is not (LibraryFolder library, string below))
        {
            // A folder that is no library yet may go. The drive itself may not, nor what holds libraries.
            return path.Length > 0 && !IsHolder(item, path);
        }

        if (below.Length == 0 || !library.CanWrite)
        {
            return false;
        }

        if (!library.MayDelete(item, ToRelative(below)))
        {
            return false;
        }

        // Windows lets a folder go that looks empty, and one that was never opened always does. It cannot be listed
        // first, because Windows keeps it to itself until this is answered.
        if (isMeant && item?.LibraryId == library.LibraryId)
        {
            library.MeanDeletion(item.Key);
        }

        return true;
    }

    public async ValueTask<bool> MayMoveAsync(PlaceholderIdentity? item, string path, string? target)
    {
        if (target is not null && _libraries.IsHolder(LibraryPlaces.FolderOf(target)))
        {
            // Nothing but libraries goes there.
            return false;
        }

        if (_libraries.Locate(path) is not (LibraryFolder library, string below))
        {
            return path.Length > 0 && !IsHolder(item, path);
        }

        if (below.Length == 0 || !library.CanWrite)
        {
            return false;
        }

        (LibraryFolder? goal, string goalBelow) = target is not null && _libraries.Locate(target) is { } there ? there : (null, string.Empty);
        string goalPath = ToRelative(goalBelow);
        goal?.Local.ExpectIn(goalPath.Contains('/') ? goalPath[..goalPath.LastIndexOf('/')] : string.Empty);

        if (goal == library)
        {
            // Within the library nothing has to be known about what is in a folder.
            _moved.Stir(library.Place);
            return library.MayMove(item, ToRelative(below), goalPath);
        }

        // For the library it leaves, this is a deletion.
        if (!library.MayDelete(item, ToRelative(below)) || goal?.Rules.IsReadOnly(goalPath) == true)
        {
            return false;
        }

        if (target is null)
        {
            // It leaves the drive, and then Windows asks for everything in it by itself.
            return true;
        }

        _moved.Expect(goal?.Place ?? FirstOf(target));

        if (IsFolder(Path.Combine(Folder, path)))
        {
            // Nobody else lists what is in it on the way to another library. Until that is done, neither looks at it.
            IReadOnlyList<IDisposable> holds = await HoldAsync([.. new[] { library, goal }.OfType<LibraryFolder>()]).ConfigureAwait(false);
            _ = Task.Run(() => FinishMoveAsync(path, target, holds), CancellationToken.None);
        }

        return true;
    }

    /// <summary>Has all of these libraries wait, or none when that fails for one, which would then never sync again.</summary>
    private static async Task<IReadOnlyList<IDisposable>> HoldAsync(IReadOnlyList<LibraryFolder> libraries)
    {
        List<IDisposable> holds = [];

        try
        {
            foreach (LibraryFolder library in libraries)
            {
                holds.Add(await library.HoldAsync(RoundPatience).ConfigureAwait(false));
            }

            return holds;
        }
        catch
        {
            LetGo(holds);
            throw;
        }
    }

    private static void LetGo(IReadOnlyList<IDisposable> holds)
    {
        foreach (IDisposable hold in holds)
        {
            hold.Dispose();
        }
    }

    /// <summary>
    /// Lists whatever nobody opened yet in a folder that is on its way to another library, once it is there. Its
    /// library then knows what to send. The library it comes from still has the lists.
    /// </summary>
    private async Task FinishMoveAsync(string path, string target, IReadOnlyList<IDisposable> holds)
    {
        try
        {
            if (await IsGoneAsync(Path.Combine(Folder, path)).ConfigureAwait(false))
            {
                await ListAllAsync(Path.Combine(Folder, target), _stop.Token).ConfigureAwait(false);
                OnNoticed(target, isGone: false);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // The drive is being closed. The folder is shown again where it was at the next start.
        }
        catch (Exception e)
        {
            // What was not listed is shown again where it was, and the rest arrives.
            Logger.Warn(e, "A folder that was moved to another library could not be listed");
            Failed?.Invoke(e);
        }
        finally
        {
            LetGo(holds);
        }
    }

    /// <summary>Waits until something was moved away. It never is when another program has it open.</summary>
    private async Task<bool> IsGoneAsync(string fullPath)
    {
        for (long start = Environment.TickCount64; Environment.TickCount64 - start < MovePatience.TotalMilliseconds;)
        {
            if (PlaceholderFolder.AttributesOf(fullPath) is null)
            {
                return true;
            }

            await Task.Delay(50, _stop.Token).ConfigureAwait(false);
        }

        return false;
    }

    private static bool IsFolder(string fullPath) => PlaceholderFolder.AttributesOf(fullPath)?.HasFlag(FileAttributes.Directory) == true;

    private static bool IsUnseenFolder(string fullPath) =>
        PlaceholderFolder.AttributesOf(fullPath) is { } attributes
        && attributes.HasFlag(FileAttributes.Directory)
        && attributes.HasFlag(Placeholders.NotFullyHere);

    private static string ToRelative(string path) => path.Replace('\\', '/');

    /// <summary>The name of the folder directly in the drive that something is in, or its own.</summary>
    private static string FirstOf(string path) => path.IndexOf('\\', StringComparison.Ordinal) is >= 0 and int end ? path[..end] : path;

    /// <summary>Whether something is a folder that only holds libraries.</summary>
    /// <param name="item">What it stands for. Null for something this app did not make.</param>
    /// <param name="path">Where it is.</param>
    private bool IsHolder(PlaceholderIdentity? item, string path) => item?.IsHolder == true || _libraries.IsHolder(path);

    /// <summary>Lists a folder and every folder below it that nobody opened yet.</summary>
    private async Task ListAllAsync(string fullPath, CancellationToken cancellation)
    {
        if (!IsFolder(fullPath))
        {
            return;
        }

        if (IsUnseenFolder(fullPath))
        {
            await ListNowAsync(fullPath, cancellation).ConfigureAwait(false);
        }

        foreach (ListedItem item in ListedItem.In(fullPath).Where(item => item.Kind == LocalKind.Folder))
        {
            await ListAllAsync(Path.Combine(fullPath, item.Name), cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Lists a folder without anyone opening it, and waits until it is.</summary>
    private void ListNow(string fullPath) => ListNowAsync(fullPath, CancellationToken.None).GetAwaiter().GetResult();

    private async Task ListNowAsync(string fullPath, CancellationToken cancellation)
    {
        PlaceholderIdentity? identity;

        using (OpenedItem? folder = OpenedItem.Open(fullPath, Others.MayWrite))
        {
            identity = folder?.Identity;
        }

        if (identity is not null && _libraries.Find(identity.LibraryId) is { } library)
        {
            await library.ListAsync(identity.Key, new FolderListing(library.Local, fullPath, null), cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Tells the library that something in it changed.</summary>
    /// <param name="path">What changed, relative to the drive, or null when it could be anything.</param>
    /// <param name="isGone">Whether it was deleted or moved away.</param>
    private void OnNoticed(string? path, bool isGone)
    {
        if (path is null)
        {
            Logger.Info("Too much changed at once to say what, so every folder is looked at");

            foreach (LibraryFolder library in _libraries.All)
            {
                library.Notice(null);
            }

            return;
        }

        if (_libraries.Locate(path) is { Below.Length: > 0 } changed)
        {
            changed.Library.NoticeItem(ToRelative(changed.Below), isGone);
        }
    }

    private void OnLibraryChanged(LibraryFolder library, bool isRoundOver)
    {
        if (isRoundOver)
        {
            // A file has to be on the server before its space here can be freed.
            _keptFiles.Retry();
        }

        LibraryChanged?.Invoke(library, isRoundOver);
    }
}

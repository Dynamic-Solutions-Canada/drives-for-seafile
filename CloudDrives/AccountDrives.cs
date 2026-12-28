using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using NLog;
using SeafileSync.Contents;
using SeafileSync.Drives;
using SeafileSync.Folders;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace CloudDrives;

/// <summary>How an account's drives are doing.</summary>
public enum DrivesStatus
{
    /// <summary>The server has not answered yet since the app started.</summary>
    Connecting,

    /// <summary>The drives and the server have the same, apart from what <see cref="AccountDrives.Libraries"/> says.</summary>
    UpToDate,

    /// <summary>Changes are being sent or brought in.</summary>
    Syncing,

    /// <summary>
    /// The server cannot be reached. Files that were downloaded still open. This ends by itself.
    /// </summary>
    Offline,

    /// <summary>The server no longer accepts the sign-in. The person has to sign in again.</summary>
    SignedOut,

    /// <summary>The person has everything wait that happens by itself. Files still open.</summary>
    Paused,

    /// <summary>
    /// The same because the connection is metered, and the person does not want it used. This ends by itself with another
    /// connection.
    /// </summary>
    Metered,
}

/// <summary>What the app decides about an account's drives.</summary>
public sealed record AccountDrivesOptions
{
    /// <summary>Tells this account from the person's others. Letters and digits, and the same for good.</summary>
    public required string AccountId { get; init; }

    /// <summary>The folder new drives are made in.</summary>
    public required string ParentFolder { get; init; }

    /// <summary>The drives' icon, as "file,index".</summary>
    public required string Icon { get; init; }

    public required Device Device { get; init; }

    /// <summary>The server's own name for the account, which it lists changes under.</summary>
    public required string AccountName { get; init; }

    /// <summary>Names a drive in Explorer.</summary>
    public required Func<Drive, string> LabelOf { get; init; }

    /// <summary>Whether the drive with this key is turned on. Asked again every time the drives are arranged.</summary>
    public required Func<Drive, bool> IsOn { get; init; }

    /// <summary>What the folders around shared libraries are called. Asked again every time the drives are arranged.</summary>
    public required Func<SharedFolderNames> SharedFolders { get; init; }

    /// <summary>
    /// The folders of this computer that are synced with folders on the server. Asked again every time the drives are
    /// arranged, and from another thread than the app's.
    /// </summary>
    public Func<IReadOnlyList<FolderPair>> Folders { get; init; } = () => [];

    /// <summary>Until when the person paused syncing in an earlier run. Null when they did not.</summary>
    public DateTimeOffset? PausedUntil { get; init; }

    /// <summary>What the person chose about syncing. Changed later with <see cref="AccountDrives.Preferences"/>.</summary>
    public SyncPreferences Preferences { get; init; } = new(new SyncChoices(), UsesMeteredConnections: false);

    /// <summary>
    /// Says whether the connection is metered, in a test that cannot change that. Null to ask Windows.
    /// </summary>
    internal Func<bool>? IsMetered { get; init; }

    /// <summary>
    /// How long the server has to go on saying that a library is gone before it is taken away here. A server that is just
    /// starting, or a page put up in its place, says the same for a moment.
    /// </summary>
    internal TimeSpan BelieveGoneAfter { get; init; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Shows one account's drives, and keeps them and its synced folders up to date for as long as the app runs. Everything here goes on by itself:
/// the app starts it, changes what is turned on, and shows the status.
/// </summary>
public sealed class AccountDrives : IAsyncDisposable
{
    /// <summary>
    /// How often to ask whether anything changed. One small request covers every library. The official programs ask as
    /// often. A server that sends messages has the app ask sooner, see <see cref="ServerMessages"/>.
    /// </summary>
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(30);

    /// <summary>How long to wait at least when a pause is about to end.</summary>
    private static readonly TimeSpan ShortestWait = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// How often to ask which libraries there are, which is a larger answer and rarely changes. The server sends no message
    /// about a new library or department. About a new name it does, and then the list is asked for at once.
    /// </summary>
    private static readonly TimeSpan ListEvery = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long to leave a drive alone that Windows did not take. Trying again and again can leave dead entries in Explorer.
    /// </summary>
    private static readonly TimeSpan RefusedDriveRests = TimeSpan.FromMinutes(5);

    /// <summary>The longest wait before trying to reach the server again. Attempts are cheap, and nothing tells when it is back.</summary>
    private static readonly TimeSpan LongestAbsence = TimeSpan.FromMinutes(1);

    /// <summary>How long the network takes to work after Windows says that it changed.</summary>
    private static readonly TimeSpan NetworkSettles = TimeSpan.FromSeconds(2);

    /// <summary>How long to try to send the last changes before a drive is taken away.</summary>
    private static readonly TimeSpan LastRoundLimit = TimeSpan.FromSeconds(60);

    /// <summary>How many libraries to ask about side by side.</summary>
    private const int ParallelQuestions = 4;

    /// <summary>How many libraries to sync side by side, so that one large upload does not hold up the others.</summary>
    private const int ParallelRounds = 3;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly SeafileHttp _http;
    private readonly AccountClient _account;
    private readonly StateDatabase _state;
    private readonly AccountDrivesOptions _options;
    private readonly LibraryConnections _connections;
    private readonly LibraryServices _services;
    private readonly Transfers _transfers = new();
    private readonly SemaphoreSlim _slots = new(ParallelRounds, ParallelRounds);
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>The drives that are shown, by key. Changed by the worker only, but looked up from other threads too.</summary>
    private readonly ConcurrentDictionary<string, MountedDrive> _mounted = [];

    private readonly SyncedFolderSet _folders;
    private readonly GoneLibraries _gone;
    private readonly RulesWatch _rules;
    private readonly ServerMessages _messages;

    /// <summary>What each library was called when it was last synced, by its ID.</summary>
    private readonly ConcurrentDictionary<string, string> _names = [];

    private readonly RetryDelay _retry = new();

    /// <summary>Spaces out attempts to make new folders into libraries while the server refuses.</summary>
    private readonly RetryDelay _newLibraryRetry = new();

    /// <summary>The libraries that are not shown because the server keeps them to its website.</summary>
    private HashSet<string> _websiteOnly = [];

    private readonly Lock _shownLock = new();

    /// <summary>What was last announced with <see cref="Changed"/>.</summary>
    private (DrivesStatus Status, IReadOnlyList<LibraryState> Libraries) _shown = (DrivesStatus.Connecting, []);

    /// <summary>Drives that are turned on and not shown, because the person has to do something first.</summary>
    private readonly ConcurrentDictionary<string, DriveObstacle> _obstacles = [];

    /// <summary>New folders the server would not make a library for.</summary>
    private volatile IReadOnlyList<LibraryState> _refusedFolders = [];

    /// <summary>Until when syncing is paused, as UTC ticks, so that it can be read from any thread. In the past when it is not.</summary>
    private long _pausedUntil;

    /// <summary>Whether the person had paused syncing when the libraries were last told whether to wait.</summary>
    private volatile bool _wasPausedByPerson;

    private readonly MeteredConnection _connection = new();
    private volatile SyncPreferences _preferences;

    private Task _work = Task.CompletedTask;
    private long _nextList;

    /// <summary>When to try drives again that Windows did not take.</summary>
    private long _nextRefused;

    /// <summary>How reaching the server went, whatever the libraries are doing.</summary>
    private volatile DrivesStatus _serverStatus;

    /// <summary>Whether the last attempt to reach the server failed because the connection was not secure.</summary>
    private volatile bool _isNotSecure;

    /// <param name="http">The connection to the server. Not disposed of here.</param>
    /// <param name="account">The signed-in account.</param>
    /// <param name="state">What is remembered about the account. Not disposed of here.</param>
    /// <param name="options">What the app decides.</param>
    public AccountDrives(SeafileHttp http, AccountClient account, StateDatabase state, AccountDrivesOptions options)
    {
        _http = http;
        _account = account;
        _state = state;
        _options = options;
        _pausedUntil = options.PausedUntil?.UtcTicks ?? 0;
        _preferences = options.Preferences;
        _connections = new LibraryConnections(http, account, state);
        _rules = new RulesWatch(http);
        _messages = new ServerMessages(http);
        _messages.Changed += Wake;
        _messages.ConnectionChanged += OnMessagesChanged;
        Author author = new(options.AccountName, options.Device.Id, options.Device.Name, options.Device.AppVersion);
        _services = new LibraryServices(state, new BlockCache(), _connections.For, options.Device, author, _slots, _transfers);
        _transfers.Changed += () => Changed?.Invoke();
        _gone = new GoneLibraries(IsRefusedAsync, options.BelieveGoneAfter);
        _folders = new SyncedFolderSet(_services);
        _folders.Changed += OnPlaceChanged;
        _folders.RoundDue += Wake;
        _folders.RulesOutdated += Wake;
    }

    /// <summary>
    /// Raised, on any thread, when <see cref="Status"/>, <see cref="Libraries"/>, <see cref="Available"/> or
    /// <see cref="Transfers"/> changes.
    /// </summary>
    public event Action? Changed;

    public DrivesStatus Status => _serverStatus switch
    {
        DrivesStatus.UpToDate when IsPausedByPerson => DrivesStatus.Paused,
        DrivesStatus.UpToDate when IsKeptFromConnection => DrivesStatus.Metered,
        DrivesStatus.UpToDate when Libraries.Any(library => library.IsSyncing) => DrivesStatus.Syncing,
        _ => _serverStatus,
    };

    /// <summary>
    /// The files that are being sent and downloaded, once that takes longer than a moment. Files that a program opens are
    /// among them, which <see cref="Status"/> says nothing about.
    /// </summary>
    public TransferCounts Transfers => _transfers.Shown;

    /// <summary>Whether the server cannot be used because its certificate is not valid, or this computer's clock is wrong.</summary>
    public bool IsNotSecure => _isNotSecure && _serverStatus == DrivesStatus.Offline;

    /// <summary>Whether everything has to wait that is sent or brought in by itself.</summary>
    private bool IsPaused => IsPausedByPerson || IsKeptFromConnection;

    private bool IsPausedByPerson => DateTime.UtcNow.Ticks < Volatile.Read(ref _pausedUntil);

    /// <summary>Whether the connection is metered and the person does not want it used.</summary>
    private bool IsKeptFromConnection => !_preferences.UsesMeteredConnections && (_options.IsMetered?.Invoke() ?? _connection.IsMetered);

    /// <summary>The libraries in drives, and the synced folders, that there is something to say about. The rest are the same on both sides.</summary>
    public IReadOnlyList<LibraryState> Libraries =>
    [
        .. Places.Select(place => place.State)
            .Concat(_mounted.Values.SelectMany(drive => drive.Libraries.Leftovers))
            .Concat(_refusedFolders)
            .Where(state => state.IsNoteworthy),
    ];

    /// <summary>Every library in a drive, and every synced folder.</summary>
    private IEnumerable<SyncedPlace> Places => _mounted.Values.SelectMany(drive => drive.Libraries.All).Concat<SyncedPlace>(_folders.All);

    /// <summary>Every drive the account could have, for choosing from. Empty until the server first answers.</summary>
    public IReadOnlyList<Drive> Available { get; private set; } = [];

    /// <summary>Starts showing the drives. Those of the last run appear without waiting for the server.</summary>
    public void Start()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        _connection.Changed += OnPauseChanged;
        _work = Task.Run(RunAsync);
    }

    /// <summary>
    /// Asks the server now what is new, for when the person looks. Unlike <see cref="Refresh"/> it leaves alone what is waiting
    /// after a failure, because looking must not interrupt anything.
    /// </summary>
    public void Look()
    {
        _nextList = 0;
        Wake();
    }

    /// <summary>Checks everything now, for when the person changed what is turned on, or asked for it.</summary>
    public void Refresh()
    {
        _nextList = 0;
        _nextRefused = 0;
        _newLibraryRetry.Reset();
        TryAgainNow();
    }

    /// <summary>
    /// Has everything wait that is sent or brought in by itself. What is being sent stops, and goes on afterwards. Files and
    /// folders still open.
    /// </summary>
    /// <param name="until">When it goes on by itself. Null to go on now.</param>
    public void PauseUntil(DateTimeOffset? until)
    {
        Volatile.Write(ref _pausedUntil, until?.UtcTicks ?? 0);
        OnPauseChanged();
    }

    /// <summary>What the person chose about syncing. Another choice counts at once.</summary>
    public SyncPreferences Preferences
    {
        get => _preferences;
        set
        {
            if (value != _preferences)
            {
                _preferences = value;
                OnPauseChanged();
            }
        }
    }

    /// <summary>Something may have to wait from now on, or no longer.</summary>
    private void OnPauseChanged()
    {
        ApplyPause();
        RaiseIfChanged();
        Wake();
    }

    /// <summary>
    /// Lists everything in the drives and synced folders that the server does not have like this yet. It is quick, does not ask the server, and
    /// may be asked every few seconds.
    /// </summary>
    public async Task<IReadOnlyList<UnsentFile>> FindUnsentAsync()
    {
        List<UnsentFile> found = [];

        foreach (SyncedPlace place in Places)
        {
            found.AddRange(await place.FindUnsentAsync().ConfigureAwait(false));
        }

        foreach (MountedDrive drive in _mounted.Values.Where(drive => drive.TakesNewLibraries))
        {
            found.AddRange(FindUnmadeLibraries(drive));
        }

        return found;
    }

    /// <summary>What the server knows a file, a folder or a library as. Null for anything outside this account's drives and synced folders.</summary>
    public DriveItem? FindItem(string fullPath) =>
        _mounted.Values.Select(drive => drive.FindItem(fullPath)).FirstOrDefault(item => item is not null)
        ?? (_folders.Locate(fullPath) is { } found ? found.Folder.Describe(found.Relative) : null);

    /// <summary>Agrees to deletions that are held because there are so many. They are then made on the server too.</summary>
    public void AllowDeletions(string driveKey, string libraryId)
    {
        FindPlace(driveKey, libraryId)?.AllowDeletions();
        Wake();
    }

    /// <summary>Takes back deletions that are held. The files are shown here again.</summary>
    public async Task UndoDeletionsAsync(string driveKey, string libraryId)
    {
        if (FindPlace(driveKey, libraryId) is { } place)
        {
            await place.UndoDeletionsAsync().ConfigureAwait(false);
            Wake();
        }
    }

    /// <summary>Agrees that what was deleted on the server is deleted in a synced folder too, although it is so much.</summary>
    /// <param name="folderKey">The folder, by <see cref="FolderPair.StateKey"/>.</param>
    public void AllowRemovals(string folderKey)
    {
        _folders.Find(folderKey)?.AllowRemovals();
        Wake();
    }

    /// <summary>Keeps what was deleted on the server and is held in a synced folder. It is sent there again.</summary>
    /// <param name="folderKey">The folder, by <see cref="FolderPair.StateKey"/>.</param>
    public async Task KeepRemovedAsync(string folderKey)
    {
        if (_folders.Find(folderKey) is { } folder)
        {
            await folder.KeepRemovedAsync().ConfigureAwait(false);
            Wake();
        }
    }

    /// <summary>What the person can do about the locks of files that are selected together. Answers at once.</summary>
    /// <param name="fullPaths">The files, all of them in drives or synced folders of this account. Otherwise there is nothing to do.</param>
    public LockOffer FindLockOffer(IEnumerable<string> fullPaths) => _rules.HasLocks
        ? LockChoice.ForAll(fullPaths.Select(path => Find(path) is { } found ? found.Place.FindLockOffer(found.Relative) : LockOffer.None))
        : LockOffer.None;

    /// <summary>Locks files for everyone else, or ends that, because the person chose to.</summary>
    /// <param name="fullPaths">The files. Those in no drive or synced folder of this account are left out.</param>
    /// <param name="isLock">Whether to lock them.</param>
    /// <exception cref="SeafileException">The server refused, or could not be reached. The files before that one are done.</exception>
    public async Task SetLocksAsync(IEnumerable<string> fullPaths, bool isLock)
    {
        try
        {
            foreach (string path in fullPaths)
            {
                if (Find(path) is { } found)
                {
                    await found.Place.SetLockAsync(found.Relative, isLock).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            // What the server says about locks now is what the menu offers next.
            Wake();
        }
    }

    /// <summary>Sends what is still unsent, before the drives are taken away. Gives up after a while.</summary>
    public Task FinishAsync() =>
        Task.WhenAll(Places.Select(place => place.FinishAsync(LastRoundLimit)));

    /// <summary>The folders behind the drives that are shown.</summary>
    public IEnumerable<string> Folders => _mounted.Values.Select(drive => drive.Folder);

    /// <summary>True once a drive can be opened.</summary>
    public bool IsShown(string driveKey) => _mounted.ContainsKey(driveKey);

    /// <summary>Opens a drive in Explorer. Does nothing while the drive is not shown.</summary>
    public void Open(string driveKey)
    {
        if (!_mounted.TryGetValue(driveKey, out MountedDrive? drive))
        {
            return;
        }

        string address = SyncRoots.AddressOf(SyncRoots.IdFor(_options.AccountId, driveKey)) ?? drive.Folder;

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{address}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception e)
        {
            Logger.Warn(e, "Explorer did not start");
        }
    }

    /// <summary>
    /// The folder of a drive that is turned off, when files are left in it that never reached the server. They are sent
    /// once the drive is turned on again. Null when there are none.
    /// </summary>
    public string? FindLeftFolder(string driveKey) =>
        !_mounted.ContainsKey(driveKey) && _state.GetDriveFolder(driveKey) is { } folder && !SyncRoots.IsInDrive(folder) && Directory.Exists(folder)
            ? folder
            : null;

    /// <summary>
    /// The folders of drives that the account does not have any more, for example because the person left a department,
    /// and in which files are left that never reached the server. Empty until the server first answers.
    /// </summary>
    public IReadOnlyList<string> FindLeftOverFolders()
    {
        if (Available.Count == 0)
        {
            return [];
        }

        HashSet<string?> current = [.. Available.Select(drive => _state.GetDriveFolder(drive.Key)), .. _mounted.Values.Select(drive => drive.Folder)];
        return [.. _state.GetDriveFolders().Where(folder => !current.Contains(folder) && !DrivePlace.IsFree(folder))];
    }

    /// <summary>What keeps a drive that is turned on from being shown. Null when nothing does.</summary>
    public DriveObstacle? FindObstacle(string driveKey) => _obstacles.GetValueOrDefault(driveKey);

    /// <summary>
    /// Whether a file could not be opened because the disk is almost full, and it still is. Up to date whenever
    /// <see cref="Changed"/> is raised.
    /// </summary>
    public bool IsDiskShort { get; private set; }

    /// <summary>Whether something keeps any drive from being shown.</summary>
    public bool HasObstacles => !_obstacles.IsEmpty;

    /// <summary>Takes away every drive of the account. Only while not running.</summary>
    /// <param name="accountId">The account.</param>
    /// <param name="state">What is remembered about it.</param>
    /// <param name="downloaded">What happens to files that were downloaded. Those that never reached the server stay in any case.</param>
    /// <returns>The folders in which files are left.</returns>
    public static IReadOnlyList<string> RemoveAll(string accountId, StateDatabase state, DownloadedFiles downloaded = DownloadedFiles.Delete)
    {
        foreach (string key in KnownKeys(accountId))
        {
            DriveRemoval.Remove(accountId, key, state, downloaded);
        }

        return [.. state.GetDriveFolders().Where(Directory.Exists)];
    }

    public async ValueTask DisposeAsync()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _connection.Dispose();
        await _stop.CancelAsync().ConfigureAwait(false);
        await _messages.DisposeAsync().ConfigureAwait(false);
        await _work.ConfigureAwait(false);
        await _folders.DisposeAsync().ConfigureAwait(false);

        foreach (MountedDrive drive in _mounted.Values)
        {
            await drive.DisposeAsync().ConfigureAwait(false);
        }

        _stop.Dispose();
        _wake.Dispose();
        _slots.Dispose();
        _transfers.Dispose();
    }

    private async Task RunAsync()
    {
        try
        {
            Prune();
            await MountKnownAsync().ConfigureAwait(false);
            await OpenFoldersAsync().ConfigureAwait(false);

            while (true)
            {
                TimeSpan wait = await CheckAsync().ConfigureAwait(false);
                await _wake.WaitAsync(wait, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // The app is closing or the account is being signed out.
        }
        catch (Exception e)
        {
            // Whoever closes the account waits for this, and has to go on with taking its drives away.
            Logger.Error(e, "Looking after an account ended");
        }
    }

    /// <summary>Looks after the synced folders of the last run, so that locked files in them stay protected without the server.</summary>
    private async Task OpenFoldersAsync()
    {
        try
        {
            await _folders.SetAsync(_options.Folders(), _ => null, LastRoundLimit).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // It is tried again with the first answer from the server. If what is remembered is damaged, the app has to know
            // now, because the server may not answer for days.
            Logger.Warn(e, "The synced folders could not be opened");
            Changed?.Invoke();
        }
    }

    /// <summary>Clears out what is remembered and no longer needed. Leaving it there does no harm.</summary>
    private void Prune()
    {
        try
        {
            _state.Prune();
        }
        catch (Exception e)
        {
            Logger.Warn(e, "What is no longer needed could not be cleared out");
        }
    }

    /// <summary>Connects the drives of the last run, so that files on this computer open without the server.</summary>
    private async Task MountKnownAsync()
    {
        IReadOnlyList<RegisteredRoot> roots;

        try
        {
            roots = [.. SyncRoots.GetAll()];
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Without this the account would do nothing until the next start.
            Logger.Warn(e, "Windows did not say which drives there are");
            return;
        }

        foreach (RegisteredRoot root in roots)
        {
            string key = KeyOf(_options.AccountId, root.Id);

            if (key.Length == 0)
            {
                continue;
            }

            try
            {
                await MountAsync(key, root.Label).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The others still work, and this one is tried again with the first answer from the server.
                Logger.Warn(e, "A drive could not be shown");
            }
        }
    }

    /// <summary>
    /// Lets go of drives that something other than this app took away from Windows. They are made anew, and nothing that
    /// disappeared with them counts as deleted.
    /// </summary>
    private async Task DropLostAsync()
    {
        foreach ((string key, MountedDrive drive) in _mounted.Where(mounted => !SyncRoots.IsInDrive(mounted.Value.Folder)).ToArray())
        {
            Logger.Warn("Windows no longer shows a drive, so it is made anew");
            await drive.DisposeAsync().ConfigureAwait(false);
            _mounted.TryRemove(key, out _);
            _nextList = 0;
        }
    }

    /// <summary>Does everything there is to do now.</summary>
    /// <returns>How long to wait before the next time.</returns>
    private async Task<TimeSpan> CheckAsync()
    {
        try
        {
            await DropLostAsync().ConfigureAwait(false);
            _connection.Look();
            ApplyPause();
            LookAtDisk();

            if (_obstacles.Values.Any(IsOutOfTheWay))
            {
                _nextList = 0;
            }

            if (Environment.TickCount64 >= _nextList)
            {
                _nextList = Environment.TickCount64 + (long)ListEvery.TotalMilliseconds;
                await ArrangeAsync().ConfigureAwait(false);
            }

            if (!IsPaused)
            {
                await MakeLibrariesAsync().ConfigureAwait(false);
            }

            // Once more, because there may be new libraries by now.
            ApplyPause();
            await StartRoundsAsync().ConfigureAwait(false);

            if (_retry.HasFailed)
            {
                foreach (MountedDrive drive in _mounted.Values)
                {
                    drive.RetryKeptFiles();
                }
            }

            _retry.Reset();
            SetStatus(DrivesStatus.UpToDate);
            return UntilNextCheck();
        }
        catch (SeafileException e)
        {
            Logger.Info("The drives could not be brought up to date: {0} {1}", e.Error, e.Message);
            _nextList = 0;
            _isNotSecure = e.Error == SeafileError.NotSecure;
            TimeSpan wait = _retry.Fail();

            if (e.Error == SeafileError.SignInRejected)
            {
                // Only the person can change that, so nothing may have the app ask sooner.
                _messages.Follow([]);
                SetStatus(DrivesStatus.SignedOut);
                return wait;
            }

            SetStatus(DrivesStatus.Offline);
            return wait < LongestAbsence ? wait : LongestAbsence;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or COMException)
        {
            // Windows refused something. It is not the server's fault, so keep the usual pace.
            Logger.Warn(e, "A drive could not be changed");
            return CheckEvery;
        }
        catch (Exception e) when (!_stop.IsCancellationRequested)
        {
            // Whatever it is, the drives must not stop for good because of it. When what is remembered turned out to be
            // damaged, the app starts the account anew.
            Logger.Error(e, "Checking the drives failed");
            Changed?.Invoke();
            return _retry.Fail();
        }
    }

    /// <summary>
    /// The usual pace, or less when a pause ends before that. One because of the connection has no end that is known. What
    /// counts is whether this check was made during the pause, not whether it still goes on: Windows can wake the app a
    /// moment too early, and a pause that ends in the middle of a check would then last until the next one.
    /// </summary>
    private TimeSpan UntilNextCheck()
    {
        if (!_wasPausedByPerson)
        {
            return CheckEvery;
        }

        TimeSpan rest = TimeSpan.FromTicks(Volatile.Read(ref _pausedUntil) - DateTime.UtcNow.Ticks);
        return rest < ShortestWait ? ShortestWait : rest < CheckEvery ? rest : CheckEvery;
    }

    private void ApplyPause()
    {
        _wasPausedByPerson = IsPausedByPerson;
        bool isPaused = IsPaused;

        foreach (MountedDrive drive in _mounted.Values)
        {
            drive.SetPaused(isPaused);
        }

        foreach (SyncedFolder folder in _folders.All.Where(folder => folder.IsPaused != isPaused))
        {
            folder.IsPaused = isPaused;
        }
    }

    /// <summary>Folders in a drive that are no library on the server yet, and so are nowhere else.</summary>
    private UnsentFile[] FindUnmadeLibraries(MountedDrive drive)
    {
        try
        {
            HashSet<string> refused = [.. _refusedFolders.Select(folder => folder.Name)];
            return [.. drive.Libraries.FindLoose().Select(name => new UnsentFile(
                Path.Combine(drive.Folder, name),
                name,
                new UnsentItem(name, IsFolder: true, UnsentChange.Added, refused.Contains(name) ? UnsentReason.NotAllowed : UnsentReason.InLine)))];
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            return [];
        }
    }

    /// <summary>Asks which libraries there are, and makes the drives match what is turned on.</summary>
    private async Task ArrangeAsync()
    {
        _rules.AskAgain();
        IReadOnlyList<Library> libraries = await _account.GetLibrariesAsync(_stop.Token).ConfigureAwait(false);
        IReadOnlyList<Department> departments = await _account.GetDepartmentsAsync(_stop.Token).ConfigureAwait(false);
        IReadOnlyList<Drive> drives = List(libraries, departments);

        if (await FindWebsiteOnlyAsync(drives).ConfigureAwait(false))
        {
            drives = List(libraries, departments);
        }

        Dictionary<string, Drive> on = drives.Where(_options.IsOn).ToDictionary(drive => drive.Key);

        // The first library of an ID counts that may be written to: one can be shared in several ways.
        ILookup<string, bool> rights = libraries.ToLookup(library => library.Id, library => library.CanWrite);
        await _folders.SetAsync(_options.Folders(), id => rights.Contains(id) ? rights[id].Any(canWrite => canWrite) : null, LastRoundLimit).ConfigureAwait(false);

        // What is shown but not listed stays, unless it is certain that it is gone.
        HashSet<string> uncertain = [.. await FindUncertainAsync([.. libraries.Select(library => library.Id)]).ConfigureAwait(false)];

        foreach (Drive drive in on.Values)
        {
            if (FindObstacle(drive.Key)?.Kind == DriveObstacleKind.Refused && Environment.TickCount64 < _nextRefused)
            {
                continue;
            }

            try
            {
                MountedDrive mounted = await MountAsync(drive.Key, _options.LabelOf(drive)).ConfigureAwait(false);
                await mounted.Libraries.SetAsync(drive.Libraries, uncertain, _options.SharedFolders()).ConfigureAwait(false);
            }
            catch (DriveObstacleException e)
            {
                Logger.Warn(e.InnerException, e.Message);
                _obstacles[drive.Key] = e.Obstacle;

                if (e.Obstacle.Kind == DriveObstacleKind.Refused)
                {
                    _nextRefused = Environment.TickCount64 + (long)RefusedDriveRests.TotalMilliseconds;
                }

                Changed?.Invoke();
            }
            catch (Exception e) when (PlaceholderFolder.IsExpected(e))
            {
                Logger.Warn(e, "A drive could not be brought up to date");
                _nextList = 0;
            }
        }

        foreach (string key in _obstacles.Keys.Where(key => !on.ContainsKey(key)))
        {
            _obstacles.TryRemove(key, out _);
        }

        foreach (string key in _mounted.Keys.Union(KnownKeys(_options.AccountId)).Where(key => !on.ContainsKey(key)).ToArray())
        {
            // A drive that is turned on but not listed belongs to a department the account just left, or that the
            // server forgot to mention. Its libraries decide, and without knowing those it stays.
            bool isTurnedOff = drives.Any(drive => drive.Key == key);

            if (!isTurnedOff && (!_mounted.TryGetValue(key, out MountedDrive? unlisted) || IdsIn(unlisted).Any(uncertain.Contains)))
            {
                continue;
            }

            if (_mounted.TryGetValue(key, out MountedDrive? mounted))
            {
                await Task.WhenAll(mounted.Libraries.All.Select(library => library.FinishAsync(LastRoundLimit))).ConfigureAwait(false);
                await mounted.DisposeAsync().ConfigureAwait(false);
            }

            _mounted.TryRemove(key, out _);

            // A drive that the account lost goes like files that were deleted on the server.
            DriveRemoval.Remove(_options.AccountId, key, _state, isTurnedOff ? DownloadedFiles.Recycle : DownloadedFiles.Delete);
            Changed?.Invoke();
        }

        RaiseIfChanged();
    }

    /// <summary>Sorts the libraries into drives, and offers those to choose from.</summary>
    private IReadOnlyList<Drive> List(IEnumerable<Library> libraries, IReadOnlyList<Department> departments)
    {
        Available = DriveLayout.Arrange(libraries.Select(library => library with { IsWebsiteOnly = _websiteOnly.Contains(library.Id) }), departments);
        Changed?.Invoke();
        return Available;
    }

    /// <summary>
    /// Finds out which libraries the server keeps to its website, among those that are to be shown and are not yet. One
    /// that is shown already stays, with everything in it, and says so itself.
    /// </summary>
    /// <returns>Whether they are others than before.</returns>
    private async Task<bool> FindWebsiteOnlyAsync(IEnumerable<Drive> drives)
    {
        HashSet<string> shown = [.. _mounted.Values.SelectMany(IdsIn)];
        string[] unknown = [.. drives
            .Where(_options.IsOn)
            .SelectMany(drive => drive.Libraries)
            .Where(library => (library.IsSupported || library.IsWebsiteOnly) && !shown.Contains(library.Id))
            .Select(library => library.Id)
            .Distinct()];
        ConcurrentBag<string> found = [];

        await Parallel.ForEachAsync(
            unknown,
            new ParallelOptions { MaxDegreeOfParallelism = ParallelQuestions, CancellationToken = _stop.Token },
            async (libraryId, _) =>
            {
                if (await FindRefusalAsync(libraryId).ConfigureAwait(false) == SeafileError.WebsiteOnly)
                {
                    found.Add(libraryId);
                }
            }).ConfigureAwait(false);

        if (_websiteOnly.SetEquals(found))
        {
            return false;
        }

        _websiteOnly = [.. found];
        return true;
    }

    /// <summary>
    /// Makes a library out of every folder that someone put directly into the account's own drive, once it has kept its
    /// name for a while.
    /// </summary>
    private async Task MakeLibrariesAsync()
    {
        MountedDrive? drive = _mounted.Values.FirstOrDefault(mounted => mounted.TakesNewLibraries);

        if (drive is null || drive.Libraries.FindNewFolders().Count == 0 || !_newLibraryRetry.IsOver)
        {
            return;
        }

        // If the server has a library of that name by now, the folder becomes that one's.
        await ArrangeAsync().ConfigureAwait(false);
        List<LibraryState> refused = [];
        bool isAny = false;

        foreach (string folder in drive.Libraries.FindNewFolders())
        {
            try
            {
                drive.Libraries.Adopt(folder, await _account.CreateLibraryAsync(folder, _stop.Token).ConfigureAwait(false));
                isAny = true;
            }
            catch (SeafileException e) when (!e.IsTemporary && e.Error != SeafileError.SignInRejected)
            {
                Logger.Warn(e, "A new folder could not be made into a library");
                LibraryTrouble trouble = e.Error == SeafileError.QuotaExceeded ? LibraryTrouble.NoSpace : LibraryTrouble.NotAllowed;
                refused.Add(new LibraryState(DriveLayout.MainKey, string.Empty, folder) { Trouble = trouble });
            }
        }

        _refusedFolders = refused;

        if (refused.Count > 0)
        {
            _newLibraryRetry.Fail();
        }

        if (isAny)
        {
            await ArrangeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Has every library synced in which something changed on either side.</summary>
    private async Task StartRoundsAsync()
    {
        SyncedPlace[] places = [.. Places];
        string[] ids = [.. places.Select(place => place.LibraryId).Distinct()];
        IReadOnlyDictionary<string, string> heads = await SyncClient.GetHeadsAsync(_http, ids, _stop.Token).ConfigureAwait(false);

        if (ids.Any(id => !heads.ContainsKey(id) && !_gone.IsSuspected(id)))
        {
            // A library was deleted. The next check finds out which.
            _nextList = 0;
        }

        SyncClient[] libraries = [.. heads.Keys.Where(ids.Contains).Select(_connections.For)];

        // The connection for messages is never quiet, so it is not for one that costs money.
        _messages.Follow(IsKeptFromConnection ? [] : libraries);
        await _rules.UpdateAsync(libraries, _stop.Token).ConfigureAwait(false);

        if (_rules.Problem is { } problem)
        {
            Logger.Info("The server did not say what is locked: {0} {1}", problem.Error, problem.Message);
        }

        foreach (SyncedPlace place in places)
        {
            if (heads.TryGetValue(place.LibraryId, out string? head))
            {
                place.Rules = _rules.For(place.LibraryId);
                place.Choices = _preferences.Choices;
                place.StartRound(head);
            }
        }
    }

    private async Task<MountedDrive> MountAsync(string key, string label)
    {
        if (_mounted.TryGetValue(key, out MountedDrive? mounted) && mounted.Label == label)
        {
            return mounted;
        }

        if (mounted is not null)
        {
            await mounted.DisposeAsync().ConfigureAwait(false);
            _mounted.TryRemove(key, out _);
        }

        // Only a folder in the account's own drive can become a library, because that is where new libraries belong.
        DriveOptions options = new(_options.AccountId, key, label, _options.ParentFolder, _options.Icon, TakesNewLibraries: key == DriveLayout.MainKey);
        mounted = await MountedDrive.MountAsync(options, _services, _stop.Token).ConfigureAwait(false);
        mounted.Failed += OnFailed;
        mounted.ChangesSettled += Wake;
        mounted.LibraryChanged += OnPlaceChanged;
        mounted.Libraries.RulesOutdated += Wake;
        _mounted[key] = mounted;
        _obstacles.TryRemove(key, out _);
        Changed?.Invoke();
        return mounted;
    }

    private static bool IsOutOfTheWay(DriveObstacle obstacle)
    {
        try
        {
            return obstacle.Kind switch
            {
                DriveObstacleKind.DiskMissing => Directory.Exists(Path.GetPathRoot(obstacle.Folder)),
                DriveObstacleKind.InTheWay => DrivePlace.IsFree(obstacle.Folder),

                // Only another attempt shows, and that comes by itself.
                _ => false,
            };
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            return false;
        }
    }

    /// <summary>Finds out about each library that is shown and not listed whether it is certainly gone.</summary>
    /// <param name="listed">The libraries the server lists.</param>
    /// <returns>Those that may still be there. They all are when not one is left: that looks like trouble on the server.</returns>
    private async Task<IReadOnlyCollection<string>> FindUncertainAsync(HashSet<string> listed)
    {
        LibraryFolder[] shown = [.. _mounted.Values.SelectMany(drive => drive.Libraries.All)];
        (HashSet<string> gone, bool isUndecided) = await _gone.FindAsync(Places.Select(place => place.LibraryId), listed).ConfigureAwait(false);

        if (isUndecided)
        {
            _nextList = Environment.TickCount64 + (long)_options.BelieveGoneAfter.TotalMilliseconds;
        }

        bool isEverything = shown.Length > 0 && shown.All(library => gone.Contains(library.LibraryId));

        if (isEverything)
        {
            Logger.Warn("The server has none of the account's libraries any more, so nothing is taken away here");
        }

        foreach (LibraryFolder library in shown)
        {
            library.IsGone = isEverything;
        }

        foreach (SyncedFolder folder in _folders.All)
        {
            // Nothing is ever taken away from a synced folder, so all there is to do is to say so.
            folder.IsGone = gone.Contains(folder.LibraryId);
        }

        return [.. shown.Select(library => library.LibraryId).Distinct().Where(id => !listed.Contains(id) && (isEverything || !gone.Contains(id)))];
    }

    /// <summary>Whether the server says that a library is not there or not for this account.</summary>
    private async Task<bool> IsRefusedAsync(string libraryId) =>
        await FindRefusalAsync(libraryId).ConfigureAwait(false) is SeafileError.LibraryDeleted or SeafileError.PermissionDenied or SeafileError.NotFound;

    /// <summary>Asks the server why this account cannot sync a library. Null when it can.</summary>
    /// <exception cref="SeafileException">The server cannot be asked now, or no longer accepts the sign-in.</exception>
    private async Task<SeafileError?> FindRefusalAsync(string libraryId)
    {
        try
        {
            await _connections.For(libraryId).AnnounceAsync(_options.Device, _stop.Token).ConfigureAwait(false);
            return null;
        }
        catch (SeafileException e) when (!e.IsTemporary && e.Error != SeafileError.SignInRejected)
        {
            return e.Error;
        }
    }

    /// <summary>The computer went online or offline. Whatever waits for the server is tried again at once.</summary>
    private void OnNetworkChanged(object? sender, EventArgs e) => _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(NetworkSettles, _stop.Token).ConfigureAwait(false);
            TryAgainNow();
        }
        catch (Exception reason) when (reason is OperationCanceledException or ObjectDisposedException)
        {
            // The app is closing.
        }
    });

    /// <summary>Forgets every wait after a failure, and checks now.</summary>
    private void TryAgainNow()
    {
        foreach (SyncedPlace place in Places)
        {
            place.Refresh();
        }

        foreach (MountedDrive drive in _mounted.Values)
        {
            drive.Libraries.Refresh();
        }

        _messages.TryNow();
        Wake();
    }

    /// <summary>Tells the app when the disk has become almost full, or no longer is.</summary>
    private void LookAtDisk()
    {
        bool isShort = _mounted.Values.Any(drive => drive.IsDiskShort);

        if (isShort != IsDiskShort)
        {
            IsDiskShort = isShort;
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Someone opened a file or folder that the server could not supply. That is often the first sign that it cannot be
    /// reached, so find out now rather than at the next check.
    /// </summary>
    private void OnFailed(Exception e)
    {
        if (e is DiskRoomException)
        {
            LookAtDisk();
        }

        if (e is SeafileException { IsTemporary: true } && _serverStatus == DrivesStatus.UpToDate)
        {
            Wake();
        }
    }

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException)
        {
            // Already about to run, or closing.
        }
    }

    private void SetStatus(DrivesStatus status)
    {
        _serverStatus = status;
        RaiseIfChanged();
    }

    private void OnPlaceChanged(SyncedPlace place, bool isRoundOver)
    {
        if (isRoundOver && (IsRenamed(place) || place.State.Trouble == LibraryTrouble.NotAllowed))
        {
            // The list of libraries has its new name, and tells whether the account lost the right to change it.
            _nextList = 0;
            Wake();
        }
        else if (isRoundOver && place.IsUrgent)
        {
            Wake();
        }

        RaiseIfChanged();
    }

    /// <summary>
    /// Whether a library has another name on the server than at the last round. It is not compared with the name of the
    /// folder, which can be another one for good reasons.
    /// </summary>
    private bool IsRenamed(SyncedPlace place)
    {
        if (place.LibraryName is not { Length: > 0 } name)
        {
            return false;
        }

        string before = _names.GetOrAdd(place.LibraryId, name);
        _names[place.LibraryId] = name;
        return before != name;
    }

    private static void OnMessagesChanged(Exception? problem)
    {
        if (problem is null)
        {
            Logger.Info("The server says at once when something changes");
        }
        else
        {
            Logger.Info("The server does not say when something changes, so it is asked every {0} seconds: {1}", CheckEvery.TotalSeconds, problem.Message);
        }
    }

    /// <summary>Announces a change once, however many events lead to it.</summary>
    private void RaiseIfChanged()
    {
        (DrivesStatus, IReadOnlyList<LibraryState>) now = (Status, Libraries);

        lock (_shownLock)
        {
            if (now.Item1 == _shown.Status && now.Item2.SequenceEqual(_shown.Libraries))
            {
                return;
            }

            _shown = now;
        }

        Changed?.Invoke();
    }

    /// <summary>The library or synced folder that a file or folder is in, whichever that is, and where in it.</summary>
    private (SyncedPlace Place, string Relative)? Find(string fullPath)
    {
        if (_mounted.Values.Select(drive => drive.Find(fullPath)).FirstOrDefault(found => found is not null) is { } inDrive)
        {
            return (inDrive.Library, inDrive.Relative);
        }

        return _folders.Locate(fullPath) is { } inFolder ? (inFolder.Folder, inFolder.Relative) : null;
    }

    private SyncedPlace? FindPlace(string key, string libraryId) =>
        FolderPair.IsKey(key) ? _folders.Find(key) : _mounted.GetValueOrDefault(key)?.Libraries.Find(libraryId);

    private static string[] IdsIn(MountedDrive drive) => [.. drive.Libraries.All.Select(library => library.LibraryId)];

    /// <summary>The keys of the account's drives that Windows has registered.</summary>
    private static IEnumerable<string> KnownKeys(string accountId) =>
        SyncRoots.GetAll().Select(root => KeyOf(accountId, root.Id)).Where(key => key.Length > 0);

    /// <summary>Reads a drive's key from its ID. Empty when the drive is another account's.</summary>
    private static string KeyOf(string accountId, string rootId)
    {
        string prefix = SyncRoots.IdFor(accountId, string.Empty);
        return rootId.StartsWith(prefix, StringComparison.Ordinal) ? rootId[prefix.Length..] : string.Empty;
    }
}

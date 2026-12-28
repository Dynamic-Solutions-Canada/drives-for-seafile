using System.IO;
using System.Net.Http.Headers;
using CloudDrives;
using DrivesForSeafile.Classes;
using SeafileSync.Drives;
using SeafileSync.Folders;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Sync;
using SeafileSync.Web;
using WinUIAppKit;
using WinUIAppKit.Localization;

namespace DrivesForSeafile.Services;

/// <summary>A signed-in account while the app runs: its connection and its drives.</summary>
public sealed class AccountSession : IAsyncDisposable
{
    /// <summary>
    /// Windows' own picture of a network drive. The drives get the app's icon once there is a final one.
    /// </summary>
    internal const string DriveIcon = @"%SystemRoot%\system32\imageres.dll,-33";

    private readonly AccountStore _store;
    private readonly SeafileHttp _http;
    private readonly AccountClient _client;
    private readonly StateDatabase _state;
    private readonly AccountDrives _drives;

    /// <summary>The folder this account's new drives are in, also while they are being moved to another.</summary>
    private readonly string _drivesFolder;

    /// <summary>True once <see cref="TakeDrivesAwayAsync"/> ended the drives, which can be done only once.</summary>
    private bool _isTakenAway;

    /// <param name="saved">The account.</param>
    /// <param name="store">Where changes to it are saved.</param>
    /// <param name="device">This computer.</param>
    /// <param name="pausedUntil">Until when syncing is paused, or null.</param>
    /// <param name="preferences">What the person chose about syncing.</param>
    public AccountSession(SavedAccount saved, AccountStore store, Device device, DateTimeOffset? pausedUntil, SyncPreferences preferences)
    {
        Saved = saved;
        _store = store;

        // First, because it is what can fail.
        _state = StateDatabase.Open(StatePath(saved.Id));
        _http = Connect(new Uri(saved.Server));
        _client = new AccountClient(_http, saved.Token);
        Items = new ItemClient(_http, saved.Token);
        _drivesFolder = DrivesFolderIn(store.DrivesPlace);
        _drives = new AccountDrives(_http, _client, _state, new AccountDrivesOptions
        {
            AccountId = saved.Id,
            ParentFolder = _drivesFolder,
            Icon = DriveIcon,
            Device = device,
            AccountName = saved.ServerId,
            LabelOf = LabelOf,
            IsOn = IsOn,
            SharedFolders = () => new SharedFolderNames(UiText.Get("shared.with-me"), UiText.Get("shared.everyone")),
            Folders = () => [.. saved.Folders.Select(PairOf)],
            PausedUntil = pausedUntil,
            Preferences = preferences,
        });
        _drives.Changed += () => Changed?.Invoke();
    }

    /// <summary>Raised, on any thread, when the status, a library's state or the list of drives changes.</summary>
    public event Action? Changed;

    /// <summary>The folder every drive's own folder is in. Explorer shows the drives by name, not as this folder.</summary>
    /// <param name="place">The folder that the person chose for it.</param>
    public static string DrivesFolderIn(string place) => Path.Combine(place, AboutContent.DrivesFolderName);

    public SavedAccount Saved { get; }

    public DrivesStatus Status => _drives.Status;

    /// <inheritdoc cref="AccountDrives.Transfers"/>
    public TransferCounts Transfers => _drives.Transfers;

    /// <summary>Every drive the account could have. Empty until the server first answers.</summary>
    public IReadOnlyList<Drive> Drives => _drives.Available;

    /// <summary>The libraries in a drive that there is something to say about at the moment.</summary>
    public IEnumerable<LibraryState> StatesIn(Drive drive) => _drives.Libraries.Where(library => library.DriveKey == drive.Key);

    /// <summary>
    /// Libraries in drives, and synced folders, in which so much was deleted here that the person has to agree before the
    /// server follows.
    /// </summary>
    public IEnumerable<LibraryState> HeldDeletions => _drives.Libraries.Where(library => library.HoldsDeletions);

    /// <summary>The folders of this computer that are synced.</summary>
    public IReadOnlyList<SavedFolder> Folders => Saved.Folders;

    /// <summary>How a synced folder is doing. Null when there is nothing to say about it.</summary>
    public LibraryState? StateOf(SavedFolder folder)
    {
        string key = PairOf(folder).StateKey;
        return _drives.Libraries.FirstOrDefault(library => library.DriveKey == key);
    }

    /// <summary>Whether a synced folder waits for the person to do something.</summary>
    public bool HasFolderQuestions => _drives.Libraries.Any(library => library.HoldsRemovals
        || library.Trouble is LibraryTrouble.FolderMissing or LibraryTrouble.FolderReplaced or LibraryTrouble.FolderMoved or LibraryTrouble.CloudFolderGone or LibraryTrouble.DiskFull
        || library is { IsFolder: true, Trouble: LibraryTrouble.Gone });

    /// <summary>Makes a connection to a server.</summary>
    public static SeafileHttp Connect(Uri server) => new(server, new ProductInfoHeaderValue(SettingsManager.DataFolderName, ShortVersion));

    /// <summary>The version as three numbers, the only form a Seafile server accepts.</summary>
    public static string ShortVersion => string.Join('.', AppEnvironment.Version.Split('.').Take(3));

    public void Start() => _drives.Start();

    /// <summary>A drive's name in Explorer.</summary>
    public string LabelOf(Drive drive) => DriveLabels.For(drive, Saved.DriveSuffix);

    public bool IsOn(Drive drive) => Saved.DriveChoices.GetValueOrDefault(drive.Key, drive.OnByDefault);

    /// <summary>Turns a drive on or off. It appears or disappears shortly after.</summary>
    public void SetOn(Drive drive, bool isOn)
    {
        // A new dictionary, because the drives read this one on another thread.
        Saved.DriveChoices = new Dictionary<string, bool>(Saved.DriveChoices) { [drive.Key] = isOn };
        _store.Save();
        _drives.Refresh();
    }

    /// <summary>Syncs another folder of this computer. It is compared with the server shortly after.</summary>
    /// <param name="folder">The folder. If one with the same path is synced already, this one replaces it.</param>
    /// <param name="before">How it was synced until now, which ends. Its path can have led elsewhere. Null for a new one.</param>
    public void AddFolder(SavedFolder folder, SavedFolder? before = null) =>
        SetFolders([.. Without(folder.Folder).Where(other => other.Id != before?.Id), folder]);

    /// <summary>Stops syncing a folder. Everything stays as it is, here and on the server.</summary>
    public void RemoveFolder(SavedFolder folder) => SetFolders([.. Without(folder.Folder)]);

    /// <summary>Makes a new, empty library that belongs to the account.</summary>
    /// <returns>Its ID.</returns>
    /// <exception cref="SeafileException">The server refused, or could not be reached.</exception>
    public Task<string> CreateLibraryAsync(string name) => _client.CreateLibraryAsync(name);

    private IEnumerable<SavedFolder> Without(string path) =>
        Saved.Folders.Where(folder => !folder.Folder.Equals(path, StringComparison.OrdinalIgnoreCase));

    private void SetFolders(IReadOnlyList<SavedFolder> folders)
    {
        Saved.Folders = folders;
        _store.Save();
        _drives.Refresh();
        Changed?.Invoke();
    }

    private static FolderPair PairOf(SavedFolder folder) => new(folder.Id, folder.Folder, folder.Identity, folder.LibraryId, folder.CloudPath) { UsualFolder = folder.UsualFolder };

    /// <summary>True once a drive that is on can be opened.</summary>
    public bool IsShown(Drive drive) => _drives.IsShown(drive.Key);

    /// <summary>Opens a drive in Explorer.</summary>
    public void Open(Drive drive) => _drives.Open(drive.Key);

    /// <summary>
    /// The folder of a drive that is turned off, when files are left in it that never reached the server. Null otherwise.
    /// </summary>
    public string? FindLeftFolder(Drive drive) => _drives.FindLeftFolder(drive.Key);

    /// <inheritdoc cref="AccountDrives.FindLeftOverFolders"/>
    public IReadOnlyList<string> FindLeftOverFolders() => _drives.FindLeftOverFolders();

    /// <summary>What keeps a drive that is turned on from being shown, until the person did something. Null otherwise.</summary>
    public DriveObstacle? FindObstacle(Drive drive) => _drives.FindObstacle(drive.Key);

    /// <inheritdoc cref="AccountDrives.IsDiskShort"/>
    public bool IsDiskShort => _drives.IsDiskShort;

    /// <inheritdoc cref="AccountDrives.IsNotSecure"/>
    public bool IsNotSecure => _drives.IsNotSecure;

    /// <summary>Whether a drive waits for the person to do something.</summary>
    public bool HasObstacles => _drives.HasObstacles;

    /// <summary>
    /// Whether what is remembered about the account turned out to be damaged. Nothing syncs from then on until the account
    /// is opened again, which starts from what both sides have.
    /// </summary>
    public bool IsStateDamaged => _state.IsDamaged;

    /// <summary>
    /// Whether changes made here wait for something that may take longer than the usual moment, such as a file being closed.
    /// </summary>
    public bool HasWaitingChanges => _drives.Libraries.Any(library =>
        library.Waiting > 0 || library.NotAllowed > 0 || library.NotDownloaded > 0
        || library.Trouble is LibraryTrouble.NoSpace or LibraryTrouble.NotAllowed or LibraryTrouble.Damaged or LibraryTrouble.WebsiteOnly or LibraryTrouble.Other);

    /// <summary>Asks the server about single files and folders: links to share them, pictures, and pages on the website.</summary>
    public ItemClient Items { get; }

    /// <inheritdoc cref="AccountDrives.PauseUntil"/>
    public void PauseUntil(DateTimeOffset? until) => _drives.PauseUntil(until);

    /// <summary>Follows another choice about syncing at once.</summary>
    public void Prefer(SyncPreferences preferences) => _drives.Preferences = preferences;

    /// <inheritdoc cref="AccountDrives.FindUnsentAsync"/>
    public Task<IReadOnlyList<UnsentFile>> FindUnsentAsync() => _drives.FindUnsentAsync();

    /// <summary>The account's drives, for Explorer's menu.</summary>
    internal AccountDrives Shown => _drives;

    /// <inheritdoc cref="AccountDrives.Look"/>
    public void Look() => _drives.Look();

    /// <summary>Checks the server now.</summary>
    public void Refresh() => _drives.Refresh();

    /// <summary>Deletes on the server what was deleted here.</summary>
    public void AllowDeletions(LibraryState library) => _drives.AllowDeletions(library.DriveKey, library.LibraryId);

    /// <summary>Shows again what was deleted here. The server still has it.</summary>
    public Task UndoDeletionsAsync(LibraryState library) => _drives.UndoDeletionsAsync(library.DriveKey, library.LibraryId);

    /// <summary>Deletes in a synced folder what was deleted on the server.</summary>
    public void AllowRemovals(LibraryState folder) => _drives.AllowRemovals(folder.DriveKey);

    /// <summary>Keeps what was deleted on the server, and sends it there again.</summary>
    public Task KeepRemovedAsync(LibraryState folder) => _drives.KeepRemovedAsync(folder.DriveKey);

    /// <summary>
    /// The folders that have to do with drives: the one new ones are made in, those that are shown, and those that files were
    /// left in.
    /// </summary>
    internal IEnumerable<string> DriveFolders => [_drivesFolder, .. _drives.Folders, .. _state.GetDriveFolders()];

    /// <summary>
    /// Signs out: sends the last changes, takes every drive away, tells the server, and forgets what was remembered.
    /// </summary>
    /// <param name="downloaded">What happens to files that were downloaded.</param>
    /// <returns>The folders in which files are left.</returns>
    public async Task<IReadOnlyList<string>> SignOutAsync(DownloadedFiles downloaded)
    {
        IReadOnlyList<string> left = await TakeDrivesAwayAsync(downloaded);

        try
        {
            await _client.SignOutAsync();
        }
        catch (SeafileException e)
        {
            // The server lists the computer until its token is ended there. That is no reason to stay signed in here.
            NLog.LogManager.GetCurrentClassLogger().Info("The server was not told about the sign-out: {0}", e.Message);
        }

        _state.Dispose();
        _http.Dispose();
        File.Delete(StatePath(Saved.Id));
        return left;
    }

    /// <summary>
    /// Sends the last changes and takes every drive away. Nothing works after that except <see cref="DisposeAsync"/>. The
    /// account opened anew shows the drives again.
    /// </summary>
    /// <param name="downloaded">What happens to files that were downloaded.</param>
    /// <returns>The folders in which files are left.</returns>
    public async Task<IReadOnlyList<string>> TakeDrivesAwayAsync(DownloadedFiles downloaded)
    {
        await _drives.FinishAsync();
        _isTakenAway = true;
        await _drives.DisposeAsync();
        return await Task.Run(() =>
        {
            IReadOnlyList<string> left = AccountDrives.RemoveAll(Saved.Id, _state, downloaded);
            RemoveEmptyFolder(_drivesFolder);
            return left;
        });
    }

    /// <summary>Removes the folder that the drives were in, unless another account's are, or files stayed.</summary>
    private static void RemoveEmptyFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            NLog.LogManager.GetCurrentClassLogger().Info("The drives' empty folder stayed: {0}", e.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_isTakenAway)
        {
            await _drives.DisposeAsync().ConfigureAwait(false);
        }

        _state.Dispose();
        _http.Dispose();
    }

    private static string StatePath(string accountId) => Path.Combine(SettingsManager.DataDirectory, $"state-{accountId}.db");
}

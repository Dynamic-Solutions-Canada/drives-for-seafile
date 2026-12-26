using CloudDrives;
using DrivesForSeafile.Classes;
using Microsoft.UI.Dispatching;
using SeafileSync.Http;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace DrivesForSeafile.Services;

/// <summary>
/// The accounts the app shows drives for. Used from the interface's thread only, and raises its events there.
/// </summary>
public sealed class AccountService
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private readonly AccountStore _store = new();

    /// <summary>Replaced as a whole, because Explorer's menu looks at it from other threads.</summary>
    private volatile IReadOnlyList<AccountSession> _sessions = [];

    private readonly DispatcherQueue _interface;
    private readonly Device _device;

    /// <summary>The accounts that were opened again because of damage, so that a failing disk does not cause it for ever.</summary>
    private readonly HashSet<string> _repaired = [];

    public AccountService(DispatcherQueue interfaceQueue)
    {
        _interface = interfaceQueue;
        _device = new Device(_store.DeviceId, Environment.MachineName, AccountSession.ShortVersion);
    }

    /// <summary>Raised when an account is added or removed, or how one is doing changes.</summary>
    public event Action? Changed;

    /// <summary>The accounts. This may be asked from any thread.</summary>
    public IReadOnlyList<AccountSession> Sessions => _sessions;

    /// <summary>True when the saved accounts could not be read. See <see cref="AccountStore.IsUnreadable"/>.</summary>
    public bool IsUnreadable => _store.IsUnreadable && _sessions.Count == 0;

    /// <summary>Shows the drives of every saved account.</summary>
    public void Start()
    {
        foreach (SavedAccount saved in _store.Accounts.ToArray())
        {
            Open(saved);
        }

        Logger.Info("Started with {0} accounts", _sessions.Count);
    }

    /// <summary>Signs in to an account and shows its drives.</summary>
    /// <param name="server">The server.</param>
    /// <param name="user">The sign-in name or email address.</param>
    /// <param name="password">The password. Not kept.</param>
    /// <param name="code">The authenticator's code, once the server has asked for one.</param>
    /// <param name="driveSuffix">Tells the drives from another account's. Only used when there is one already.</param>
    /// <returns>False when the account is listed already, under another of its names or addresses.</returns>
    /// <exception cref="SeafileException">The sign-in failed.</exception>
    public async Task<bool> AddAsync(Uri server, string user, string password, string? code, string? driveSuffix)
    {
        (Uri address, string token, Account account) = await SignInAsync(server, user, password, code);

        if (_sessions.Any(session => new Uri(session.Saved.Server) == address && session.Saved.ServerId == account.Id))
        {
            // The server gives one computer one token, so ending this one would end the listed account's too.
            return false;
        }

        SavedAccount saved = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Server = address.ToString(),
            User = user,
            ServerId = account.Id,
            Name = account.Name,
            Token = token,
            DriveSuffix = _sessions.Count == 0 ? null : driveSuffix,
        };

        _store.Add(saved);
        Open(saved);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Signs in to a listed account again, after the server ended the sign-in. Its drives stay as they are.</summary>
    /// <exception cref="SeafileException">The sign-in failed.</exception>
    public async Task SignInAgainAsync(AccountSession session, string password, string? code)
    {
        SavedAccount saved = session.Saved;
        (Uri address, saved.Token, _) = await SignInAsync(new Uri(saved.Server), saved.User, password, code);
        saved.Server = address.ToString();
        _store.Save();
        await ReopenAsync(session);
    }

    /// <summary>Signs out of an account and takes its drives away.</summary>
    /// <param name="session">The account.</param>
    /// <param name="keepDownloaded">Whether files that were downloaded stay as ordinary files.</param>
    /// <returns>The folders in which files are left.</returns>
    public async Task<IReadOnlyList<string>> RemoveAsync(AccountSession session, bool keepDownloaded)
    {
        _sessions = [.. _sessions.Where(other => other != session)];
        Changed?.Invoke();
        IReadOnlyList<string> left = await session.SignOutAsync(keepDownloaded);
        _store.Remove(session.Saved);
        Changed?.Invoke();
        return left;
    }

    /// <summary>Signs out of every account, so that nothing of the app is left when it is uninstalled next.</summary>
    /// <param name="keepDownloaded">Whether files that were downloaded stay as ordinary files.</param>
    /// <returns>The folders in which files are left.</returns>
    public async Task<IReadOnlyList<string>> RemoveAllAsync(bool keepDownloaded)
    {
        List<string> left = [];

        foreach (AccountSession session in _sessions)
        {
            left.AddRange(await RemoveAsync(session, keepDownloaded));
        }

        return left;
    }

    /// <summary>The folders of this computer that are synced, for every account.</summary>
    public IReadOnlyList<string> SyncedFolders => [.. _sessions.SelectMany(session => session.Folders).Select(folder => folder.Folder)];

    /// <summary>Finds out whether a folder can be synced. It looks at the disk, so it is done away from the interface.</summary>
    /// <param name="folder">The folder that the person chose.</param>
    /// <param name="isSynced">Whether the folder is synced already, and only to be compared anew or with another place.</param>
    public Task<ChosenFolder> LookAtAsync(string folder, bool isSynced = false)
    {
        string[] synced = [.. SyncedFolders.Where(other => !isSynced || !other.Equals(folder, StringComparison.OrdinalIgnoreCase))];
        IReadOnlyList<AccountSession> sessions = _sessions;
        return Task.Run(() => FolderPlace.Look(folder, synced, [.. sessions.SelectMany(session => session.DriveFolders)]));
    }

    /// <summary>The folder in which the drives' folder is. See <see cref="SavedAccounts.DrivesPlace"/>.</summary>
    public string DrivesPlace => _store.DrivesPlace;

    /// <summary>
    /// Shows every drive from another folder. The old folders are taken away and new ones made, so what was downloaded
    /// downloads again when it is opened. A drive with files that could not be sent stays where it is.
    /// </summary>
    /// <param name="place">The folder to make the drives' folder in. <see cref="DrivePlace.FindProblem"/> has to accept it.</param>
    /// <returns>The folders that stay in use because files in them never reached the server.</returns>
    public async Task<IReadOnlyList<string>> MoveDrivesAsync(string place)
    {
        // First, so that a restart in the middle goes on at the new place.
        _store.DrivesPlace = place;
        List<string> left = [];

        foreach (AccountSession session in _sessions)
        {
            left.AddRange(await session.TakeDrivesAwayAsync(keepDownloaded: false));
            await ReopenAsync(session);
        }

        return left;
    }

    /// <summary>Whether an account is listed already. Two copies of one account would show the same drives twice.</summary>
    public bool IsListed(Uri server, string user) => _sessions.Any(session =>
        new Uri(session.Saved.Server) == server && string.Equals(session.Saved.User, user, StringComparison.OrdinalIgnoreCase));

    /// <summary>Checks every server now.</summary>
    public void Refresh()
    {
        foreach (AccountSession session in _sessions)
        {
            session.Refresh();
        }
    }

    /// <summary>Until when syncing is paused, or null when it is not. See <see cref="UserSettings.PausedUntil"/>.</summary>
    public static DateTimeOffset? PausedUntil => SettingsManager.Current.PausedUntil is { } until && until > DateTimeOffset.UtcNow ? until : null;

    /// <summary>
    /// Lets everything wait that is sent or downloaded by itself, for every account and also after a restart. Files still open.
    /// </summary>
    /// <param name="until">When it goes on by itself, or null to go on now.</param>
    public void PauseUntil(DateTimeOffset? until)
    {
        SettingsManager.Change(settings => settings.PausedUntil = until);

        foreach (AccountSession session in _sessions)
        {
            session.PauseUntil(until);
        }

        Changed?.Invoke();
    }

    /// <summary>Whether syncing waits only because the connection is metered. The person may not know, so it is said.</summary>
    public bool IsKeptFromConnection => PausedUntil is null && _sessions.Any(session => session.Status == DrivesStatus.Metered);

    /// <summary>Has every account follow what the settings say about syncing. Called after they change.</summary>
    public void ApplyPreferences()
    {
        foreach (AccountSession session in _sessions)
        {
            session.Prefer(Preferences);
        }

        Changed?.Invoke();
    }

    /// <summary>What the settings say about syncing.</summary>
    private static SyncPreferences Preferences => new(
        new SyncChoices(SendsTemporaryFiles: SettingsManager.Current.SyncTemporaryFiles, SendsProgramShortcuts: SettingsManager.Current.SyncProgramShortcuts),
        SettingsManager.Current.SyncOnMeteredConnections);

    /// <summary>
    /// Disconnects the drives as the app closes. Runs on the interface's thread, which Windows gives a few seconds, so
    /// it does not wait for a server that does not answer.
    /// </summary>
    public void Stop()
    {
        Task[] closing = [.. _sessions.Select(session => Task.Run(async () => await session.DisposeAsync()))];

        if (!Task.WaitAll(closing, TimeSpan.FromSeconds(3)))
        {
            Logger.Warn("Not every drive was disconnected in time");
        }
    }

    /// <summary>How all accounts together are doing.</summary>
    internal TrayState State
    {
        get
        {
            if (_sessions.Any(session => session.Status == DrivesStatus.SignedOut || session.HasObstacles || session.HasFolderQuestions || session.HeldDeletions.Any()) || IsUnreadable)
            {
                return TrayState.NeedsAttention;
            }

            if (_sessions.Any(session => session.Status == DrivesStatus.Offline))
            {
                return TrayState.Offline;
            }

            if (_sessions.Any(session => session.Status is DrivesStatus.Paused or DrivesStatus.Metered))
            {
                return TrayState.Paused;
            }

            return _sessions.Any(session => session.Status is DrivesStatus.UpToDate or DrivesStatus.Syncing) ? TrayState.Online : TrayState.Idle;
        }
    }

    /// <returns>The address the server really answers at, the token, and the account.</returns>
    private async Task<(Uri Address, string Token, Account Account)> SignInAsync(Uri server, string user, string password, string? code)
    {
        // Asked first, so that a wrong address is not reported as a wrong password.
        Uri address = await ServerFinder.FindAsync(server, AccountSession.Connect);
        using SeafileHttp http = AccountSession.Connect(address);
        string token = await new AccountClient(http).SignInAsync(user, password, code, _device);
        return (address, token, await new AccountClient(http, token).GetAccountAsync());
    }

    /// <summary>Starts an account's drives anew. They stay in Explorer meanwhile.</summary>
    private async Task ReopenAsync(AccountSession session)
    {
        await session.DisposeAsync();
        _sessions = [.. _sessions.Where(other => other != session)];
        Open(session.Saved);
        Changed?.Invoke();
    }

    /// <summary>
    /// Passes on that something about an account changed. If what is remembered about it turned out to be damaged, it is
    /// opened again first, once: that puts a new file in the damaged one's place and compares both sides from the start.
    /// </summary>
    private async void OnSessionChanged(AccountSession session)
    {
        if (session.IsStateDamaged && _sessions.Contains(session) && _repaired.Add(session.Saved.Id))
        {
            Logger.Warn("What was remembered about an account is damaged, so its drives are compared with the server anew");
            await ReopenAsync(session);
            return;
        }

        Changed?.Invoke();
    }

    private void Open(SavedAccount saved)
    {
        AccountSession session = new(saved, _store, _device, PausedUntil, Preferences);
        session.Changed += () => _interface.TryEnqueue(() => OnSessionChanged(session));
        _sessions = [.. _sessions, session];
        session.Start();
    }
}

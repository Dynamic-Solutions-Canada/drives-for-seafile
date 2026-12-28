using System.Data.Common;
using System.IO;
using CloudDrives;
using DrivesForSeafile.Classes;
using Microsoft.UI.Dispatching;
using SeafileSync.Http;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace DrivesForSeafile.Services;

/// <summary>How adding an account ended.</summary>
public enum AddedAccount
{
    /// <summary>Its drives are appearing.</summary>
    Added,

    /// <summary>It is listed already, under another of its names or addresses.</summary>
    Listed,

    /// <summary>It could not be saved, so it was not added: it would be gone after a restart, and its drives would not.</summary>
    NotSaved,
}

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

    /// <summary>
    /// Lets one thing at a time be done to the accounts as a whole. Signing out can wait a minute for the server, and
    /// the same account must not be added, moved or opened again meanwhile.
    /// </summary>
    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>Saved accounts that could not be opened, for example because the disk is full. They are tried again.</summary>
    private readonly List<SavedAccount> _unopened = [];

    private readonly DispatcherQueueTimer _tryAgain;

    public AccountService(DispatcherQueue interfaceQueue)
    {
        _interface = interfaceQueue;
        _tryAgain = interfaceQueue.CreateTimer();
        _tryAgain.Interval = TimeSpan.FromSeconds(30);
        _tryAgain.IsRepeating = false;
        _tryAgain.Tick += (_, _) => OpenTheRest();
        _device = new Device(_store.DeviceId, Environment.MachineName, AccountSession.ShortVersion);
    }

    /// <summary>Raised when an account is added or removed, or how one is doing changes.</summary>
    public event Action? Changed;

    /// <summary>The accounts. This may be asked from any thread.</summary>
    public IReadOnlyList<AccountSession> Sessions => _sessions;

    /// <summary>True when the saved accounts could not be read. See <see cref="AccountStore.IsUnreadable"/>.</summary>
    public bool IsUnreadable => _store.IsUnreadable && _sessions.Count == 0;

    /// <summary>The names of the accounts that could not be opened on this computer. The app goes on trying.</summary>
    public IReadOnlyList<string> Unopened => [.. _unopened.Select(saved => saved.Name)];

    /// <summary>Shows the drives of every saved account.</summary>
    public void Start()
    {
        foreach (SavedAccount saved in _store.Accounts.ToArray())
        {
            Open(saved);
        }

        Logger.Info("Started with {0} accounts, {1} could not be opened", _sessions.Count, _unopened.Count);
    }

    /// <summary>Signs in to an account and shows its drives.</summary>
    /// <param name="server">The server.</param>
    /// <param name="user">The sign-in name or email address.</param>
    /// <param name="password">The password. Not kept.</param>
    /// <param name="code">The authenticator's code, once the server has asked for one.</param>
    /// <param name="driveSuffix">Tells the drives from another account's. Only used when there is one already.</param>
    /// <param name="cancellation">Stops it. Nothing is added then.</param>
    /// <exception cref="SeafileException">The sign-in failed.</exception>
    /// <exception cref="OperationCanceledException">It was stopped.</exception>
    public Task<AddedAccount> AddAsync(Uri server, string user, string password, string? code, string? driveSuffix, CancellationToken cancellation) => InTurnAsync(async () =>
    {
        (Uri address, string token, Account account) = await SignInAsync(server, user, password, code, cancellation);

        if (Listed.Any(saved => new Uri(saved.Server) == address && saved.ServerId == account.Id))
        {
            // The server gives one computer one token, so ending this one would end the listed account's too.
            return AddedAccount.Listed;
        }

        SavedAccount saved = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Server = address.ToString(),
            User = user,
            ServerId = account.Id,
            Name = account.Name,
            Token = token,
            DriveSuffix = Listed.Any() ? driveSuffix : null,
        };

        cancellation.ThrowIfCancellationRequested();
        _store.Add(saved);

        if (!_store.IsSaved(saved))
        {
            _store.Remove(saved);
            return AddedAccount.NotSaved;
        }

        Open(saved);
        Changed?.Invoke();
        return AddedAccount.Added;
    }, cancellation);

    /// <summary>Signs in to a listed account again, after the server ended the sign-in. Its drives stay as they are.</summary>
    /// <exception cref="SeafileException">The sign-in failed.</exception>
    /// <exception cref="OperationCanceledException">It was stopped.</exception>
    public Task SignInAgainAsync(AccountSession session, string password, string? code, CancellationToken cancellation) => InTurnAsync(async () =>
    {
        SavedAccount saved = session.Saved;
        (Uri address, string token, _) = await SignInAsync(new Uri(saved.Server), saved.User, password, code, cancellation);
        cancellation.ThrowIfCancellationRequested();

        if (FindCurrent(session) is { } current)
        {
            (saved.Server, saved.Token) = (address.ToString(), token);
            _store.Save();
            await ReopenAsync(current);
        }

        return true;
    }, cancellation);

    /// <summary>Signs out of an account and takes its drives away.</summary>
    /// <param name="session">The account.</param>
    /// <param name="downloaded">What happens to files that were downloaded.</param>
    /// <returns>The folders in which files are left.</returns>
    public Task<IReadOnlyList<string>> RemoveAsync(AccountSession session, DownloadedFiles downloaded) => InTurnAsync(async () =>
    {
        if (FindCurrent(session) is not { } current)
        {
            return [];
        }

        _sessions = [.. _sessions.Where(other => other != current)];
        Changed?.Invoke();
        IReadOnlyList<string> left = await current.SignOutAsync(downloaded);
        _store.Remove(current.Saved);
        Changed?.Invoke();
        return left;
    });

    /// <summary>Signs out of every account, so that nothing of the app is left when it is uninstalled next.</summary>
    /// <param name="downloaded">What happens to files that were downloaded.</param>
    /// <returns>The folders in which files are left.</returns>
    public async Task<IReadOnlyList<string>> RemoveAllAsync(DownloadedFiles downloaded)
    {
        List<string> left = [];

        // Only an open account can be signed out of, and its unsent files sent.
        await InTurnAsync(() => Task.FromResult(OpenUnopened()));

        foreach (AccountSession session in _sessions)
        {
            left.AddRange(await RemoveAsync(session, downloaded));
        }

        if (_unopened.Count > 0)
        {
            left.Add(AccountSession.DrivesFolderIn(DrivesPlace));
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
    public Task<IReadOnlyList<string>> MoveDrivesAsync(string place) => InTurnAsync<IReadOnlyList<string>>(async () =>
    {
        // First, so that a restart in the middle goes on at the new place.
        _store.DrivesPlace = place;
        List<string> left = [];

        foreach (AccountSession session in _sessions)
        {
            left.AddRange(await session.TakeDrivesAwayAsync(DownloadedFiles.Delete));
            await ReopenAsync(session);
        }

        return left;
    });

    /// <summary>Whether an account is listed already. Two copies of one account would show the same drives twice.</summary>
    public bool IsListed(Uri server, string user) => Listed.Any(saved =>
        new Uri(saved.Server) == server && string.Equals(saved.User, user, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every account that is not being signed out of, also those that could not be opened.</summary>
    private IEnumerable<SavedAccount> Listed => _sessions.Select(session => session.Saved).Concat(_unopened);

    /// <inheritdoc cref="AccountDrives.Look"/>
    public void Look()
    {
        foreach (AccountSession session in _sessions)
        {
            session.Look();
        }
    }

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
        _tryAgain.Stop();
        Task[] closing = [.. _sessions.Select(session => Task.Run(async () => await session.DisposeAsync()))];

        if (!Task.WaitAll(closing, TimeSpan.FromSeconds(3)))
        {
            Logger.Warn("Not every drive was disconnected in time");
        }
    }

    /// <summary>The files that are being sent and downloaded, in all accounts together.</summary>
    internal TransferCounts Transfers => _sessions.Aggregate(default(TransferCounts), (sum, session) => sum + session.Transfers);

    /// <summary>How all accounts together are doing.</summary>
    internal TrayState State
    {
        get
        {
            if (_sessions.Any(session => session.Status == DrivesStatus.SignedOut || session.HasObstacles || session.HasFolderQuestions || session.HeldDeletions.Any()) || IsUnreadable || _unopened.Count > 0)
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
    private async Task<(Uri Address, string Token, Account Account)> SignInAsync(Uri server, string user, string password, string? code, CancellationToken cancellation)
    {
        // Asked first, so that a wrong address is not reported as a wrong password.
        Uri address = await ServerFinder.FindAsync(server, AccountSession.Connect, cancellation);
        using SeafileHttp http = AccountSession.Connect(address);
        string token = await new AccountClient(http).SignInAsync(user, password, code, _device, cancellation);
        return (address, token, await new AccountClient(http, token).GetAccountAsync(cancellation));
    }

    /// <summary>Does something to the accounts once nothing else is being done to them.</summary>
    /// <param name="work">What to do. It must not wait for a turn of its own.</param>
    /// <param name="cancellation">Stops waiting.</param>
    private async Task<T> InTurnAsync<T>(Func<Task<T>> work, CancellationToken cancellation = default)
    {
        await _turn.WaitAsync(cancellation);

        try
        {
            return await work();
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>
    /// The session an account has now. It gets another one each time its drives are started anew, so what a window holds
    /// can be an old one. Null when the account was signed out of.
    /// </summary>
    private AccountSession? FindCurrent(AccountSession session) => _sessions.FirstOrDefault(other => other.Saved == session.Saved);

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
            await InTurnAsync(async () =>
            {
                // It can have been signed out of, or started anew, while this waited.
                if (_sessions.Contains(session))
                {
                    Logger.Warn("What was remembered about an account is damaged, so its drives are compared with the server anew");
                    await ReopenAsync(session);
                }

                return true;
            });
            return;
        }

        Changed?.Invoke();
    }

    /// <summary>Tries the accounts again that could not be opened, unless something else is being done just now.</summary>
    private void OpenTheRest()
    {
        if (!_turn.Wait(0))
        {
            _tryAgain.Start();
            return;
        }

        try
        {
            if (OpenUnopened())
            {
                Changed?.Invoke();
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <returns>True when an account could be opened now.</returns>
    private bool OpenUnopened()
    {
        SavedAccount[] waiting = [.. _unopened];
        _unopened.Clear();

        foreach (SavedAccount saved in waiting)
        {
            Open(saved);
        }

        return _unopened.Count < waiting.Length;
    }

    /// <summary>
    /// Shows an account's drives. When what is remembered about it cannot be opened, for example because the disk is full,
    /// it is tried again later, so that one account does not keep the others from working.
    /// </summary>
    private void Open(SavedAccount saved)
    {
        AccountSession session;

        try
        {
            session = new AccountSession(saved, _store, _device, PausedUntil, Preferences);
        }
        catch (Exception e) when (e is DbException or IOException or UnauthorizedAccessException)
        {
            Logger.Error(e, "An account could not be opened, and is tried again");
            _unopened.Add(saved);
            _tryAgain.Start();
            return;
        }

        session.Changed += () => _interface.TryEnqueue(() => OnSessionChanged(session));
        _sessions = [.. _sessions, session];
        session.Start();
    }
}

using SeafileSync.Contents;
using SeafileSync.Folders;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>
/// A pretend computer that syncs with a pretend server. It has the library in a drive, whose folder is made up, or syncs an
/// ordinary folder with it, which is really on this machine's disk.
/// </summary>
internal sealed class Computer : IDisposable
{
    /// <summary>
    /// Where in the library the ordinary folder's place is that computers made from here on sync. Null for a library in a
    /// drive.
    /// </summary>
    public static readonly AsyncLocal<string?> PlaceOfOrdinaryFolder = new();

    public const string TimeInNames = "2026-12-24-22-15-03";

    private const string DriveKey = "main";

    private static readonly Author Me = new("me@example.com", new string('a', 40), "Test PC", "1.0.0");

    private readonly string _path = Directory.CreateTempSubdirectory("seafile-sync-computer-").FullName;
    private Author? _author;
    private readonly SyncClient _client;
    private readonly PretendClock _clock = new();
    private readonly RealFolder? _real;
    private readonly FolderPair? _pair;
    private FolderSync? _folderSync;

    /// <summary>Whether downloads asked for another round, which the app then starts.</summary>
    private volatile bool _isRoundDue;
    private StateDatabase _state = null!;

    /// <param name="mayWrite">Whether the account may change the library.</param>
    /// <param name="usualFolder">Which of the person's usual folders an ordinary folder is. See <see cref="FolderPair.UsualFolder"/>.</param>
    public Computer(bool mayWrite = true, string? usualFolder = null)
    {
        _author = mayWrite ? Me : null;
        string? place = PlaceOfOrdinaryFolder.Value;
        Server = new PretendServer { Place = place ?? string.Empty, IsOrderly = place is not null };
        Folder = place is null ? new PretendFolder() : _real = new RealFolder { FindKey = path => _folderSync!.Synced.FindAt(path)!.Key };

        if (_real is not null)
        {
            _pair = new FolderPair("test", _real.FullPath, _real.Disk.IdentityOf(_real.FullPath)!, PretendServer.LibraryId, place!) { UsualFolder = usualFolder };
            _real.BringAll = SyncAsync;
        }

        _client = Server.Connect();
        Server.Now = () => _clock.Now.ToUnixTimeSeconds();

        if (Server.Place.Length > 0)
        {
            // An empty edit makes the folder itself.
            Server.Edit(_ => { });
        }

        Start();

        if (_real is null)
        {
            _state.SaveMirror(DriveKey, new MirrorState(PretendServer.LibraryId, "Library", null));
        }
    }

    /// <summary>Whether computers made from here on sync an ordinary folder.</summary>
    public static bool HasOrdinaryFolder => PlaceOfOrdinaryFolder.Value is not null;

    public PretendServer Server { get; }

    public ITestFolder Folder { get; }

    /// <summary>The folder on the disk, when it is an ordinary one.</summary>
    public RealFolder Real => _real ?? throw new InvalidOperationException("The library is in a drive.");

    /// <summary>What keeps an ordinary folder the same as its place on the server.</summary>
    public FolderSync OrdinaryFolder => _folderSync ?? throw new InvalidOperationException("The library is in a drive.");

    public LibrarySync Sync { get; private set; } = null!;

    public DocumentLocks Documents { get; private set; } = null!;

    public ItemProtection Protection { get; private set; } = null!;

    public void Dispose()
    {
        Stop();
        Directory.Delete(_path, recursive: true);
        _real?.Dispose();
    }

    /// <summary>Closes the app and starts it again. Only the state file and the folder remain.</summary>
    public void Restart()
    {
        Stop();
        Start();
    }

    /// <summary>Starts the app again after the account got another right to the library.</summary>
    public void SetMayWrite(bool mayWrite)
    {
        _author = mayWrite ? Me : null;
        Restart();
    }

    /// <summary>Loses the state file while the app is closed.</summary>
    public void LoseState()
    {
        Stop();
        Directory.Delete(_path, recursive: true);
        Directory.CreateDirectory(_path);
        Start();

        if (_real is null)
        {
            _state.SaveMirror(DriveKey, new MirrorState(PretendServer.LibraryId, "Library", SyncedTree.Incomplete));
        }
    }

    /// <summary>What was moved to another library and is not on the server there yet. Null when that is not known.</summary>
    public IReadOnlyCollection<long>? Elsewhere { get; set; } = [];

    /// <summary>Runs before each write to the state file, until the app starts again.</summary>
    public Action? BeforeWrite
    {
        get => _state.BeforeWrite;
        set => _state.BeforeWrite = value;
    }

    /// <summary>
    /// Whether rounds look only where a test says that something changed, as in the app, where Windows says it. Otherwise
    /// each looks everywhere.
    /// </summary>
    public bool LooksOnlyWhereNamed { get; set; }

    /// <summary>Whether downloads run beside rounds, as they do for an ordinary folder.</summary>
    public bool DownloadsBesideRounds => _real is not null;

    /// <summary>Lets time pass.</summary>
    public void Wait(TimeSpan time) => _clock.Now += time;

    /// <summary>What the server would say about locks and rights now, for the folder that is synced.</summary>
    public ChangeRules AskRules() => AskAllRules().Within(Server.Place);

    /// <summary>Has the app know these rules, with paths in the folder that is synced.</summary>
    public void SetRules(ChangeRules rules) => Sync.Rules = new ChangeRules(
        [.. rules.Locks.Select(file => file with { Path = Server.InLibrary(file.Path) })],
        [.. rules.Rights.Select(right => right with { Path = Server.InLibrary(right.Path) })]);

    /// <summary>The same for the whole library, as the server says it.</summary>
    private ChangeRules AskAllRules() => new(
        [.. Server.Locked.Select(path => new FileLock(Server.InLibrary(path), IsMine: false)), .. Server.LockedByMe.Select(path => new FileLock(Server.InLibrary(path), IsMine: true))],
        [.. Server.ReadOnly.Select(folder => new FolderRight(Server.InLibrary(folder), CanWrite: false, IsPersonal: true))]);

    /// <summary>What the app does every half minute: asks for the rules, syncs, and looks after locks.</summary>
    /// <returns>Whether an open document turned out to be locked by someone else.</returns>
    public async Task<bool> CheckAsync()
    {
        Sync.Rules = AskAllRules();
        await SyncAsync();
        ChangeRules rules = Sync.Rules;
        Protection.Update(rules);
        return await Documents.UpdateAsync(rules);
    }

    /// <summary>Opens a document the way an Office program does.</summary>
    /// <param name="path">The document.</param>
    /// <param name="owner">The file the program puts beside it.</param>
    public void OpenDocument(string path, string owner)
    {
        Folder.Write(owner, "me");
        Folder.InUse.UnionWith([path, owner]);
        Documents.NoticeCreated(owner);
    }

    /// <summary>Closes it again.</summary>
    public void CloseDocument(string path, string owner)
    {
        Folder.InUse.ExceptWith([path, owner]);
        Folder.Delete(owner);
    }

    /// <summary>What a file here holds, also when that is only on the server.</summary>
    public string ContentsOf(string path) => Folder.Files[path] is var (contents, id) ? contents ?? Server.Read(id!) : string.Empty;

    /// <summary>Deletes something the way Windows reports it.</summary>
    public void Delete(string path)
    {
        Folder.Delete(path);
        Sync.NoticeDeletion(path.LastIndexOf('/') is >= 0 and int slash ? path[..slash] : string.Empty);
    }

    /// <summary>One round, looking everywhere for changes, by someone who agrees to nothing.</summary>
    public async Task<SyncResult> SyncOnceAsync()
    {
        LookEverywhere();
        return _folderSync is null ? await Sync.RunAsync() : await _folderSync.RunAsync();
    }

    /// <summary>
    /// One round, looking everywhere for changes. In an ordinary folder it is followed by those that put in place what
    /// arrives meanwhile. The person there is always asked before a folder is emptied, and agrees at once.
    /// </summary>
    public async Task<SyncResult> SyncAsync()
    {
        LookEverywhere();

        if (_folderSync is null)
        {
            return await Sync.RunAsync();
        }

        _isRoundDue = false;
        SyncResult result = await _folderSync.RunAsync();
        int coming = int.MaxValue;

        while ((result.Coming > 0 && result.Coming < coming) || AgreesTo(result, always: false))
        {
            // What someone agreed to can bring files of its own.
            coming = result.Coming > 0 ? result.Coming : int.MaxValue;
            await _folderSync.Downloads.WhenIdleAsync();
            _isRoundDue = false;
            SyncResult next = await _folderSync.RunAsync();
            result = next with { Received = result.Received + next.Received, Saved = result.Saved + next.Saved };
        }

        return result;
    }

    /// <summary>
    /// How many files a held deletion here is said to be. Counting ends once it is certain that someone has to be asked, which
    /// in an ordinary folder is at half of its files already.
    /// </summary>
    /// <param name="deleted">How many are deleted.</param>
    /// <param name="of">How many there were.</param>
    public static int CountedDeletions(int deleted, int of) =>
        Math.Min(deleted, (HasOrdinaryFolder ? Math.Clamp(of / 2, LibrarySync.FewDeletions, LibrarySync.MostDeletions) : LibrarySync.MostDeletions) + 1);

    /// <summary>Agrees to emptying a folder, when there were few enough files that nobody would be asked about them otherwise.</summary>
    /// <param name="result">How the round ended.</param>
    /// <param name="always">Also when something new came in meanwhile, because the question stays until it is answered.</param>
    private bool AgreesTo(SyncResult result, bool always)
    {
        // Held deletions are only counted until it is certain that someone has to be asked, so the files themselves count here.
        bool isFew = Server.Contents.Values.OfType<string>().Count() <= LibrarySync.MostDeletions;

        if (result.HeldDeletions > 0 && isFew && (always || Folder.Files.Count == 0))
        {
            Sync.AllowDeletions();
            return true;
        }

        if (result.HeldRemovals is > 0 and <= LibrarySync.MostDeletions && (always || Server.Contents.Values.All(contents => contents is null)))
        {
            Sync.AllowRemovals();
            return true;
        }

        return false;
    }

    /// <param name="story">Receives what happened, for the report when something goes wrong.</param>
    public async Task SyncUntilCompleteAsync(List<string> story)
    {
        SyncResult result;
        int rounds = 0;

        do
        {
            result = await SyncAsync();
            story.Add($"sync: {result}");
            Describe(story);
            Harness.Check(++rounds < 10, $"to be done after ten rounds, not {result}");

            if (HasOrdinaryFolder)
            {
                AgreesTo(result, always: true);
            }
        }
        while (!result.IsComplete);
    }

    /// <summary>Adds to a story what both sides have now.</summary>
    public void Describe(List<string> story) =>
        story.Add($"  here:  {string.Join(", ", Folder.Shown)}\n  there: {string.Join(", ", Server.Shown)}");

    /// <summary>Opens the top folder and either these folders or all of them.</summary>
    public async Task OpenAllAsync(params string[] folders)
    {
        await Folder.OpenAsync(Sync, string.Empty);

        if (folders.Length == 0)
        {
            await Folder.OpenAllAsync(Sync);
        }

        foreach (string folder in folders)
        {
            await Folder.OpenAsync(Sync, folder);
        }
    }

    /// <summary>Checks that the folder shows what the server has, contents included.</summary>
    public async Task CheckSameAsync()
    {
        if (_real is not null)
        {
            await _folderSync!.Downloads.WhenIdleAsync();

            if (_isRoundDue)
            {
                await SyncAsync();
            }

            Harness.Same([], _real.Downloads, "downloads that were left behind");
        }

        await Folder.OpenAllAsync(Sync);
        IEnumerable<string> here = Folder.Folders.Select(folder => $"{folder} = folder")
            .Concat(Folder.Files.Select(file => $"{file.Key} = {file.Value.Contents ?? Server.Read(file.Value.Id!)}"))
            .Order(StringComparer.Ordinal);
        Harness.Same(Server.Shown.Order(StringComparer.Ordinal), here, "the server and this computer");
        IReadOnlyDictionary<string, long> dates = Server.FileDates;
        Harness.Same(
            dates.Where(file => !LocalNames.IsDatedByReading(file.Key)).Select(file => $"{file.Key} {file.Value}"),
            dates.Where(file => !LocalNames.IsDatedByReading(file.Key)).Select(file => $"{file.Key} {Folder.DateOf(file.Key)}"),
            "the dates on the server and on this computer");
    }

    /// <summary>Tells the app the folder around something that changed here, which is all that Windows says.</summary>
    public void NoticeAround(string path) => Sync.Notice(path.LastIndexOf('/') is >= 0 and int slash ? path[..slash] : string.Empty);

    private void LookEverywhere()
    {
        if (!LooksOnlyWhereNamed)
        {
            Sync.Notice(null);
        }
    }

    private void Start()
    {
        _state = StateDatabase.Open(Path.Combine(_path, "state.db"));

        if (_real is not null)
        {
            _folderSync = new FolderSync(_client, _state, new BlockCache(), _real.Disk, _pair!, _author, _clock);
            _folderSync.Downloads.Arrived += () => _isRoundDue = true;
            (Sync, Documents, Protection) = (_folderSync.Sync, _folderSync.Documents, _folderSync.Protection);
            return;
        }

        PretendFolder folder = (PretendFolder)Folder;
        Sync = new LibrarySync(_client, _state, DriveKey, folder, _author, _clock, () => Elsewhere);
        SyncedTree tree = _state.OpenTree(DriveKey, PretendServer.LibraryId);
        Documents = new DocumentLocks(_client, tree, folder, _clock);
        Protection = new ItemProtection(tree, folder);
    }

    private void Stop()
    {
        if (_folderSync is not null)
        {
            _folderSync.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        else
        {
            Sync.Dispose();
            Documents.Dispose();
        }

        _state.Dispose();
    }
}

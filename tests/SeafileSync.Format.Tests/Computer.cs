using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>A pretend computer that syncs with a pretend server.</summary>
internal sealed class Computer : IDisposable
{
    public const string TimeInNames = "2026-12-24-22-15-03";

    private const string DriveKey = "main";

    private static readonly Author Me = new("me@example.com", new string('a', 40), "Test PC", "1.0.0");

    private readonly string _path = Directory.CreateTempSubdirectory("seafile-sync-computer-").FullName;
    private Author? _author;
    private readonly SyncClient _client;
    private readonly PretendClock _clock = new();
    private StateDatabase _state = null!;

    /// <param name="mayWrite">Whether the account may change the library.</param>
    public Computer(bool mayWrite = true)
    {
        _author = mayWrite ? Me : null;
        _client = Server.Connect();
        Server.Now = () => _clock.Now.ToUnixTimeSeconds();
        Start();
        _state.SaveMirror(DriveKey, new MirrorState(PretendServer.LibraryId, "Library", null));
    }

    public PretendServer Server { get; } = new();

    public PretendFolder Folder { get; } = new();

    public LibrarySync Sync { get; private set; } = null!;

    public DocumentLocks Documents { get; private set; } = null!;

    public ItemProtection Protection { get; private set; } = null!;

    public void Dispose()
    {
        Stop();
        Directory.Delete(_path, recursive: true);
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
        _state.SaveMirror(DriveKey, new MirrorState(PretendServer.LibraryId, "Library", SyncedTree.Incomplete));
    }

    /// <summary>What was moved to another library and is not on the server there yet. Null when that is not known.</summary>
    public IReadOnlyCollection<long>? Elsewhere { get; set; } = [];

    /// <summary>Runs before each write to the state file, until the app starts again.</summary>
    public Action? BeforeWrite
    {
        get => _state.BeforeWrite;
        set => _state.BeforeWrite = value;
    }

    /// <summary>Lets time pass.</summary>
    public void Wait(TimeSpan time) => _clock.Now += time;

    /// <summary>What the server would say about locks now.</summary>
    public ChangeRules AskRules() => new(
        [.. Server.Locked.Select(path => new FileLock(path, IsMine: false)), .. Server.LockedByMe.Select(path => new FileLock(path, IsMine: true))],
        [.. Server.ReadOnly.Select(folder => new FolderRight(folder, CanWrite: false, IsPersonal: true))]);

    /// <summary>What the app does every half minute: asks for the rules, syncs, and looks after locks.</summary>
    /// <returns>Whether an open document turned out to be locked by someone else.</returns>
    public async Task<bool> CheckAsync()
    {
        ChangeRules rules = AskRules();
        Sync.Rules = rules;
        await SyncAsync();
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

    /// <summary>Deletes something the way Windows reports it.</summary>
    public void Delete(string path)
    {
        Folder.Delete(path);
        Sync.NoticeDeletion(path.LastIndexOf('/') is >= 0 and int slash ? path[..slash] : string.Empty);
    }

    /// <summary>One round, looking everywhere for changes.</summary>
    public Task<SyncResult> SyncAsync()
    {
        Sync.Notice(null);
        return Sync.RunAsync();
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

    private void Start()
    {
        _state = StateDatabase.Open(Path.Combine(_path, "state.db"));
        Sync = new LibrarySync(_client, _state, DriveKey, Folder, _author, _clock, () => Elsewhere);
        SyncedTree tree = _state.OpenTree(DriveKey, PretendServer.LibraryId);
        Documents = new DocumentLocks(_client, tree, Folder, _clock);
        Protection = new ItemProtection(tree, Folder);
    }

    private void Stop()
    {
        Sync.Dispose();
        Documents.Dispose();
        _state.Dispose();
    }
}

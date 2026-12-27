using System.Globalization;
using System.Text;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace SeafileSync.Tests;

/// <summary>
/// Keeping folders on two computers and a library on a real server the same. The many combinations are tried against a
/// pretend server; these make sure that the real one agrees with it.
/// </summary>
internal sealed class SyncScenarios(TestServer server)
{
    public (string, Func<Task>)[] All =>
    [
        ("a folder follows every kind of change on the web page", FollowsWebPage),
        ("what moves between folders is moved, even out of one that is deleted", FollowsNestedMoves),
        ("every kind of change here shows on the web page", ChangesReachWebPage),
        ("two computers saving at once end up the same", MergesTwoComputers),
        ("a connection lost just after saving leaves no second copies", SurvivesLostAnswer),
        ("a large file is sent whole and read by the other computer", SendsLargeFile),
        ("a folder brought back on the web page while it is half removed here is whole again", RefillsRestoredFolder),
        ("an earlier state brought back on the web page is followed", FollowsRestoredLibrary),
        ("files that someone else locked hold nothing else up, whatever their names", PassesOverLockedFiles),
        ("a folder shared out of a library ends up the same in both", FollowsSharedFolder),
        ("a large file that another program cut its own way counts as the same", RecognisesOtherCuts),
        ("two computers changing at random lose nothing", SurvivesRandomChanges),
    ];

    private async Task FollowsWebPage()
    {
        await using Shared shared = await ShareAsync("web page", "a.txt", "Folder/b.txt", "Folder/Deep/c.txt", "Closed/d.txt");
        Pc pc = shared.Start("PC");
        await pc.OpenAsync("Folder");
        await server.RenameFolderAsync(shared.Id, "Folder/Deep", "Deeper");
        await shared.UploadAsync("Folder/new.txt", "Closed/also new.txt");
        await server.DeleteFileAsync(shared.Id, "a.txt");
        await server.UploadAsync(shared.Id, "Folder/b.txt", "edited"u8.ToArray());
        SyncResult result = await pc.SyncAsync();

        Harness.Check(result is { IsComplete: true, Saved: 0 }, $"everything received and nothing saved, not {result}");
        Harness.Same(["Closed", "Folder", "Folder/Deeper", "Folder/b.txt", "Folder/new.txt"], pc.Folder.Shown.Select(line => line.Split(" = ")[0]), "shown");
        await shared.CompareAsync(pc);
    }

    private async Task FollowsNestedMoves()
    {
        await using Shared shared = await ShareAsync("moves", "Old/keep.txt", "Old/drop.txt", "Old/Sub/deep.txt", "Other/x.txt");
        Pc pc = shared.Start("PC");
        await pc.OpenAllAsync();
        await server.MoveFileAsync(shared.Id, "Old/keep.txt", "Other");
        await server.RenameFolderAsync(shared.Id, "Old/Sub", "Renamed");
        await server.RenameFolderAsync(shared.Id, "Other", "Another");
        await server.RenameFileAsync(shared.Id, "Old/drop.txt", "dropped.txt");
        await pc.SyncAsync();
        await shared.CompareAsync(pc);
    }

    private async Task ChangesReachWebPage()
    {
        await using Shared shared = await ShareAsync("from here", "a.txt", "b.txt", "Folder/c.txt", "Old/d.txt");
        Pc pc = shared.Start("PC");
        await pc.OpenAllAsync();
        pc.Folder.Write("a.txt", "edited here");
        pc.Folder.Delete("b.txt");
        pc.Folder.MoveTo("Folder/c.txt", "été '1' #50% & +.txt");
        pc.Folder.Delete("Old");
        pc.Folder.MakeFolder("New");
        pc.Folder.Write("New/e.txt", "e");
        SyncResult result = await pc.SyncAsync();

        Harness.Check(result.IsComplete, $"everything saved, not {result}");
        Harness.Same(["Folder", "New", "a.txt", "été '1' #50% & +.txt"], await server.ListAsync(shared.Id, ""), "the web page's list");
        Harness.Same(["e.txt"], await server.ListAsync(shared.Id, "New"), "the new folder");
        Harness.Equal("edited here", Encoding.UTF8.GetString(await server.DownloadAsync(shared.Id, "a.txt")), "the edited file");
        Harness.Equal("contents of Folder/c.txt", Encoding.UTF8.GetString(await server.DownloadAsync(shared.Id, "été '1' #50% & +.txt")), "the moved file");
        Harness.Equal("PC", await server.GetLastDeviceAsync(shared.Id), "the computer named in the history");
        await shared.CompareAsync(pc);
    }

    private async Task MergesTwoComputers()
    {
        await using Shared shared = await ShareAsync("two computers", "both.txt", "one.txt", "two.txt", "Folder/x.txt");
        Pc one = shared.Start("One");
        Pc two = shared.Start("Two");
        await one.OpenAllAsync();
        await two.OpenAllAsync();
        one.Folder.Write("both.txt", "from one");
        one.Folder.Write("one.txt", "edited");
        one.Folder.Write("Folder/new one.txt", "1");
        two.Folder.Write("both.txt", "from two");
        two.Folder.Delete("two.txt");
        two.Folder.Write("Folder/new two.txt", "2");
        await Task.WhenAll(one.SyncAsync(), two.SyncAsync());
        await shared.SettleAsync(one, two);

        IReadOnlyList<string> shown = one.Folder.Shown;
        Harness.Equal(2, shown.Count(line => line.StartsWith("both", StringComparison.Ordinal)), "versions of the file both changed");
        Harness.Check(!shown.Any(line => line.StartsWith("two.txt", StringComparison.Ordinal)), "the deleted file to stay deleted");
        Harness.Same(["new one.txt", "new two.txt", "x.txt"], await server.ListAsync(shared.Id, "Folder"), "the folder both added to");
    }

    private async Task SurvivesLostAnswer()
    {
        await using Shared shared = await ShareAsync("lost answer", "a.txt", "b.txt", "Folder/c.txt");
        Pc one = shared.Start("One");
        Pc two = shared.Start("Two");
        await one.OpenAllAsync();
        await two.OpenAllAsync();
        one.Folder.Write("a.txt", "from one");
        one.Folder.MoveTo("Folder", "Moved");
        one.Folder.Write("Moved/new.txt", "n");
        one.Connection.LoseNextSave = true;
        await Harness.FailsAsync<SeafileException>(one.SyncAsync, "a lost connection");

        // Someone else saves on top of it before this computer is back.
        two.Folder.Write("b.txt", "from two");
        await two.SyncAsync();
        one.Restart();
        await shared.SettleAsync(one, two);
        Harness.Same(["Moved", "a.txt", "b.txt"], await server.ListAsync(shared.Id, ""), "the library");
        Harness.Same(["c.txt", "new.txt"], await server.ListAsync(shared.Id, "Moved"), "the moved folder");
    }

    /// <summary>As the official program does it: parts of other lengths than this app makes, and not all alike.</summary>
    private async Task RecognisesOtherCuts()
    {
        await using Shared shared = await ShareAsync("other cuts");
        Pc pc = shared.Start("PC");
        await pc.OpenAllAsync();
        string contents = string.Concat(Enumerable.Range(0, 500_000).Select(i => $"line {i}, "));
        await pc.SaveCutAsync("large.txt", contents, 900_000, 1_300_000, 700_000);
        Harness.Equal(contents, Encoding.UTF8.GetString(await server.DownloadAsync(shared.Id, "large.txt")), "the web page's download");
        pc.Folder.Write("large.txt", contents);
        await shared.SettleAsync(pc);
        Harness.Same(["large.txt"], await server.ListAsync(shared.Id, ""), "the server, without a second copy");
    }

    private async Task SendsLargeFile()
    {
        await using Shared shared = await ShareAsync("large");
        Pc pc = shared.Start("PC");
        await pc.OpenAllAsync();
        string contents = string.Create(20 * 1024 * 1024, 0, (text, _) =>
        {
            Random random = new(3);

            for (int i = 0; i < text.Length; i++)
            {
                text[i] = (char)random.Next('a', 'z');
            }
        });
        pc.Folder.Write("large.txt", contents);
        Harness.Check((await pc.SyncAsync()).IsComplete, "the file to be saved");
        Harness.Check(Encoding.UTF8.GetString(await server.DownloadAsync(shared.Id, "large.txt")) == contents, "the web page's download to be the same");
    }

    private async Task RefillsRestoredFolder()
    {
        await using Shared shared = await ShareAsync("restored folder", "Plans/a.txt", "Plans/open.txt", "Plans/Old/b.txt", "other.txt");
        Pc pc = shared.Start("PC");
        await pc.OpenAllAsync();
        await pc.SyncAsync();
        string before = await pc.GetHeadAsync();

        // A program has one of the files open, so only the others can be removed.
        pc.Folder.InUse.Add("Plans/open.txt");
        await server.DeleteFolderAsync(shared.Id, "Plans");
        await pc.SyncAsync();
        Harness.Check(!pc.Folder.Exists("Plans/a.txt") && pc.Folder.Exists("Plans/open.txt"), "only what is not in use to be gone");

        pc.Folder.InUse.Clear();
        await server.RestoreFolderAsync(shared.Id, "Plans", before);
        await shared.SettleAsync(pc);
        Harness.Same(["Old", "a.txt", "open.txt"], await server.ListAsync(shared.Id, "Plans"), "the folder on the web page");
    }

    private async Task FollowsRestoredLibrary()
    {
        await using Shared shared = await ShareAsync("restored library", "a.txt", "Folder/b.txt", "Folder/c.txt");
        Pc pc = shared.Start("PC");
        await pc.OpenAllAsync();
        await pc.SyncAsync();
        string before = await pc.GetHeadAsync();
        pc.Folder.Write("a.txt", "a mistake");
        pc.Folder.Delete("Folder/b.txt");
        pc.Folder.Write("new.txt", "also a mistake");
        await pc.SyncAsync();

        await server.RestoreLibraryAsync(shared.Id, before);
        await shared.SettleAsync(pc);
        Harness.Same(["Folder", "a.txt"], await server.ListAsync(shared.Id, ""), "the library");
        Harness.Equal("contents of a.txt", await server.ReadAsync(shared.Id, "a.txt"), "the file from before");
        Harness.Same(["b.txt", "c.txt"], await server.ListAsync(shared.Id, "Folder"), "the folder");
    }

    /// <summary>
    /// The server refuses the whole save and names the file. Here the app was not told of the locks before, so it has to
    /// understand the server's words.
    /// </summary>
    private async Task PassesOverLockedFiles()
    {
        string[] locked = ["Docs/Été 100% a b.docx", "Docs/plan & co #1.docx", "Docs/is locked.docx"];
        await using Shared shared = await ShareAsync("locked by others", [.. locked, "Docs/free.txt"]);
        await using TestServer colleague = await server.AddPersonAsync("colleague");
        await server.ShareAsync(shared.Id, colleague, "rw");
        Pc pc = shared.Start("PC");
        await pc.OpenAllAsync();
        await pc.SyncAsync();

        foreach (string path in locked)
        {
            await colleague.SetLockAsync(shared.Id, path, true);
            pc.Folder.Write(path, "changed here");
        }

        pc.Folder.Write("Docs/free.txt", "changed here");

        // Each round learns of one more.
        for (int round = 0; round <= locked.Length; round++)
        {
            await pc.SyncAsync();
        }

        Harness.Equal("changed here", await server.ReadAsync(shared.Id, "Docs/free.txt"), "the file nobody locked");

        foreach (string path in locked)
        {
            Harness.Equal("contents of " + path, await server.ReadAsync(shared.Id, path), "the locked file on the server");
            Harness.Equal("changed here", pc.Folder.Files[path].Contents, "the change that waits here");
        }
    }

    /// <summary>The server keeps such a folder as a library of its own and joins the two itself, a moment later.</summary>
    private async Task FollowsSharedFolder()
    {
        await using Shared shared = await ShareAsync("shared folder", "Team/a.txt", "Team/both.txt", "Team/Deep/b.txt", "other.txt");
        await using TestServer colleague = await server.AddPersonAsync("colleague");
        await server.ShareFolderAsync(shared.Id, "Team", colleague, "rw");
        string part = await colleague.FindSharedLibraryAsync("Team") ?? throw new InvalidOperationException("The shared folder is not listed.");
        Pc whole = shared.Start("Whole");
        using Pc inner = new(colleague, part, "Part");
        await whole.OpenAllAsync();
        await inner.OpenAllAsync();

        whole.Folder.Write("Team/a.txt", "from the whole library");
        whole.Folder.Delete("Team/Deep/b.txt");
        whole.Folder.Write("Team/both.txt", "both, from the whole library");
        inner.Folder.Write("both.txt", "both, from the shared folder");
        inner.Folder.Write("new.txt", "from the shared folder");
        await whole.SyncAsync();
        await inner.SyncAsync();

        string[] InTeam() => [.. whole.Folder.Files.Where(file => file.Key.StartsWith("Team/", StringComparison.Ordinal)).Select(file => $"{file.Key["Team/".Length..]} {file.Value.Id}").Order(StringComparer.Ordinal)];
        string[] InPart() => [.. inner.Folder.Files.Select(file => $"{file.Key} {file.Value.Id}").Order(StringComparer.Ordinal)];

        for (int wait = 0; wait < 60 && !(InTeam().Length == 4 && InTeam().SequenceEqual(InPart())); wait++)
        {
            await Task.Delay(500);
            await whole.SyncAsync();
            await inner.SyncAsync();
        }

        Harness.Same(InTeam(), InPart(), "the folder in the library and the shared one");
        IReadOnlyList<string> contents = await server.ReadAllAsync(shared.Id);
        Harness.Check(contents.Contains("Team/a.txt = from the whole library") && contents.Contains("Team/new.txt = from the shared folder"), "the changes of both");
        Harness.Equal(2, contents.Count(item => item.Contains(" = both, from ", StringComparison.Ordinal)), "versions of the file both changed");
        Harness.Check(!contents.Any(item => item.StartsWith("Team/Deep/b.txt", StringComparison.Ordinal)), "the deleted file to stay deleted");
        Harness.Check(contents.Contains("other.txt = contents of other.txt"), "the rest of the library to be as it was");
    }

    private async Task SurvivesRandomChanges()
    {
        await using Shared shared = await ShareAsync("random", "A/1.txt", "A/2.txt", "B/3.txt", "B/Deep/4.txt", "5.txt");
        Pc[] pcs = [shared.Start("One"), shared.Start("Two")];

        // Another number tries other changes.
        Random random = new(int.Parse(Environment.GetEnvironmentVariable("SYNC_TEST_FIRST") ?? "20261224", CultureInfo.InvariantCulture));
        int written = 0;

        foreach (Pc pc in pcs)
        {
            await pc.OpenAllAsync();
        }

        for (int round = 0; round < 12; round++)
        {
            List<string> mustSurvive = [];

            foreach (Pc pc in pcs)
            {
                for (int i = 0; i < 3; i++)
                {
                    ChangeSomething(pc.Folder, random, $"written {++written}");
                }

                mustSurvive.AddRange(pc.Folder.Files.Values.Where(file => file.Id is null).Select(file => file.Contents!));
            }

            await Task.WhenAll(pcs.Select(pc => pc.SyncAsync()));
            await shared.SettleAsync(pcs);
            HashSet<string> left = await shared.ReadAllAsync();
            Harness.Same([], mustSurvive.Where(contents => !left.Contains(contents)), $"contents lost in round {round}");
        }
    }

    private static void ChangeSomething(PretendFolder folder, Random random, string contents)
    {
        // What was only just written stays, so that every one of them has to survive the round.
        string[] files = [.. folder.Files.Where(file => file.Value.Id is not null).Select(file => file.Key).Order(StringComparer.Ordinal)];
        string[] folders = [string.Empty, .. folder.Folders.Order(StringComparer.Ordinal)];
        string into = folders[random.Next(folders.Length)];
        string target = (into.Length == 0 ? string.Empty : into + "/") + $"{random.Next(4)}.txt";
        string? file = files.Length == 0 ? null : files[random.Next(files.Length)];

        switch (random.Next(4))
        {
            case 0 when !folder.Exists(target):
                folder.Write(target, contents);
                break;
            case 1 when file is not null:
                folder.Write(file, contents);
                break;
            case 2 when file is not null:
                folder.Delete(file);
                break;
            case 3 when file is not null && !folder.Exists(target):
                folder.MoveTo(file, target);
                break;
            default:
                break;
        }
    }

    private async Task<Shared> ShareAsync(string name, params string[] files)
    {
        Shared shared = new(server, await server.CreateLibraryAsync($"Live test: {name}"));
        await shared.UploadAsync(files);
        return shared;
    }

    /// <summary>A library that one or more pretend computers sync with. Removed at the end, on the server and here.</summary>
    private sealed class Shared(TestServer server, string id) : IAsyncDisposable
    {
        private readonly List<Pc> _pcs = [];

        public string Id { get; } = id;

        public Pc Start(string name)
        {
            Pc pc = new(server, Id, name);
            _pcs.Add(pc);
            return pc;
        }

        public async Task UploadAsync(params string[] paths)
        {
            foreach (string path in paths)
            {
                await server.UploadAsync(Id, path, Encoding.UTF8.GetBytes("contents of " + path));
            }
        }

        /// <summary>Syncs until no computer has anything left to do, and checks that all of them show the same.</summary>
        public async Task SettleAsync(params Pc[] pcs)
        {
            for (int calm = 0, round = 0; calm < pcs.Length; round++)
            {
                Harness.Check(round < 20, "the computers to agree after twenty rounds");
                SyncResult result = await pcs[round % pcs.Length].SyncAsync();
                calm = result is { IsComplete: true, Received: 0, Saved: 0 } ? calm + 1 : 0;
            }

            foreach (Pc pc in pcs)
            {
                await CompareAsync(pc);
            }
        }

        /// <summary>Checks a computer's folder against one that is listed from nothing.</summary>
        public async Task CompareAsync(Pc pc)
        {
            await pc.OpenAllAsync();
            using Pc fresh = new(server, Id, "Fresh");
            await fresh.OpenAllAsync();
            Harness.Same(fresh.Folder.Files.Select(Describe).Order(StringComparer.Ordinal), pc.Folder.Files.Select(Describe).Order(StringComparer.Ordinal), "the files on the server and here");
            Harness.Same(fresh.Folder.Folders.Order(StringComparer.Ordinal), pc.Folder.Folders.Order(StringComparer.Ordinal), "the folders on the server and here");
        }

        /// <summary>What is in each file of the library, small ones only.</summary>
        public async Task<HashSet<string>> ReadAllAsync()
        {
            using Pc fresh = new(server, Id, "Fresh");
            await fresh.OpenAllAsync();
            HashSet<string> all = [];

            foreach (string path in fresh.Folder.Files.Keys)
            {
                all.Add(Encoding.UTF8.GetString(await server.DownloadAsync(Id, path)));
            }

            return all;
        }

        public async ValueTask DisposeAsync()
        {
            _pcs.ForEach(pc => pc.Dispose());
            await server.DeleteLibraryAsync(Id);
        }

        private static string Describe(KeyValuePair<string, (string? Contents, string? Id)> file) => $"{file.Key} = {file.Value.Id ?? "not saved"}";
    }

    /// <summary>A pretend computer connected to the real server.</summary>
    private sealed class Pc : IDisposable
    {
        private const string DriveKey = "main";

        private readonly string _path = Directory.CreateTempSubdirectory("seafile-sync-live-").FullName;
        private readonly SeafileHttp _http;
        private readonly SyncClient _client;
        private readonly Author _author;
        private StateDatabase _state = null!;
        private LibrarySync _sync = null!;

        public Pc(TestServer server, string libraryId, string name)
        {
            _http = new SeafileHttp(server.Address, AccountScenarios.Product, Connection);
            AccountClient account = new(_http, server.Token);
            _client = new SyncClient(_http, libraryId, new LibraryToken(cancellation => account.GetLibraryTokenAsync(libraryId, cancellation)));
            _author = new Author(server.User, ObjectId.For(Encoding.UTF8.GetBytes(name)), name, "1.0.0");
            Start();
            _state.SaveMirror(DriveKey, new MirrorState(libraryId, "Library", null));
        }

        public PretendFolder Folder { get; } = new();

        public UnreliableConnection Connection { get; } = new();

        public async Task OpenAsync(string folder)
        {
            await Folder.OpenAsync(_sync, string.Empty);
            await Folder.OpenAsync(_sync, folder);
        }

        public Task OpenAllAsync() => Folder.OpenAllAsync(_sync);

        public Task<SyncResult> SyncAsync()
        {
            _sync.Notice(null);
            return _sync.RunAsync();
        }

        /// <summary>Saves a file as the library's only one, without this computer's folder knowing.</summary>
        /// <param name="name">Its name.</param>
        /// <param name="contents">What is in it.</param>
        /// <param name="lengths">How long its first parts are. The rest is one more.</param>
        public async Task SaveCutAsync(string name, string contents, params int[] lengths)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(contents);
            List<string> ids = [];

            for (int start = 0, i = 0; start < bytes.Length; i++)
            {
                byte[] part = bytes[start..(i < lengths.Length ? start + lengths[i] : bytes.Length)];
                ids.Add(ObjectId.For(part));
                await _client.SendBlockAsync(ids[^1], part);
                start += part.Length;
            }

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            (string fileId, byte[] file) = new FileObject(bytes.Length, ids).Write();
            (string rootId, byte[] root) = new FolderObject([new FolderEntry(name, fileId, false, bytes.Length, now, _author.Account)], []).Write();
            await _client.SendObjectsAsync([KeyValuePair.Create(fileId, file), KeyValuePair.Create(rootId, root)]);
            Commit before = await _client.GetCommitAsync(await _client.GetHeadAsync());
            await _client.SaveAsync(before.Next(rootId, _author, "Live test", now));
        }

        /// <summary>The state the library is in on the server.</summary>
        public Task<string> GetHeadAsync() => _client.GetHeadAsync();

        /// <summary>Closes the app and starts it again.</summary>
        public void Restart()
        {
            Stop();
            Start();
        }

        public void Dispose()
        {
            Stop();
            _http.Dispose();
            Directory.Delete(_path, recursive: true);
        }

        private void Start()
        {
            _state = StateDatabase.Open(Path.Combine(_path, "state.db"));
            _sync = new LibrarySync(_client, _state, DriveKey, Folder, _author);
        }

        private void Stop()
        {
            _sync.Dispose();
            _state.Dispose();
        }
    }

    /// <summary>Can lose the server's answer to a save, after the server made it.</summary>
    private sealed class UnreliableConnection() : DelegatingHandler(new SocketsHttpHandler())
    {
        public bool LoseNextSave { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);

            if (LoseNextSave && request.Method == HttpMethod.Put && request.RequestUri!.AbsolutePath.Contains("/commit/HEAD", StringComparison.Ordinal))
            {
                LoseNextSave = false;
                response.Dispose();
                throw new HttpRequestException("The connection was lost.");
            }

            return response;
        }
    }
}

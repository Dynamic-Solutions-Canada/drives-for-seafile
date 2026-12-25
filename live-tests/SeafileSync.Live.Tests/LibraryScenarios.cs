using SeafileSync.Contents;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;
using SeafileSync.Trees;
using SeafileSync.Web;

namespace SeafileSync.Tests;

/// <summary>Reading a library's folders and files, and noticing what changed in it.</summary>
internal sealed class LibraryScenarios(TestServer server)
{
    private static readonly Device ThisDevice = new(new string('b', 40), "Live test PC", "1.0.0");

    public (string, Func<Task>)[] All =>
    [
        ("folders are listed, accents included", ListsFolders),
        ("a name Windows cannot hold is reported and the rest still shows", ReportsHiddenNames),
        ("a large file is read whole and in pieces", ReadsLargeFile),
        ("an empty file and a one-byte file are read", ReadsTinyFiles),
        ("one request covers every library, and a deleted one is missing", ChecksManyLibraries),
        ("a token the server does not know is replaced", ReplacesStaleToken),
        ("someone without access is refused", RefusesStrangers),
        ("a deleted library is recognised", RecognisesDeletedLibrary),
        ("this computer is announced", Announces),
        ("a state the server does not have is reported as such", ReportsUnknownState),
        ("files locked in the same second are all noticed, and so is the end of a lock", NoticesEveryLock),
    ];

    private async Task ListsFolders()
    {
        await using Opened library = await OpenAsync("listing");
        await server.UploadAsync(library.Id, "Trips/Été/plage.txt", "sea"u8.ToArray());
        await server.UploadAsync(library.Id, "top.txt", "hello"u8.ToArray());
        string root = await library.RootAsync();

        FolderView top = (await library.Tree.ListAsync(root, string.Empty))!;
        Harness.Same(["Trips", "top.txt"], top.Items.Keys, "the top folder");
        FolderEntry file = (await library.Tree.ListAsync(root, "Trips/Été"))!.Items["plage.txt"];
        Harness.Check(file is { Size: 3, IsFolder: false } && file.ModifiedBy == server.User, "the file's details");
        Harness.Check(await library.Tree.ListAsync(root, "TRIPS/été") is not null, "folders to be found whatever the capitals");
        Harness.Check(await library.Tree.ListAsync(root, "Trips/None") is null, "a missing folder to be reported as missing");
        Harness.Check(await library.Tree.ListAsync(root, "top.txt") is null, "a file not to be taken for a folder");
    }

    private async Task ReportsHiddenNames()
    {
        await using Opened library = await OpenAsync("names");
        await server.UploadAsync(library.Id, "ok.txt", "1"u8.ToArray());
        await server.CreateFolderAsync(library.Id, "aux");
        await server.UploadAsync(library.Id, "desktop.ini", "[x]"u8.ToArray());
        FolderView top = (await library.Tree.ListAsync(await library.RootAsync(), string.Empty))!;
        Harness.Same(["ok.txt"], top.Items.Keys, "shown");
        Harness.Same([new HiddenItem(string.Empty, "aux", NameProblem.ReservedName)], top.Hidden, "reported");
    }

    private async Task ReadsLargeFile()
    {
        await using Opened library = await OpenAsync("large");
        byte[] contents = new byte[(21 * 1024 * 1024) + 137];
        new Random(1).NextBytes(contents);
        await server.UploadAsync(library.Id, "video.bin", contents);
        FolderEntry file = (await library.Tree.ListAsync(await library.RootAsync(), string.Empty))!.Items["video.bin"];
        FileObject stored = await library.Client.GetFileAsync(file.Id);
        Harness.Check(stored.BlockIds.Count > 1, "more than one block");

        FileReader reader = new(library.Client, new BlockCache());
        await ExpectAsync(reader, file.Id, contents, 0, contents.Length);
        await ExpectAsync(reader, file.Id, contents, contents.Length - 10, 500);
        await ExpectAsync(reader, file.Id, contents, contents.Length, 500);

        long boundary = (await library.Client.GetBlockSizesAsync(file.Id))[0];
        await ExpectAsync(reader, file.Id, contents, boundary - 1, 2);
        await ExpectAsync(reader, file.Id, contents, boundary, 1);

        await Parallel.ForEachAsync(Enumerable.Range(0, 40), async (seed, _) =>
        {
            Random random = new(seed);
            await ExpectAsync(reader, file.Id, contents, random.Next(contents.Length), random.Next(4 * 1024 * 1024));
        });
    }

    private async Task ReadsTinyFiles()
    {
        await using Opened library = await OpenAsync("tiny");
        await server.CreateEmptyFileAsync(library.Id, "empty.txt");
        await server.UploadAsync(library.Id, "one.txt", [65]);
        FolderView top = (await library.Tree.ListAsync(await library.RootAsync(), string.Empty))!;
        FileReader reader = new(library.Client, new BlockCache());
        Harness.Equal(ObjectId.Empty, top.Items["empty.txt"].Id, "the empty file's ID");
        await ExpectAsync(reader, top.Items["empty.txt"].Id, [], 0, 100);
        await ExpectAsync(reader, top.Items["one.txt"].Id, [65], 0, 1);
    }

    private async Task ChecksManyLibraries()
    {
        await using Opened one = await OpenAsync("many 1");
        await using Opened two = await OpenAsync("many 2");
        IReadOnlyDictionary<string, string> before = await SyncClient.GetHeadsAsync(one.Http, [one.Id, two.Id]);
        await server.UploadAsync(two.Id, "a.txt", "a"u8.ToArray());
        string gone = await server.CreateLibraryAsync("gone");
        await server.DeleteLibraryAsync(gone);
        IReadOnlyDictionary<string, string> after = await SyncClient.GetHeadsAsync(one.Http, [one.Id, two.Id, gone]);

        Harness.Equal(before[one.Id], after[one.Id], "the untouched library");
        Harness.Check(before[two.Id] != after[two.Id], "the changed library to have moved on");
        Harness.Check(!after.ContainsKey(gone), "the deleted library to be missing");
        Harness.Equal(0, (await SyncClient.GetHeadsAsync(one.Http, [])).Count, "nothing asked, nothing answered");
    }

    private async Task ReplacesStaleToken()
    {
        await using Opened library = await OpenAsync("token");
        LibraryToken stale = new(cancellation => library.Account.GetLibraryTokenAsync(library.Id, cancellation), new string('c', 40));
        SyncClient client = new(library.Http, library.Id, stale);
        Harness.Equal(await library.Client.GetHeadAsync(), await client.GetHeadAsync(), "state");
    }

    private async Task RefusesStrangers()
    {
        await using Opened library = await OpenAsync("private");
        await using TestServer stranger = await server.AddPersonAsync("stranger");
        AccountClient web = new(library.Http, stranger.Token);
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => web.GetLibraryTokenAsync(library.Id), "a library of someone else's");
        Harness.Equal(SeafileError.PermissionDenied, e.Error, "reason");
    }

    private async Task RecognisesDeletedLibrary()
    {
        await using Opened library = await OpenAsync("deleted");
        await library.Client.GetHeadAsync();
        await server.DeleteLibraryAsync(library.Id);
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => library.Client.AnnounceAsync(ThisDevice), "a deleted library");
        Harness.Equal(SeafileError.LibraryDeleted, e.Error, "reason");
    }

    private async Task Announces()
    {
        await using Opened library = await OpenAsync("announce");
        await library.Client.AnnounceAsync(ThisDevice);
    }

    /// <summary>Reads part of a file and compares it with what was uploaded.</summary>
    private static async Task ExpectAsync(FileReader reader, string fileId, byte[] contents, long offset, long length)
    {
        using MemoryStream read = new();
        await reader.ReadAsync(fileId, offset, length, (position, piece, _) =>
        {
            Harness.Equal(offset + read.Length, position, "position");
            read.Write(piece.Span);
            return ValueTask.CompletedTask;
        });

        long expected = Math.Min(length, contents.Length - offset);
        Harness.Equal(expected, read.Length, "length");
        Harness.Check(read.ToArray().AsSpan().SequenceEqual(contents.AsSpan((int)offset, (int)expected)), $"the same {expected} bytes at {offset}");
    }

    /// <summary>That is how a server is recognised that was put back from a backup.</summary>
    private async Task ReportsUnknownState()
    {
        await using Opened library = await OpenAsync("unknown state");
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => library.Client.GetCommitAsync(new string('a', 40)), "a state that never was");
        Harness.Equal(SeafileError.NotFound, e.Error, "reason");
    }

    private async Task NoticesEveryLock()
    {
        await using Opened library = await OpenAsync("locks");
        string[] files = [.. Enumerable.Range(1, 6).Select(i => $"Docs/{i}.docx")];

        foreach (string file in files)
        {
            await server.UploadAsync(library.Id, file, "x"u8.ToArray());
        }

        // The server goes by whole seconds when it is asked for news, so locks in quick succession are the difficult ones.
        RulesWatch watch = new(library.Http);

        for (int i = 0; i < files.Length; i++)
        {
            await server.SetLockAsync(library.Id, files[i], true);
            await watch.UpdateAsync([library.Client]);
            Harness.Same(files[..(i + 1)], watch.For(library.Id).Locks.Select(found => found.Path).Order(StringComparer.Ordinal), "files that are locked");
        }

        Harness.Check(watch.HasLocks && watch.For(library.Id).IsMine(files[0]), "the locks to be this account's");
        await library.Client.UnlockAsync(files[0]);
        await watch.UpdateAsync([library.Client]);
        Harness.Same(files[1..], watch.For(library.Id).Locks.Select(found => found.Path).Order(StringComparer.Ordinal), "files that are still locked");
    }

    /// <summary>Makes a new library on the server and opens it with the code under test.</summary>
    private async Task<Opened> OpenAsync(string name)
    {
        string id = await server.CreateLibraryAsync($"Live test: {name}");
        SeafileHttp http = new(server.Address, AccountScenarios.Product);
        AccountClient web = new(http, server.Token);
        SyncClient client = new(http, id, new LibraryToken(cancellation => web.GetLibraryTokenAsync(id, cancellation)));
        return new Opened(server, http, web, client, new LibraryTree(client, new MemoryFolderStore()));
    }

    /// <summary>A library under test. Deleted from the server at the end.</summary>
    private sealed record Opened(TestServer Server, SeafileHttp Http, AccountClient Account, SyncClient Client, LibraryTree Tree) : IAsyncDisposable
    {
        public string Id => Client.LibraryId;

        /// <summary>The library's top folder as it is now.</summary>
        public async Task<string> RootAsync() => (await Client.GetCommitAsync(await Client.GetHeadAsync())).RootId;

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();

            if ((await Server.ListLibrariesAsync()).Contains(Id))
            {
                await Server.DeleteLibraryAsync(Id);
            }
        }
    }
}

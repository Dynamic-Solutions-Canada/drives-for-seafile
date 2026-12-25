using System.Text;
using SeafileSync.Contents;
using SeafileSync.Http;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Web;

namespace SeafileSync.Tests;

/// <summary>The requests that change a library, checked against what the server then shows everyone else.</summary>
internal sealed class SavingScenarios(TestServer server)
{
    private static readonly Device ThisDevice = new(new string('e', 40), "Saving PC", "1.0.0");
    private static readonly long Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    public (string, Func<Task>)[] All =>
    [
        ("a saved file is what others download", OthersSeeSavedFile),
        ("a folder written again is byte for byte the server's own", WritesFoldersLikeTheServer),
        ("a library renamed in between keeps its new name", KeepsNewLibraryName),
        ("two changes at once are merged by the server", ServerMergesTwoChanges),
        ("a file larger than one part arrives whole, and its parts are sent once", SendsLargeFileOnce),
        ("someone who may only read cannot save", RefusesReader),
    ];

    private async Task OthersSeeSavedFile()
    {
        (string id, SyncClient client, SeafileHttp http) = await OpenAsync("saving");
        using SeafileHttp _ = http;
        await client.CheckMayChangeAsync(ThisDevice);
        Commit before = await client.GetCommitAsync(await client.GetHeadAsync());
        await SaveAsync(client, before, [await SendFileAsync(client, "été \"1\" & 日本.txt", "hello")]);

        Harness.Same(["été \"1\" & 日本.txt"], await server.ListAsync(id, ""), "the web page's list");
        Harness.Equal("hello", Encoding.UTF8.GetString(await server.DownloadAsync(id, "été \"1\" & 日本.txt")), "the web page's download");
        Harness.Equal("Saving PC", await server.GetLastDeviceAsync(id), "the computer named in the library's history");
        await server.DeleteLibraryAsync(id);
    }

    private async Task WritesFoldersLikeTheServer()
    {
        (string id, SyncClient client, SeafileHttp http) = await OpenAsync("same bytes");
        using SeafileHttp _ = http;

        foreach (string name in new[] { "a.txt", "B.txt", "_c.txt", "~d.txt", "é.txt", "日本.txt", "😀.txt", "\uFF21.txt", "it's.txt", "Sub/x.txt" })
        {
            await server.UploadAsync(id, name, Encoding.UTF8.GetBytes(name));
        }

        string root = (await client.GetCommitAsync(await client.GetHeadAsync())).RootId;
        byte[] stored = (await client.GetObjectsAsync([root]))[root];
        FolderObject folder = FolderObject.Parse(stored);
        (string written, byte[] contents) = new FolderObject([.. folder.Entries.Reverse()], folder.Others).Write();
        Harness.Equal(Encoding.UTF8.GetString(stored), Encoding.UTF8.GetString(contents), "the folder's record");
        Harness.Equal(root, written, "its ID");

        FolderEntry file = folder.Entries.First(entry => !entry.IsFolder);
        Harness.Equal(file.Id, (await client.GetFileAsync(file.Id)).Write().Id, "a file's ID");
        await server.DeleteLibraryAsync(id);
    }

    private async Task KeepsNewLibraryName()
    {
        (string id, SyncClient client, SeafileHttp http) = await OpenAsync("old name");
        using SeafileHttp _ = http;
        Commit before = await client.GetCommitAsync(await client.GetHeadAsync());
        await server.RenameLibraryAsync(id, "Live test: new name");
        string head = await SaveAsync(client, before, [await SendFileAsync(client, "a.txt", "a")]);
        Harness.Equal("Live test: new name", (await client.GetCommitAsync(head)).LibraryName, "the library's name");
        await server.DeleteLibraryAsync(id);
    }

    private async Task ServerMergesTwoChanges()
    {
        (string id, SyncClient client, SeafileHttp http) = await OpenAsync("at once");
        using SeafileHttp _ = http;
        await server.UploadAsync(id, "both.txt", "old"u8.ToArray());
        Commit before = await client.GetCommitAsync(await client.GetHeadAsync());
        await server.UploadAsync(id, "both.txt", "theirs"u8.ToArray());
        await server.UploadAsync(id, "theirs.txt", "x"u8.ToArray());
        await SaveAsync(client, before, [await SendFileAsync(client, "both.txt", "ours"), await SendFileAsync(client, "ours.txt", "y")]);

        IReadOnlyList<string> names = await server.ListAsync(id, "");
        string copy = names.FirstOrDefault(name => name.StartsWith("both.txt (SFConflict", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Expected a second copy among: " + string.Join(", ", names));
        Harness.Same(["both.txt", copy, "ours.txt", "theirs.txt"], names, "what is there");
        Harness.Equal("theirs", Encoding.UTF8.GetString(await server.DownloadAsync(id, "both.txt")), "the file that was saved first");
        Harness.Equal("ours", Encoding.UTF8.GetString(await server.DownloadAsync(id, copy)), "the copy");
        await server.DeleteLibraryAsync(id);
    }

    private async Task SendsLargeFileOnce()
    {
        (string id, SyncClient client, SeafileHttp http) = await OpenAsync("large");
        using SeafileHttp _ = http;
        byte[] contents = new byte[(FileSender.BlockLength * 5) + 1234];
        new Random(7).NextBytes(contents);
        FileObject sent = await new FileSender(client).SendAsync(new MemoryStream(contents));
        Harness.Equal(6, sent.BlockIds.Count, "parts");
        Harness.Equal(0, (await client.FindMissingBlocksAsync(sent.BlockIds)).Count, "parts still missing");

        (string fileId, byte[] record) = sent.Write();
        await client.SendObjectsAsync([KeyValuePair.Create(fileId, record)]);
        Commit before = await client.GetCommitAsync(await client.GetHeadAsync());
        await SaveAsync(client, before, [new FolderEntry("large.bin", fileId, false, sent.Size, Now, server.User)]);
        byte[] downloaded = await server.DownloadAsync(id, "large.bin");
        Harness.Check(contents.AsSpan().SequenceEqual(downloaded), "the same contents from the web page");
        await server.DeleteLibraryAsync(id);
    }

    private async Task RefusesReader()
    {
        (string id, SyncClient _, SeafileHttp ownerHttp) = await OpenAsync("read only");
        ownerHttp.Dispose();
        await using TestServer reader = await server.AddPersonAsync("reader");
        await server.ShareAsync(id, reader, "r");
        (SyncClient client, SeafileHttp http) = Connect(reader, id);
        using SeafileHttp _1 = http;
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.CheckMayChangeAsync(ThisDevice), "a reader asking to save");
        Harness.Equal(SeafileError.PermissionDenied, e.Error, "reason");
        Commit before = await client.GetCommitAsync(await client.GetHeadAsync());
        await Harness.FailsAsync<SeafileException>(() => SaveAsync(client, before, []), "a reader saving");
        await server.DeleteLibraryAsync(id);
    }

    private async Task<FolderEntry> SendFileAsync(SyncClient client, string name, string text)
    {
        FileObject file = await new FileSender(client).SendAsync(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        (string id, byte[] record) = file.Write();
        await client.SendObjectsAsync([KeyValuePair.Create(id, record)]);
        return new FolderEntry(name, id, false, file.Size, Now, server.User);
    }

    /// <summary>Saves a state whose top folder holds exactly these files.</summary>
    private async Task<string> SaveAsync(SyncClient client, Commit before, FolderEntry[] files)
    {
        (string rootId, byte[] record) = new FolderObject(files, []).Write();

        if (files.Length > 0)
        {
            await client.SendObjectsAsync([KeyValuePair.Create(rootId, record)]);
        }

        Author author = new(server.User, ThisDevice.Id, ThisDevice.Name, ThisDevice.AppVersion);
        return await client.SaveAsync(before.Next(rootId, author, "Live test", Now));
    }

    private async Task<(string Id, SyncClient Client, SeafileHttp Http)> OpenAsync(string name)
    {
        string id = await server.CreateLibraryAsync($"Live test: {name}");
        (SyncClient client, SeafileHttp http) = Connect(server, id);
        return (id, client, http);
    }

    private static (SyncClient Client, SeafileHttp Http) Connect(TestServer person, string library)
    {
        SeafileHttp http = new(person.Address, AccountScenarios.Product);
        AccountClient account = new(http, person.Token);
        return (new SyncClient(http, library, new LibraryToken(cancellation => account.GetLibraryTokenAsync(library, cancellation))), http);
    }
}

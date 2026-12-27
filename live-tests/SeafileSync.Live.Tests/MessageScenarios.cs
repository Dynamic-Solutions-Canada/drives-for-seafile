using System.Diagnostics;
using System.Net.Http.Headers;
using SeafileSync.Http;
using SeafileSync.Protocol;
using SeafileSync.Web;

namespace SeafileSync.Tests;

/// <summary>What a real server says by itself, and that its answers are up to date by then.</summary>
internal sealed class MessageScenarios(TestServer server)
{
    /// <summary>Longer than the server lets a computer be silent.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(40);

    public (string, Func<Task>)[] All =>
    [
        ("the server says at once that a file, a name, a lock or a right changed", TellsOfChanges),
        ("the connection for messages outlasts a time without any", OutlastsQuiet),
    ];

    private async Task TellsOfChanges()
    {
        string id = await server.CreateLibraryAsync("Message test");
        await using Listener listener = await ListenAsync(server, id);
        string head = await listener.Client.GetHeadAsync();

        await listener.ExpectAsync(() => server.UploadAsync(id, "Folder/a.docx", "a"u8.ToArray()), "a new file");
        Harness.Check((await HeadsAsync(listener))[id] != head, "the new state in the server's answer by then");

        await listener.ExpectAsync(() => server.RenameLibraryAsync(id, "Message test, renamed"), "a new name");
        head = (await HeadsAsync(listener))[id];
        Harness.Equal("Message test, renamed", (await listener.Client.GetCommitAsync(head)).LibraryName, "the name in the new state");
        IReadOnlyList<Library> list = await new AccountClient(listener.Http, server.Token).GetLibrariesAsync();
        Harness.Equal("Message test, renamed", list.First(library => library.Id == id).Name, "the name in the list by then");

        await listener.ExpectAsync(() => server.SetLockAsync(id, "Folder/a.docx", true), "a lock");
        Harness.Check((await SyncClient.GetLocksAsync(listener.Http, [listener.Client])).ContainsKey(id), "the lock in the server's answer by then");
        await listener.ExpectAsync(() => server.SetLockAsync(id, "Folder/a.docx", false), "the end of a lock");

        // Only the person whose rights they are is told.
        await using TestServer reader = await server.AddPersonAsync("reader");
        await server.ShareAsync(id, reader, "rw");
        await using Listener other = await ListenAsync(reader, id);
        await other.ExpectAsync(() => server.SetReadOnlyFolderAsync(id, "Folder", reader, isReadOnly: true), "a folder's rights");
        Harness.Check((await SyncClient.GetFolderRightsAsync(other.Http, [other.Client])).ContainsKey(id), "the right in the server's answer by then");
    }

    private async Task OutlastsQuiet()
    {
        await using Listener listener = await ListenAsync(server, await server.CreateLibraryAsync("Quiet test"));
        await Task.Delay(Quiet);
        await listener.ExpectAsync(() => server.CreateFolderAsync(listener.Id, "New"), "a change after a quiet time");
        Harness.Equal(1, listener.Told, "how often the connection changed");
    }

    private static Task<IReadOnlyDictionary<string, string>> HeadsAsync(Listener listener) => SyncClient.GetHeadsAsync(listener.Http, [listener.Id]);

    /// <summary>Has a person be told about a library.</summary>
    private static async Task<Listener> ListenAsync(TestServer person, string id)
    {
        SeafileHttp http = new(person.Address, new ProductInfoHeaderValue("seafile-sync-test", "1.0"));
        AccountClient account = new(http, person.Token);
        Listener listener = new(http, id, new SyncClient(http, id, new LibraryToken(cancellation => account.GetLibraryTokenAsync(id, cancellation))));
        await listener.StartAsync();
        return listener;
    }

    private sealed class Listener(SeafileHttp http, string id, SyncClient client) : IAsyncDisposable
    {
        private static readonly TimeSpan Spacing = TimeSpan.FromMilliseconds(100);

        private readonly ServerMessages _messages = new(http, Spacing);
        private readonly TaskCompletionSource<Exception?> _connected = new();
        private int _news;
        private int _told;

        public string Id => id;

        public SeafileHttp Http => http;

        public SyncClient Client => client;

        public int Told => Volatile.Read(ref _told);

        public async Task StartAsync()
        {
            _messages.Changed += () => Interlocked.Increment(ref _news);
            _messages.ConnectionChanged += problem =>
            {
                Interlocked.Increment(ref _told);
                _connected.TrySetResult(problem);
            };
            _messages.Follow([client]);

            if (await _connected.Task is { } problem)
            {
                throw problem;
            }

            // The message that asks for the library is still on its way.
            await Task.Delay(500);
        }

        /// <summary>Does something on the server and has it say so within three seconds.</summary>
        public async Task ExpectAsync(Func<Task> change, string what)
        {
            // Nothing from before may count.
            await Task.Delay(Spacing * 5);
            int before = Volatile.Read(ref _news);
            Stopwatch passed = Stopwatch.StartNew();
            await change();

            while (Volatile.Read(ref _news) == before)
            {
                Harness.Check(passed.Elapsed < TimeSpan.FromSeconds(3), "a message about " + what);
                await Task.Delay(10);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            http.Dispose();
        }
    }
}

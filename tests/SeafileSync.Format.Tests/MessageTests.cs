using System.Net.Http.Headers;
using SeafileSync.Http;
using SeafileSync.Protocol;

namespace SeafileSync.Tests;

/// <summary>Being told by the server when something changed, and doing without that.</summary>
internal static class MessageTests
{
    private static readonly ProductInfoHeaderValue Product = new("Test", "1.0");

    /// <summary>Shorter than in the app, so that nobody waits for it.</summary>
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(0.5);

    public static readonly (string, Func<Task>)[] All =
    [
        ("a message about a file, a lock or a right has the app look at once", TellsOfChanges),
        ("messages that mean nothing here are passed over", IgnoresOtherMessages),
        ("many messages in a row have the app look only now and then", SpacesOutNews),
        ("libraries that come and go are followed over the same connection", FollowsLibraries),
        ("a token that ended is replaced, but not over and over", ReplacesEndedToken),
        ("a library that sends no messages does not keep the others from it", FollowsTheOthers),
        ("a connection that breaks is made again", ConnectsAgain),
        ("a server without messages is asked again only after a while", TakesServersWithoutMessages),
        ("without libraries to follow there is no connection", ConnectsOnlyWhenNeeded),
    ];

    private static async Task TellsOfChanges()
    {
        await using Listener listener = new();
        await listener.FollowAsync("a");

        foreach (string kind in (string[])["repo-update", "file-lock-changed", "folder-perm-changed"])
        {
            int before = listener.News;
            await listener.Server.SendAsync(kind, "a");
            await UntilAsync(() => listener.News == before + 1, "news of " + kind);
            await Task.Delay(Spacing);
        }
    }

    private static async Task IgnoresOtherMessages()
    {
        await using Listener listener = new();
        await listener.FollowAsync("a");
        await listener.Server.SendAsync("comment-update", "a");
        await listener.Server.SendRawAsync("""{"type":"something new","content":{"list":[1,2]}}""");
        await listener.Server.SendRawAsync("{}");
        await Task.Delay(200);
        Harness.Equal(0, listener.News, "news");
        await listener.Server.SendAsync("repo-update", "a");
        await UntilAsync(() => listener.News == 1, "the connection to go on after them");
    }

    private static async Task SpacesOutNews()
    {
        await using Listener listener = new();
        await listener.FollowAsync("a");

        for (int i = 0; i < 50; i++)
        {
            await listener.Server.SendAsync("repo-update", "a");
        }

        await Task.Delay(Spacing / 2);
        Harness.Equal(1, listener.News, "news at once");
        await UntilAsync(() => listener.News == 2, "what came right after that to be told too");
        await Task.Delay(Spacing * 2);
        Harness.Equal(2, listener.News, "news in all");
    }

    private static async Task FollowsLibraries()
    {
        await using Listener listener = new();
        await listener.FollowAsync("a");
        listener.Follow("a", "b");
        await listener.HearsAsync("subscribe a token-1", "subscribe b token-2");
        listener.Follow("b");
        await listener.HearsAsync("subscribe a token-1", "subscribe b token-2", "unsubscribe a");
        listener.Follow("b");
        await Task.Delay(100);
        await listener.HearsAsync("subscribe a token-1", "subscribe b token-2", "unsubscribe a");
        Harness.Equal(1, listener.Server.Connections, "connections");
    }

    private static async Task ReplacesEndedToken()
    {
        await using Listener listener = new();
        await listener.FollowAsync("a", "b");

        // One that ended at once would only be the first of many, on a server that takes none.
        await listener.Server.SendAsync("jwt-expired", "a");
        await Task.Delay(200);
        listener.Follow("a", "b");
        await Task.Delay(200);
        await listener.HearsAsync("subscribe a token-1", "subscribe b token-2");

        await listener.Server.SendAsync("jwt-expired", "b");
        await UntilAsync(() => listener.Problems.LastOrDefault() is SeafileException { Error: SeafileError.PermissionDenied }, "a connection without any library to be given up");
    }

    private static async Task FollowsTheOthers()
    {
        await using Listener listener = new();
        listener.Server.Closed["a"] = true;
        await listener.FollowAsync("a", "b");
        await listener.HearsAsync("subscribe b token-1");
        await listener.Server.SendAsync("repo-update", "b");
        await UntilAsync(() => listener.News == 1, "news of the other library");
    }

    private static async Task ConnectsAgain()
    {
        await using Listener listener = new();
        await listener.FollowAsync("a");
        await listener.Server.DropAsync();
        await UntilAsync(() => listener.Problems.Count == 2, "the end of the messages to be told");
        Harness.Check(listener.Problems[1] is not null, "a reason for it");
        await Task.Delay(200);
        Harness.Equal(1, listener.Server.Connections, "connections before the wait is over");

        listener.Messages.TryNow();
        await UntilAsync(() => listener.Problems.Count == 3 && listener.Problems[2] is null, "messages to arrive again");
        await listener.Server.SendAsync("repo-update", "a");
        await UntilAsync(() => listener.News == 1, "news over the new connection");
    }

    private static async Task TakesServersWithoutMessages()
    {
        await using Listener listener = new();
        listener.Server.HasMessages = false;
        listener.Follow("a");
        await UntilAsync(() => listener.Problems.Count == 1, "that to be told");
        Harness.Check(listener.Problems[0] is SeafileException { Error: SeafileError.NotFound }, "the reason, not " + listener.Problems[0]);

        for (int i = 0; i < 5; i++)
        {
            listener.Follow("a");
            await Task.Delay(50);
        }

        Harness.Equal(1, listener.Server.Connections, "attempts");
        listener.Messages.TryNow();
        await UntilAsync(() => listener.Server.Connections == 2, "another attempt when asked for");
        await Task.Delay(100);
        Harness.Equal(1, listener.Problems.Count, "how often it is told");
    }

    private static async Task ConnectsOnlyWhenNeeded()
    {
        await using Listener listener = new();
        listener.Follow();
        await Task.Delay(200);
        Harness.Equal(0, listener.Server.Connections, "connections without a library");
        await listener.FollowAsync("a");
        listener.Follow();
        await listener.HearsAsync("subscribe a token-1", "closed");

        // It is not a failure, so nothing is told and nothing waits.
        Harness.Equal(1, listener.Problems.Count, "what was told");
        listener.Follow("a");
        await listener.HearsAsync("subscribe a token-1", "closed", "subscribe a token-2");
    }

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (int i = 0; i < 500; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("Expected: " + what);
    }

    /// <summary>The app's side of a connection to a <see cref="MessageServer"/>, and what it was told.</summary>
    private sealed class Listener : IAsyncDisposable
    {
        private readonly SeafileHttp _http;
        private int _news;

        public Listener()
        {
            _http = new SeafileHttp(Server.Address, Product);
            Messages = new ServerMessages(_http, Spacing);
            Messages.Changed += () => Interlocked.Increment(ref _news);
            Messages.ConnectionChanged += problem => Problems = [.. Problems, problem];
        }

        public MessageServer Server { get; } = new();

        public ServerMessages Messages { get; }

        public int News => Volatile.Read(ref _news);

        /// <summary>What was told about the connection: null when messages began to arrive, otherwise why not.</summary>
        public IReadOnlyList<Exception?> Problems { get; private set; } = [];

        public void Follow(params string[] ids) => Messages.Follow(MessageServer.Open(_http, ids));

        /// <summary>The same, and waits until the server knows about it.</summary>
        public async Task FollowAsync(params string[] ids)
        {
            Follow(ids);
            await UntilAsync(() => Problems.Count > 0 && Server.Heard.Count >= ids.Count(id => !Server.Closed.ContainsKey(id)), "messages to arrive");
            Harness.Check(Problems[0] is null, "no problem");
        }

        public async Task HearsAsync(params string[] expected)
        {
            await UntilAsync(() => Server.Heard.Count >= expected.Length, $"{expected.Length} messages at the server");
            Harness.Same(expected, Server.Heard, "what the server was sent");
        }

        public async ValueTask DisposeAsync()
        {
            await Messages.DisposeAsync();
            _http.Dispose();
            await Server.DisposeAsync();
        }
    }
}

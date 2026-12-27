using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using SeafileSync.Http;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace SeafileSync.Tests;

/// <summary>Server behaviour that a real server cannot easily be made to show.</summary>
internal static class ClientTests
{
    private static readonly Uri Server = new("https://seafile.test/");
    private static readonly ProductInfoHeaderValue Product = new("Test", "1.0");
    private static readonly Device ThisDevice = new(new string('a', 40), "Test PC", "1.0.0");

    public static readonly (string, Func<Task>)[] All =
    [
        ("a partial answer is followed by a request for the rest", AsksForTheRest),
        ("an answer that never makes progress is given up on", GivesUpWithoutProgress),
        ("a refused library token is replaced once", ReplacesTokenOnce),
        ("an account that lost access is reported, not retried for ever", ReportsLostAccess),
        ("a server that asks for a two-factor code is recognised", RecognisesTwoFactor),
        ("a redirect is not followed", DoesNotFollowRedirects),
        ("a server that sends visitors on is found before signing in", FindsMovedServers),
        ("a sign-in is not sent on to somewhere unsafe", RefusesUnsafeMoves),
        ("a connection that fails counts as offline", FailedConnectionIsOffline),
        ("a slow upload is not cut off as long as it goes on", WaitsForSlowUpload),
        ("what is sent can be sent again when a proxy first asks who is there", SendsAgain),
        ("a web page in the server's place is not taken for an answer to an upload", RefusesWebPage),
        ("a certificate that is not valid is told from a server that is not there", TellsBadCertificate),
        ("cancelling is not reported as offline", CancellingIsNotOffline),
        ("a block that does not match its checksum is refused", RefusesDamagedBlock),
        ("locks and folder rights are followed for all libraries at once", FollowsRules),
        ("a library that cannot be opened hides no locks in the others", AsksAboutTheOthers),
        ("a server without locks, or in trouble with them, holds nothing up", TakesServersWithoutLocks),
        ("attempts at something that keeps failing are spaced out", Harness.Sync(SpacesOutAttempts)),
    ];

    private static async Task FollowsRules()
    {
        string locks = """[{"repo_id": "library", "ts": 7, "locked_files": [{"path": "Docs/plan.docx", "by_me": 0}, {"path": "mine.docx", "by_me": 1}]}]""";
        string rights = """[{"repo_id": "library", "ts": 3, "user_perms": [{"path": "/Fixed", "permission": "r"}], "group_perms": null}]""";
        List<string> asked = [];
        SeafileHttp http = Http(async request =>
        {
            asked.Add(await request.Content!.ReadAsStringAsync());
            return Text(request.RequestUri!.AbsolutePath.EndsWith("locked-files", StringComparison.Ordinal) ? locks : rights);
        });
        SyncClient client = new(http, "library", new LibraryToken(_ => Task.FromResult("token")));
        RulesWatch watch = new(http);
        Harness.Check(watch.For("library").IsEmpty, "nothing to be held back before the server said so");

        await watch.UpdateAsync([client]);
        ChangeRules rules = watch.For("library");
        Harness.Check(rules.IsLocked("Docs/plan.docx") && rules.IsMine("mine.docx") && rules.IsReadOnly("Fixed/a.txt"), "what is locked and what may only be read");
        Harness.Check(watch.HasLocks, "a menu to offer locks from now on");

        await watch.UpdateAsync([client]);
        Harness.Check(ReferenceEquals(rules, watch.For("library")), "the rules to stay as they are");

        // The server can also be asked for news only. Then it may leave out a file locked in the same second as another.
        Harness.Check(asked.All(question => question.Contains("\"ts\":0", StringComparison.Ordinal)), "everything to be asked for each time");

        (locks, rights) = ("[]", "[]");
        await watch.UpdateAsync([client]);
        Harness.Check(watch.For("library").IsEmpty, "nothing to be held back any more");
    }

    private static async Task AsksAboutTheOthers()
    {
        List<string> asked = [];
        SeafileHttp http = Http(async request =>
        {
            asked.Add(await request.Content!.ReadAsStringAsync());
            return Text(request.RequestUri!.AbsolutePath.EndsWith("locked-files", StringComparison.Ordinal) ? """[{"repo_id": "library", "ts": 7, "locked_files": [{"path": "a.docx", "by_me": 0}]}]""" : "[]");
        });
        SyncClient open = new(http, "library", new LibraryToken(_ => Task.FromResult("token")));

        foreach (SeafileError reason in new[] { SeafileError.PermissionDenied, SeafileError.NotFound })
        {
            SyncClient closed = new(http, "closed", new LibraryToken(_ => Task.FromException<string>(new SeafileException(reason, "no token"))));
            RulesWatch watch = new(http);
            await watch.UpdateAsync([closed, open]);
            Harness.Check(watch.For("library").IsLocked("a.docx") && watch.HasLocks && watch.Problem is null, $"the lock in the other library to be known after {reason}");

            asked.Clear();
            await watch.UpdateAsync([closed]);
            Harness.Equal(0, asked.Count, "questions about no library at all");
        }

        // While the server is away nothing is known, so nothing that was known may be dropped.
        SyncClient away = new(http, "library", new LibraryToken(_ => Task.FromException<string>(new SeafileException(SeafileError.Offline, "away"))));
        RulesWatch remembered = new(http);
        await remembered.UpdateAsync([open]);
        await remembered.UpdateAsync([away]);
        Harness.Check(remembered.For("library").IsLocked("a.docx") && remembered.Problem is not null, "the lock to be remembered while the server is away");
    }

    private static async Task TakesServersWithoutLocks()
    {
        int status = 404;
        int requests = 0;
        SeafileHttp http = Http(_ =>
        {
            requests++;
            return Task.FromResult(status == 200 ? Text("""[{"repo_id": "library", "ts": 7, "locked_files": [{"path": "a.docx", "by_me": 0}]}]""") : Status(status));
        });
        SyncClient client = new(http, "library", new LibraryToken(_ => Task.FromResult("token")));
        RulesWatch watch = new(http);
        await watch.UpdateAsync([client]);
        await watch.UpdateAsync([client]);
        Harness.Equal(2, requests, "requests to a server that has neither locks nor rights");
        Harness.Check(watch.Problem is null && !watch.HasLocks, "that not to be a problem, and no menu to offer locks");

        status = 200;
        watch.AskAgain();
        await watch.UpdateAsync([client]);
        Harness.Check(watch.For("library").IsLocked("a.docx"), "a lock to be known once the server has them");

        // In trouble, the last answer stays in force.
        status = 500;
        await watch.UpdateAsync([client]);
        Harness.Check(watch.For("library").IsLocked("a.docx") && watch.Problem is not null, "the lock to be remembered");
    }

    private static void SpacesOutAttempts()
    {
        PretendClock clock = new();
        RetryDelay delay = new(clock);
        Harness.Check(delay.IsOver && !delay.HasFailed, "nothing to wait for at first");

        foreach (int seconds in new[] { 30, 60, 120, 300, 300, 300 })
        {
            Harness.Equal(TimeSpan.FromSeconds(seconds), delay.Fail(), "the wait");
            clock.Now += TimeSpan.FromSeconds(seconds - 1);
            Harness.Check(!delay.IsOver, $"to go on waiting for {seconds} seconds");
            clock.Now += TimeSpan.FromSeconds(1);
            Harness.Check(delay.IsOver, $"another attempt after {seconds} seconds");
        }

        delay.Reset();
        Harness.Check(delay.IsOver && !delay.HasFailed, "nothing to wait for after a success");
        Harness.Equal(TimeSpan.FromSeconds(30), delay.Fail(), "the wait after the next failure");
    }

    private static async Task AsksForTheRest()
    {
        Dictionary<string, string> records = Enumerable.Range(0, 5).Select(i => $"record {i}").ToDictionary(text => ObjectId.For(Encoding.UTF8.GetBytes(text)));
        int requests = 0;

        SyncClient client = Client(async request =>
        {
            requests++;
            string[] wanted = JsonSerializer.Deserialize<string[]>(await request.Content!.ReadAsStringAsync())!;
            // Two at a time, as the real server stops once its bundle is large enough.
            return Bytes([.. wanted.Take(2).SelectMany(id => Packed(id, records[id]))]);
        });

        Dictionary<string, byte[]> found = await client.GetObjectsAsync([.. records.Keys, ObjectId.Empty]);
        Harness.Equal(5, found.Count, "records");
        Harness.Equal(3, requests, "requests");
    }

    private static async Task GivesUpWithoutProgress()
    {
        SyncClient client = Client(_ => Task.FromResult(Bytes([])));
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.GetObjectsAsync([new string('1', 40)]), "an empty bundle");
        Harness.Equal(SeafileError.UnexpectedAnswer, e.Error, "reason");
    }

    private static async Task ReplacesTokenOnce()
    {
        int fetched = 0;
        List<string> saved = [];
        LibraryToken token = new(_ => Task.FromResult($"new {++fetched}"), "old", saved.Add);

        SyncClient client = Client(
            request => Task.FromResult(TokenOf(request) == "old" ? Status(403) : Text("""{"head_commit_id": "1111111111111111111111111111111111111111", "is_corrupted": 0}""")),
            token);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.GetHeadAsync()));
        Harness.Same(["new 1"], saved, "tokens fetched for eight requests at once");
    }

    private static async Task ReportsLostAccess()
    {
        int requests = 0;
        SyncClient client = Client(_ =>
        {
            requests++;
            return Task.FromResult(Status(403));
        });
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.GetHeadAsync(), "every token refused");
        Harness.Equal(SeafileError.PermissionDenied, e.Error, "reason");
        Harness.Equal(2, requests, "requests");
    }

    private static async Task RecognisesTwoFactor()
    {
        string? sentCode = null;

        AccountClient client = new(Http(request =>
        {
            sentCode = request.Headers.TryGetValues("X-Seafile-OTP", out IEnumerable<string>? values) ? values.Single() : null;

            if (sentCode == "123456")
            {
                return Task.FromResult(Text("""{"token": "signed in"}"""));
            }

            HttpResponseMessage refused = Status(400);
            refused.Headers.Add("X-Seafile-OTP", "required");
            return Task.FromResult(refused);
        }));

        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.SignInAsync("me", "secret", null, ThisDevice), "no code");
        Harness.Equal(SeafileError.TwoFactorRequired, e.Error, "reason");
        Harness.Equal("signed in", await client.SignInAsync("me", "secret", " 123456 ", ThisDevice), "token");
    }

    private static async Task DoesNotFollowRedirects()
    {
        int requests = 0;
        SyncClient client = Client(_ =>
        {
            requests++;
            HttpResponseMessage moved = Status(302);
            moved.Headers.Location = new Uri("https://elsewhere.test/");
            return Task.FromResult(moved);
        });
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.GetHeadAsync(), "a redirect");
        Harness.Equal(SeafileError.UnexpectedAnswer, e.Error, "reason");
        Harness.Equal(1, requests, "requests");
    }

    private static async Task FindsMovedServers()
    {
        // From http to https, then to another name with the server in a folder, as an old address often leads.
        Dictionary<string, string> moves = new()
        {
            ["http://old.test/api2/server-info/"] = "https://old.test/api2/server-info/",
            ["https://old.test/api2/server-info/"] = "https://new.test/seafile/api2/server-info/",
        };
        Harness.Equal(new Uri("https://new.test/seafile/"), await ServerFinder.FindAsync(new Uri("http://old.test/"), Moving(moves)), "address");
        Harness.Equal(new Uri("https://new.test/seafile/"), await ServerFinder.FindAsync(new Uri("https://new.test/seafile/"), Moving(moves)), "an address that is right already");
    }

    private static async Task RefusesUnsafeMoves()
    {
        Dictionary<string, string> moves = new()
        {
            ["https://unsafe.test/api2/server-info/"] = "http://unsafe.test/api2/server-info/",
            ["https://portal.test/api2/server-info/"] = "https://portal.test/login?next=/api2/server-info/",
            ["https://circle.test/api2/server-info/"] = "/api2/server-info/",
        };

        foreach (string address in new[] { "https://unsafe.test/", "https://portal.test/", "https://circle.test/" })
        {
            SeafileException e = await Harness.FailsAsync<SeafileException>(() => ServerFinder.FindAsync(new Uri(address), Moving(moves)), address);
            Harness.Equal(SeafileError.UnexpectedAnswer, e.Error, "reason");
        }
    }

    /// <summary>Connects to servers that send the given questions on and answer all others.</summary>
    private static Func<Uri, SeafileHttp> Moving(Dictionary<string, string> moves) => server => new SeafileHttp(server, Product, new Answering(request =>
    {
        if (!moves.TryGetValue(request.RequestUri!.ToString(), out string? target))
        {
            return Task.FromResult(Text("""{"version": "13.0.0", "features": []}"""));
        }

        HttpResponseMessage moved = Status(301);
        moved.Headers.Location = new Uri(target, UriKind.RelativeOrAbsolute);
        return Task.FromResult(moved);
    }));

    private static async Task FailedConnectionIsOffline()
    {
        SyncClient client = Client(_ => throw new HttpRequestException("no route"));
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.GetHeadAsync(), "no connection");
        Harness.Check(e is { Error: SeafileError.Offline, IsTemporary: true }, "offline, and worth trying again");

        SeafileException gateway = await Harness.FailsAsync<SeafileException>(() => Client(_ => Task.FromResult(Status(502))).GetHeadAsync(), "a proxy with no server behind it");
        Harness.Equal(SeafileError.Offline, gateway.Error, "reason");
    }

    private static async Task CancellingIsNotOffline()
    {
        using CancellationTokenSource stop = new();
        SyncClient client = Client(async _ =>
        {
            await stop.CancelAsync();
            stop.Token.ThrowIfCancellationRequested();
            return Status(200);
        });
        await Harness.FailsAsync<OperationCanceledException>(() => client.GetHeadAsync(stop.Token), "cancelled");
    }

    private static async Task RefusesDamagedBlock()
    {
        SyncClient client = Client(_ => Task.FromResult(Bytes([1, 2, 3])));
        await Harness.FailsAsync<SeafileException>(() => client.GetBlockAsync(new string('1', 40)), "other contents");
    }

    private static SyncClient Client(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer, ILibraryToken? token = null) =>
        new(Http(answer), "library", token ?? new LibraryToken(_ => Task.FromResult("token")));

    private static SeafileHttp Http(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) => new(Server, Product, new Answering(answer));

    private static string TokenOf(HttpRequestMessage request) => request.Headers.GetValues("Seafile-Repo-Token").Single();

    private static HttpResponseMessage Status(int code) => new((HttpStatusCode)code);

    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static byte[] Packed(string id, string record)
    {
        using MemoryStream packed = new();

        using (ZLibStream zlib = new(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(Encoding.UTF8.GetBytes(record));
        }

        byte[] length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)packed.Length);
        return [.. Encoding.ASCII.GetBytes(id), .. length, .. packed.ToArray()];
    }

    private static async Task WaitsForSlowUpload()
    {
        TimeSpan limit = TimeSpan.FromMilliseconds(500);
        byte[] contents = new byte[200 * 1024];
        Random.Shared.NextBytes(contents);

        foreach (bool stops in new[] { false, true })
        {
            using MemoryStream received = new();
            using SeafileHttp http = new(Server, Product, new SlowLine(received, TimeSpan.FromMilliseconds(150), stops ? contents.Length / 2 : int.MaxValue), limit);
            SyncClient client = new(http, "library", new LibraryToken(_ => Task.FromResult("token")));
            Task sending = client.SendBlockAsync(new string('a', 40), contents);

            if (stops)
            {
                SeafileException e = await Harness.FailsAsync<SeafileException>(() => sending, "a line that takes nothing any more");
                Harness.Equal(SeafileError.Offline, e.Error, "reason");
            }
            else
            {
                await sending;
                Harness.Same(contents, received.ToArray(), "what arrived");
            }
        }
    }

    private static async Task SendsAgain()
    {
        byte[] contents = new byte[100 * 1024];
        Random.Shared.NextBytes(contents);

        foreach (HttpContent body in new HttpContent[] { new ByteArrayContent(contents), new ReadOnlyMemoryContent(contents) })
        {
            using WatchedContent watched = new(body, _ => { });

            for (int time = 1; time <= 2; time++)
            {
                using MemoryStream received = new();
                await watched.CopyToAsync(received);
                Harness.Same(contents, received.ToArray(), $"what was sent, time {time}");
            }
        }
    }

    private static async Task RefusesWebPage()
    {
        SeafileHttp http = Http(_ => Task.FromResult(new HttpResponseMessage { Content = new StringContent("<html>Welcome to our hotel</html>", Encoding.UTF8, "text/html") }));
        SyncClient client = new(http, "library", new LibraryToken(_ => Task.FromResult("token")));
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.SendBlockAsync(new string('a', 40), new byte[] { 1 }), "an upload");
        Harness.Equal(SeafileError.Offline, e.Error, "reason");

        // Some servers call every answer a web page, also one that only says that all went well.
        SeafileHttp another = Http(_ => Task.FromResult(new HttpResponseMessage { Content = new StringContent(string.Empty, Encoding.UTF8, "text/html") }));
        await new SyncClient(another, "library", new LibraryToken(_ => Task.FromResult("token"))).SendBlockAsync(new string('a', 40), new byte[] { 1 });
    }

    private static async Task TellsBadCertificate()
    {
        SeafileHttp http = Http(_ => throw new HttpRequestException(HttpRequestError.SecureConnectionError, "no", new System.Security.Authentication.AuthenticationException("expired")));
        SyncClient client = new(http, "library", new LibraryToken(_ => Task.FromResult("token")));
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.GetHeadAsync(), "a request");
        Harness.Check(e is { Error: SeafileError.NotSecure, IsTemporary: true }, "the reason, and that it is worth trying again");
    }

    /// <summary>Takes what is sent bit by bit, and nothing more after a while.</summary>
    /// <param name="received">Gets what arrives.</param>
    /// <param name="pause">How long each part takes.</param>
    /// <param name="most">After how many bytes it stops.</param>
    private sealed class SlowLine(MemoryStream received, TimeSpan pause, int most) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await request.Content!.CopyToAsync(new Line(received, pause, most), cancellationToken);
            return new HttpResponseMessage();
        }

        private sealed class Line(MemoryStream received, TimeSpan pause, int most) : MemoryStream
        {
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(received.Length + buffer.Length > most ? Timeout.InfiniteTimeSpan : pause, cancellationToken);
                received.Write(buffer.Span);
            }
        }
    }

    private sealed class Answering(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => answer(request);
    }
}

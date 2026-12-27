using System.Net;
using System.Net.Http.Headers;
using SeafileSync.Http;
using SeafileSync.Web;

namespace SeafileSync.Tests;

/// <summary>Share links, pictures and pages of single files, with the answers a real server gave.</summary>
internal static class ItemTests
{
    private const string Library = "11111111-2222-3333-4444-555555555555";

    private const string Link = """{"repo_id":"x","path":"/note.txt","token":"a8933b","link":"https://seafile.test/f/a8933b/","expire_date":"2027-01-01T19:05:40+00:00","is_expired":false,"password":"secret one"}""";

    public static readonly (string, Func<Task>)[] All =
    [
        ("a share link is found with its password and its end", FindsLinks),
        ("a share link is made exactly as asked for", MakesLinks),
        ("why a share link was refused is passed on, but not logged", PassesOnReasons),
        ("a share link that could not be ended is not in what is logged", KeepsLinksOutOfLogs),
        ("something that is no web address is never offered as a link", RefusesOddLinks),
        ("a file without a picture is not an error, a missing server is", TellsMissingPictures),
        ("pages of files with odd names have the right address", FindsPages),
        ("folders on the server can be chosen from and made", ChoosesFolders),
    ];

    private static async Task FindsLinks()
    {
        List<string> asked = [];
        ItemClient client = Client(asked, _ => Text($"[{Link}]"));
        ShareLink? found = await client.FindLinkAsync(Library, "Docs & more/a+b.txt", isFolder: false);
        Harness.Equal(new ShareLink("a8933b", "https://seafile.test/f/a8933b/", "secret one", DateTimeOffset.Parse("2027-01-01T19:05:40Z", System.Globalization.CultureInfo.InvariantCulture), false), found, "the link");
        await client.FindLinkAsync(Library, "Docs", isFolder: true);
        await client.FindLinkAsync(Library, string.Empty, isFolder: true);
        Harness.Same(
            [
                $"GET /api/v2.1/share-links/?repo_id={Library}&path=%2FDocs%20%26%20more%2Fa%2Bb.txt ",
                $"GET /api/v2.1/share-links/?repo_id={Library}&path=%2FDocs%2F ",
                $"GET /api/v2.1/share-links/?repo_id={Library}&path=%2F ",
            ],
            asked,
            "the questions");
        Harness.Check(await Client([], _ => Text("[]")).FindLinkAsync(Library, "a.txt", isFolder: false) is null, "no link when there is none");
    }

    private static async Task MakesLinks()
    {
        List<string> asked = [];
        ItemClient client = Client(asked, _ => Text(Link));
        await client.CreateLinkAsync(Library, "a.txt", isFolder: false, null, null);
        await client.CreateLinkAsync(Library, "Docs", isFolder: true, "p&w", 7);
        await client.EndLinkAsync(new ShareLink("a8933b", "https://seafile.test/", null, null, false));
        Harness.Same(
            [
                $"POST /api/v2.1/share-links/ repo_id={Library}&path=%2Fa.txt",
                $"POST /api/v2.1/share-links/ repo_id={Library}&path=%2FDocs%2F&password=p%26w&expire_days=7",
                "DELETE /api/v2.1/share-links/a8933b/ ",
            ],
            asked,
            "the requests");
    }

    private static async Task ChoosesFolders()
    {
        List<string> asked = [];
        ItemClient client = Client(asked, _ => Text("""[{"type":"dir","name":"b"},{"type":"file","name":"x.txt"},{"type":"dir","name":"A & c"},{"type":"dir"}]"""));
        Harness.Same(["A & c", "b"], await client.GetFoldersAsync(Library, string.Empty), "the folders in a library");
        await client.GetFoldersAsync(Library, "Work/My & your");
        Harness.Check(await client.IsTakenAsync(Library, "Work", "X.TXT"), "a file's name to be taken");
        Harness.Check(!await client.IsTakenAsync(Library, "Work", "c"), "another name to be free");
        await Client(asked, _ => Text("\"success\"")).CreateFolderAsync(Library, "Work/New one");
        Harness.Same(
            [
                $"GET /api2/repos/{Library}/dir/?p=%2F&t=d ",
                $"GET /api2/repos/{Library}/dir/?p=%2FWork%2FMy%20%26%20your&t=d ",
                $"GET /api2/repos/{Library}/dir/?p=%2FWork ",
                $"GET /api2/repos/{Library}/dir/?p=%2FWork ",
                $"POST /api2/repos/{Library}/dir/?p=%2FWork%2FNew%20one operation=mkdir",
            ],
            asked,
            "the requests");
    }

    private static async Task PassesOnReasons()
    {
        ItemClient client = Client([], _ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error_msg":"Password is too short."}""") });
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.CreateLinkAsync(Library, "a.txt", isFolder: false, "x", null), "a short password");
        Harness.Equal("Password is too short.", e.Reason, "the server's reason");
        Harness.Check(!e.ToString().Contains("too short", StringComparison.Ordinal), "the reason not to be in what is logged");

        client = Client([], _ => new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("<html>") });
        e = await Harness.FailsAsync<SeafileException>(() => client.CreateLinkAsync(Library, "a.txt", isFolder: false, null, null), "an answer nobody can read");
        Harness.Equal(null, e.Reason, "the reason then");
    }

    private static async Task KeepsLinksOutOfLogs()
    {
        ItemClient client = Client([], _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.EndLinkAsync(new ShareLink("a8933b", "https://seafile.test/", null, null, false)), "a server in trouble");
        Harness.Check(!e.ToString().Contains("a8933b", StringComparison.Ordinal) && e.Message.Contains("share-links", StringComparison.Ordinal), "only the link's token to be left out");
    }

    private static async Task RefusesOddLinks()
    {
        foreach (string odd in new[] { "file:///C:/Windows", "javascript:alert(1)", "/f/a8933b/", string.Empty })
        {
            ItemClient client = Client([], _ => Text($$"""{"token":"a8933b","link":"{{odd}}"}"""));
            SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.CreateLinkAsync(Library, "a.txt", isFolder: false, null, null), $"'{odd}' as a link");
            Harness.Equal(SeafileError.UnexpectedAnswer, e.Error, "reason");
        }
    }

    private static async Task TellsMissingPictures()
    {
        int status = 200;
        List<string> asked = [];
        ItemClient client = Client(asked, _ => status == 200 ? Text("picture") : new HttpResponseMessage((HttpStatusCode)status));
        Harness.Equal(7, (await client.GetThumbnailAsync(Library, "Summer/lake.jpg", 256))?.Length, "the picture's bytes");
        Harness.Same([$"GET /api2/repos/{Library}/thumbnail/?p=%2FSummer%2Flake.jpg&size=256 "], asked, "the question");

        foreach (int none in new[] { 400, 403, 404 })
        {
            status = none;
            Harness.Check(await client.GetThumbnailAsync(Library, "note.txt", 256) is null, $"no picture after {none}");
        }

        foreach (int trouble in new[] { 401, 500, 502 })
        {
            status = trouble;
            await Harness.FailsAsync<SeafileException>(() => client.GetThumbnailAsync(Library, "lake.jpg", 256), $"{trouble} instead of a picture");
        }
    }

    private static async Task FindsPages()
    {
        Harness.Equal($"/lib/{Library}/file/Docs/50%25%20%23%3F.txt", ItemClient.PageOf(Library, "Docs/50% #?.txt", isFolder: false), "a file's page");
        Harness.Equal($"/library/{Library}/-/Docs/", ItemClient.PageOf(Library, "Docs", isFolder: true), "a folder's page");
        Harness.Equal($"/library/{Library}/-/", ItemClient.PageOf(Library, string.Empty, isFolder: true), "a library's page");
        Harness.Equal($"/repo/file_revisions/{Library}/?p=%2FDocs%2Fa%20b.txt", ItemClient.VersionsPageOf(Library, "Docs/a b.txt"), "the older versions");

        Uri address = await Client([], _ => Text("""{"token":"once"}""")).OpenPageAsync("/lib/x/file/a%20b.txt");
        Harness.Equal("https://seafile.test/client-login/?token=once&next=%2Flib%2Fx%2Ffile%2Fa%2520b.txt", address.AbsoluteUri, "the address for the browser");
    }

    /// <param name="asked">Receives each request in one line.</param>
    /// <param name="answer">What the server answers.</param>
    private static ItemClient Client(List<string> asked, Func<HttpRequestMessage, HttpResponseMessage> answer) => new(
        new SeafileHttp(new Uri("https://seafile.test/"), new ProductInfoHeaderValue("Test", "1.0"), new Answering(asked, answer)),
        "token");

    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };

    private sealed class Answering(List<string> asked, Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string form = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            asked.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {form}");
            return answer(request);
        }
    }
}

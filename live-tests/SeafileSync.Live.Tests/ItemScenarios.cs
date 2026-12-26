using System.Net;
using SeafileSync.Http;
using SeafileSync.Web;

namespace SeafileSync.Tests;

/// <summary>Share links, pictures and website pages of single files, as a real server gives them.</summary>
internal sealed class ItemScenarios(TestServer server)
{
    public (string, Func<Task>)[] All =>
    [
        ("a share link opens for a stranger until it is ended", SharesFiles),
        ("a share link can have a password and an end", ProtectsLinks),
        ("the server's reason for refusing a link reaches the person", SaysWhyNot),
        ("the server makes pictures of pictures, and of nothing else", MakesPictures),
        ("the website opens signed in, on the page of the file", OpensPages),
        ("folders on the server can be chosen from and made", ChoosesFolders),
    ];

    private async Task SharesFiles()
    {
        (ItemClient client, string library, SeafileHttp http) = await StartAsync("Links");
        using SeafileHttp connection = http;
        Harness.Check(await client.FindLinkAsync(library, "Docs/a & b.txt", isFolder: false) is null, "no link at first");
        ShareLink file = await client.CreateLinkAsync(library, "Docs/a & b.txt", isFolder: false, null, null);
        ShareLink folder = await client.CreateLinkAsync(library, "Docs", isFolder: true, null, null);
        ShareLink whole = await client.CreateLinkAsync(library, string.Empty, isFolder: true, null, null);
        Harness.Equal(file, await client.FindLinkAsync(library, "Docs/a & b.txt", isFolder: false), "the link when it is looked up");
        Harness.Equal(folder, await client.FindLinkAsync(library, "Docs", isFolder: true), "the folder's link when it is looked up");
        Harness.Check(file is { Password: null, Expires: null, IsExpired: false }, $"a link without conditions, not {file}");

        using HttpClient stranger = new();
        Harness.Equal("shared", await ReadAsync(stranger, file), "what a stranger downloads");
        Harness.Equal(HttpStatusCode.OK, (await stranger.GetAsync(new Uri(whole.Address))).StatusCode, "the whole library for a stranger");

        await client.EndLinkAsync(file);

        // The server answers with a page that says so, not with an error, so look at what a stranger gets.
        string page = await ReadAsync(stranger, file);
        Harness.Check(!page.Contains("shared", StringComparison.Ordinal) || page.Contains("<html", StringComparison.OrdinalIgnoreCase), $"nothing of the file once the link is ended, not '{page}'");

        Harness.Check(await client.FindLinkAsync(library, "Docs/a & b.txt", isFolder: false) is null, "no link any more");
        Harness.Equal(HttpStatusCode.OK, (await stranger.GetAsync(new Uri(folder.Address))).StatusCode, "the folder's link after that");
    }

    private async Task ChoosesFolders()
    {
        (ItemClient client, string library, SeafileHttp http) = await StartAsync("Choosing");
        using SeafileHttp connection = http;
        await client.CreateFolderAsync(library, "Docs/Mine & yours +1");
        await client.CreateFolderAsync(library, "Docs/Mine & yours +1/Grüße");
        Harness.Same(["Docs"], await client.GetFoldersAsync(library, string.Empty), "the folders in the library");
        Harness.Same(["Mine & yours +1"], await client.GetFoldersAsync(library, "Docs"), "the folders in a folder, without its files");
        Harness.Same(["Grüße"], await client.GetFoldersAsync(library, "Docs/Mine & yours +1"), "the folders in a new one");
        Harness.Check(await client.IsTakenAsync(library, "Docs", "mine & yours +1"), "the new folder's name to be taken");
        Harness.Check(!await client.IsTakenAsync(library, "Docs", "Other"), "another name to be free");
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.GetFoldersAsync(library, "None"), "a folder that is not there");
        Harness.Equal(SeafileError.NotFound, e.Error, "reason");
    }

    private async Task ProtectsLinks()
    {
        (ItemClient client, string library, SeafileHttp http) = await StartAsync("Protected links");
        using SeafileHttp connection = http;
        await client.CreateLinkAsync(library, "Docs/a & b.txt", isFolder: false, "Correct-horse-7", 3);
        ShareLink link = (await client.FindLinkAsync(library, "Docs/a & b.txt", isFolder: false))!;
        Harness.Equal("Correct-horse-7", link.Password, "the password, to pass it on again");
        TimeSpan rest = link.Expires!.Value - DateTimeOffset.UtcNow;
        Harness.Check(rest > TimeSpan.FromDays(2.9) && rest < TimeSpan.FromDays(3.1), $"three days, not {rest}");

        using HttpClient stranger = new();
        string page = await ReadAsync(stranger, link);
        Harness.Check(page != "shared" && page.Contains("password", StringComparison.OrdinalIgnoreCase), "a stranger to be asked for the password");
    }

    private async Task SaysWhyNot()
    {
        (ItemClient client, string library, SeafileHttp http) = await StartAsync("Refused links");
        using SeafileHttp connection = http;
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.CreateLinkAsync(library, "Docs", isFolder: true, "x", null), "a password of one letter");
        Harness.Check(e.Reason?.Contains("too short", StringComparison.Ordinal) == true, $"the reason, not '{e.Reason}'");
        e = await Harness.FailsAsync<SeafileException>(() => client.CreateLinkAsync(library, "none.txt", isFolder: false, null, null), "a file that is not there");
        Harness.Equal(SeafileError.NotFound, e.Error, "reason");
    }

    private async Task MakesPictures()
    {
        (ItemClient client, string library, SeafileHttp http) = await StartAsync("Pictures");
        using SeafileHttp connection = http;
        await server.UploadAsync(library, "Summer days/lake.bmp", TestPicture.Make(800, 400, (200, 30, 30)));
        byte[]? picture = await client.GetThumbnailAsync(library, "Summer days/lake.bmp", 256);
        Harness.Check(picture is { Length: > 100 and < 100_000 }, $"a small picture, not {picture?.Length} bytes");
        Harness.Check(await client.GetThumbnailAsync(library, "Docs/a & b.txt", 256) is null, "no picture of a text");
        Harness.Check(await client.GetThumbnailAsync(library, "none.bmp", 256) is null, "no picture of a file that is not there");
    }

    private async Task OpensPages()
    {
        (ItemClient client, string library, SeafileHttp http) = await StartAsync("Pages");
        using SeafileHttp connection = http;
        string file = ItemClient.PageOf(library, "Docs/a & b.txt", isFolder: false);

        foreach (string page in new[] { file, ItemClient.PageOf(library, "Docs", isFolder: true), ItemClient.VersionsPageOf(library, "Docs/a & b.txt") })
        {
            // A browser that nobody signed in with before.
            using HttpClient browser = new();
            using HttpResponseMessage answer = await browser.GetAsync(await client.OpenPageAsync(page));
            Harness.Equal(HttpStatusCode.OK, answer.StatusCode, page);
            Harness.Equal(page, Uri.UnescapeDataString(answer.RequestMessage!.RequestUri!.PathAndQuery) == Uri.UnescapeDataString(page) ? page : answer.RequestMessage.RequestUri.PathAndQuery, "where the browser ends up");
        }
    }

    /// <summary>What someone gets who downloads from a link. Read as bytes, because the server names encodings .NET does not have.</summary>
    private static async Task<string> ReadAsync(HttpClient stranger, ShareLink link)
    {
        using HttpResponseMessage answer = await stranger.GetAsync(new Uri(link.Address + "?dl=1"));
        return System.Text.Encoding.UTF8.GetString(await answer.Content.ReadAsByteArrayAsync());
    }

    private async Task<(ItemClient Client, string Library, SeafileHttp Http)> StartAsync(string name)
    {
        string library = await server.CreateLibraryAsync(name);
        await server.UploadAsync(library, "Docs/a & b.txt", "shared"u8.ToArray());
        SeafileHttp http = new(server.Address, AccountScenarios.Product);
        return (new ItemClient(http, server.Token), library, http);
    }
}

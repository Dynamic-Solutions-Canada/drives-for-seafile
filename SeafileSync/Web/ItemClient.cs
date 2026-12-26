using SeafileSync.Http;

namespace SeafileSync.Web;

/// <summary>
/// What the server's web interface offers for a single file or folder: links to share it, pictures of it, its pages on the
/// website, and the folders in it, for choosing one. Paths have forward slashes and none at either end. The empty path is the whole library.
/// </summary>
/// <param name="http">The connection to the server.</param>
/// <param name="signInToken">The account's token.</param>
public sealed class ItemClient(SeafileHttp http, string signInToken)
{
    private const string Links = "api/v2.1/share-links/";

    private readonly WebRequests _web = new(http, signInToken);

    /// <summary>Finds the link that this account made for a file or folder.</summary>
    /// <returns>The link, or null when there is none.</returns>
    /// <exception cref="SeafileException">The server refused, or could not be reached.</exception>
    public async Task<ShareLink?> FindLinkAsync(string libraryId, string path, bool isFolder, CancellationToken cancellation = default)
    {
        string question = $"{Links}?repo_id={Uri.EscapeDataString(libraryId)}&path={Uri.EscapeDataString(InWeb(path, isFolder))}";
        ShareLinkAnswer[] answers = await _web.GetAsync(question, WebJson.Default.ShareLinkAnswerArray, cancellation).ConfigureAwait(false);
        return answers.Select(ToLink).FirstOrDefault();
    }

    /// <summary>Makes a link that anybody can open. The server allows one for each file or folder.</summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="path">What to share in it.</param>
    /// <param name="isFolder">Whether that is a folder.</param>
    /// <param name="password">What visitors have to enter first, or null for nothing.</param>
    /// <param name="days">After how many days it stops working, or null for never.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <exception cref="SeafileException">
    /// The server refused, or could not be reached. <see cref="SeafileException.Reason"/> may say why, for example that the
    /// password is too short.
    /// </exception>
    public async Task<ShareLink> CreateLinkAsync(
        string libraryId,
        string path,
        bool isFolder,
        string? password,
        int? days,
        CancellationToken cancellation = default)
    {
        Dictionary<string, string> form = new() { ["repo_id"] = libraryId, ["path"] = InWeb(path, isFolder) };

        if (!string.IsNullOrEmpty(password))
        {
            form["password"] = password;
        }

        if (days is { } limit)
        {
            form["expire_days"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return ToLink(await _web.SendAsync(HttpMethod.Post, Links, form, WebJson.Default.ShareLinkAnswer, cancellation).ConfigureAwait(false));
    }

    /// <summary>Ends a link. Whoever has it can no longer open it.</summary>
    public Task EndLinkAsync(ShareLink link, CancellationToken cancellation = default) =>
        _web.SendAsync(HttpMethod.Delete, $"{Links}{Uri.EscapeDataString(link.Token)}/", cancellation);

    /// <summary>Lists the folders that are directly in a folder.</summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="path">The folder.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <returns>Their names, in the order people expect.</returns>
    /// <exception cref="SeafileException">The folder is not there, or the server could not be reached.</exception>
    public async Task<IReadOnlyList<string>> GetFoldersAsync(string libraryId, string path, CancellationToken cancellation = default)
    {
        ItemAnswer[] answers = await _web.GetAsync($"{FolderAddress(libraryId, path)}&t=d", WebJson.Default.ItemAnswerArray, cancellation).ConfigureAwait(false);
        return [.. answers
            .Where(answer => answer.Type == "dir" && !string.IsNullOrEmpty(answer.Name))
            .Select(answer => answer.Name!)
            .Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// Whether a folder has something with a name already. Names that differ only in capitals count as the same, because Windows
    /// cannot hold both.
    /// </summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="path">The folder.</param>
    /// <param name="name">The name.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <exception cref="SeafileException">The folder is not there, or the server could not be reached.</exception>
    public async Task<bool> IsTakenAsync(string libraryId, string path, string name, CancellationToken cancellation = default)
    {
        ItemAnswer[] answers = await _web.GetAsync(FolderAddress(libraryId, path), WebJson.Default.ItemAnswerArray, cancellation).ConfigureAwait(false);
        return answers.Any(answer => string.Equals(answer.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Makes a folder. Its name must not be taken, see <see cref="IsTakenAsync"/>: the server would not refuse, but choose another
    /// name without saying so.
    /// </summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="path">The folder to make. The one around it has to be there.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <exception cref="SeafileException">The server refused, or could not be reached.</exception>
    public async Task CreateFolderAsync(string libraryId, string path, CancellationToken cancellation = default) => await _web
        .SendAsync(HttpMethod.Post, FolderAddress(libraryId, path), [KeyValuePair.Create("operation", "mkdir")], WebJson.Default.String, cancellation)
        .ConfigureAwait(false);

    /// <summary>Gets a small picture of a file, which the server makes.</summary>
    /// <param name="libraryId">The library.</param>
    /// <param name="path">The file.</param>
    /// <param name="size">The longest side, in pixels.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <returns>An image file, or null when the server has no picture of it.</returns>
    /// <exception cref="SeafileException">The server could not be reached, or something is wrong with the account.</exception>
    public async Task<byte[]?> GetThumbnailAsync(string libraryId, string path, int size, CancellationToken cancellation = default)
    {
        try
        {
            string question = $"api2/repos/{Uri.EscapeDataString(libraryId)}/thumbnail/?p={Uri.EscapeDataString(InWeb(path, isFolder: false))}&size={size}";
            byte[] picture = await _web.SendAsync(HttpMethod.Get, question, cancellation).ConfigureAwait(false);
            return picture.Length > 0 ? picture : null;
        }
        catch (SeafileException e) when (e.Error is SeafileError.UnexpectedAnswer or SeafileError.PermissionDenied or SeafileError.NotFound)
        {
            // It answers like this for kinds it makes no pictures of, for damaged and for very large ones.
            return null;
        }
    }

    /// <summary>The address of a file's or folder's own page on the website.</summary>
    public static string PageOf(string libraryId, string path, bool isFolder) => isFolder
        ? $"/library/{libraryId}/-/{Escape(path)}{(path.Length > 0 ? "/" : string.Empty)}"
        : $"/lib/{libraryId}/file/{Escape(path)}";

    /// <summary>The address of the page that lists a file's older versions.</summary>
    public static string VersionsPageOf(string libraryId, string path) =>
        $"/repo/file_revisions/{libraryId}/?p={Uri.EscapeDataString(InWeb(path, isFolder: false))}";

    /// <summary>
    /// Makes an address that opens a page of the website in the browser with this account signed in. It works once and only
    /// for a short time, so it is not to be kept or logged.
    /// </summary>
    /// <param name="page">From <see cref="PageOf"/> or <see cref="VersionsPageOf"/>.</param>
    /// <param name="cancellation">Stops the request.</param>
    public async Task<Uri> OpenPageAsync(string page, CancellationToken cancellation = default)
    {
        TokenAnswer answer = await _web.SendAsync(HttpMethod.Post, "api2/client-login/", null, WebJson.Default.TokenAnswer, cancellation).ConfigureAwait(false);

        // Without such a token the page still opens, and the website asks for the password if it has to.
        return answer.Token is { Length: > 0 } token
            ? new Uri(http.Server, $"client-login/?token={Uri.EscapeDataString(token)}&next={Uri.EscapeDataString(page)}")
            : new Uri(http.Server, page.TrimStart('/'));
    }

    private static string FolderAddress(string libraryId, string path) =>
        $"api2/repos/{Uri.EscapeDataString(libraryId)}/dir/?p={Uri.EscapeDataString(path.Length == 0 ? "/" : $"/{path}")}";

    /// <summary>A path as the web interface writes it. A folder has to end in a slash, or the server looks for a file.</summary>
    private static string InWeb(string path, bool isFolder) => path.Length == 0 ? "/" : isFolder ? $"/{path}/" : $"/{path}";

    private static string Escape(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private static ShareLink ToLink(ShareLinkAnswer answer)
    {
        // It is copied and passed on, so nothing but a web address may be taken for one.
        if (string.IsNullOrEmpty(answer.Token) || !Uri.TryCreate(answer.Link, UriKind.Absolute, out Uri? address) || address.Scheme is not ("http" or "https"))
        {
            throw new SeafileException(SeafileError.UnexpectedAnswer, "The server did not say what the link is.");
        }

        DateTimeOffset? expires = DateTimeOffset.TryParse(answer.ExpireDate, System.Globalization.CultureInfo.InvariantCulture, out DateTimeOffset date) ? date : null;
        return new ShareLink(answer.Token, address.AbsoluteUri, string.IsNullOrEmpty(answer.Password) ? null : answer.Password, expires, answer.IsExpired);
    }
}

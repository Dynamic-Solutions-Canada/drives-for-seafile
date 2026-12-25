using System.Net.Http.Headers;
using System.Text.Json.Serialization.Metadata;
using SeafileSync.Http;

namespace SeafileSync.Web;

/// <summary>
/// The server's web interface: signing in, and finding out which libraries and departments an account has. File
/// contents go through <see cref="Protocol.SyncClient"/> instead.
/// </summary>
/// <param name="http">The connection to the server.</param>
/// <param name="signInToken">The token from <see cref="SignInAsync"/>, or null before signing in.</param>
public sealed class AccountClient(SeafileHttp http, string? signInToken = null)
{
    /// <summary>Asks what the server is, which also shows that the address really leads to a Seafile server.</summary>
    public async Task<ServerInfo> GetServerInfoAsync(CancellationToken cancellation = default)
    {
        ServerInfoAnswer answer = await GetAsync("api2/server-info/", WebJson.Default.ServerInfoAnswer, cancellation).ConfigureAwait(false);

        if (string.IsNullOrEmpty(answer.Version))
        {
            throw new SeafileException(SeafileError.UnexpectedAnswer, "The address does not lead to a Seafile server.");
        }

        return new ServerInfo(answer.Version, answer.Features?.Contains("seafile-pro") == true);
    }

    /// <summary>Signs in with a password.</summary>
    /// <param name="user">The sign-in name or email address.</param>
    /// <param name="password">The password. It is sent once and never kept.</param>
    /// <param name="twoFactorCode">The code from the person's authenticator, once the server has asked for one.</param>
    /// <param name="device">This computer. The sign-in is listed under its name and can be ended there.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <returns>A token that stands for the sign-in until it is ended on the server.</returns>
    /// <exception cref="SeafileException">
    /// <see cref="SeafileError.TwoFactorRequired"/> when a code is needed, or when the one given was wrong.
    /// </exception>
    public async Task<string> SignInAsync(
        string user,
        string password,
        string? twoFactorCode,
        Device device,
        CancellationToken cancellation = default)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(http.Server, "api2/auth-token/"));
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = user,
            ["password"] = password,
            ["platform"] = "windows",
            ["device_id"] = device.Id,
            ["device_name"] = device.Name,
            ["client_version"] = device.AppVersion,
            ["platform_version"] = string.Empty,
        });

        if (!string.IsNullOrWhiteSpace(twoFactorCode))
        {
            request.Headers.Add("X-Seafile-OTP", twoFactorCode.Trim());
        }

        try
        {
            TokenAnswer answer = await http.SendForJsonAsync(request, WebJson.Default.TokenAnswer, cancellation).ConfigureAwait(false);
            return answer.Token
                ?? throw new SeafileException(SeafileError.UnexpectedAnswer, "The server accepted the sign-in but sent no token.");
        }
        catch (SeafileException e) when (e.Error == SeafileError.UnexpectedAnswer && e.InnerException is null)
        {
            // A wrong name or password comes back as 400, the same status as a malformed request.
            throw new SeafileException(SeafileError.SignInRejected, e.Message, e);
        }
    }

    public async Task<Account> GetAccountAsync(CancellationToken cancellation = default)
    {
        AccountAnswer answer = await GetAsync("api2/account/info/", WebJson.Default.AccountAnswer, cancellation).ConfigureAwait(false);
        string id = answer.Email ?? string.Empty;
        return new Account(id, answer.Name ?? id, answer.ContactEmail ?? string.Empty);
    }

    /// <summary>Lists every library the account can open, once for each way it can see it.</summary>
    public async Task<IReadOnlyList<Library>> GetLibrariesAsync(CancellationToken cancellation = default)
    {
        LibraryAnswer[] answers = await GetAsync("api2/repos/", WebJson.Default.LibraryAnswerArray, cancellation).ConfigureAwait(false);
        return [.. answers.Select(ToLibrary).OfType<Library>()];
    }

    /// <summary>Lists the account's departments. Empty on a server without that feature.</summary>
    public async Task<IReadOnlyList<Department>> GetDepartmentsAsync(CancellationToken cancellation = default)
    {
        try
        {
            DepartmentAnswer[] answers = await GetAsync("api/v2.1/departments/", WebJson.Default.DepartmentAnswerArray, cancellation).ConfigureAwait(false);
            return [.. answers.Select(answer => new Department(answer.Id, answer.Name ?? string.Empty))];
        }
        catch (SeafileException e) when (e.Error is SeafileError.PermissionDenied or SeafileError.NotFound)
        {
            // The free edition refuses this request, and versions before departments existed do not know it.
            return [];
        }
    }

    /// <summary>
    /// Gets the token that opens one library for syncing. The server makes a new one each time, so keep it.
    /// </summary>
    /// <exception cref="SeafileException">The account can no longer open the library.</exception>
    public async Task<string> GetLibraryTokenAsync(string libraryId, CancellationToken cancellation = default)
    {
        string path = "api2/repo-tokens/?repos=" + Uri.EscapeDataString(libraryId);
        Dictionary<string, string> tokens = await GetAsync(path, WebJson.Default.DictionaryStringString, cancellation).ConfigureAwait(false);

        return tokens.TryGetValue(libraryId, out string? token)
            ? token
            : throw new SeafileException(SeafileError.PermissionDenied, "The account cannot open this library.");
    }

    /// <summary>Makes a new, empty library that belongs to the account.</summary>
    /// <returns>Its ID.</returns>
    /// <exception cref="SeafileException">The server does not let this account make any, or there is no space left.</exception>
    public async Task<string> CreateLibraryAsync(string name, CancellationToken cancellation = default)
    {
        using HttpRequestMessage request = Request(HttpMethod.Post, "api2/repos/");
        request.Content = new FormUrlEncodedContent([KeyValuePair.Create("name", name)]);
        NewLibraryAnswer answer = await http.SendForJsonAsync(request, WebJson.Default.NewLibraryAnswer, cancellation).ConfigureAwait(false);

        return Guid.TryParseExact(answer.RepoId, "D", out _)
            ? answer.RepoId
            : throw new SeafileException(SeafileError.UnexpectedAnswer, "The server did not say which library it made.");
    }

    /// <summary>Ends the sign-in on the server, so its token stops working.</summary>
    public async Task SignOutAsync(CancellationToken cancellation = default)
    {
        using HttpRequestMessage request = Request(HttpMethod.Post, "api2/logout-device/");
        await http.SendForBytesAsync(request, cancellation).ConfigureAwait(false);
    }

    private async Task<T> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellation)
    {
        using HttpRequestMessage request = Request(HttpMethod.Get, path);
        return await http.SendForJsonAsync(request, type, cancellation).ConfigureAwait(false);
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        HttpRequestMessage request = new(method, new Uri(http.Server, path));

        if (signInToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Token", signInToken);
        }

        return request;
    }

    /// <summary>Turns a listed library into ours, or null when the entry is incomplete.</summary>
    private static Library? ToLibrary(LibraryAnswer answer)
    {
        if (string.IsNullOrEmpty(answer.Id) || string.IsNullOrEmpty(answer.Name))
        {
            return null;
        }

        LibraryKind kind = answer.Type switch
        {
            "repo" => LibraryKind.Mine,
            "srepo" => LibraryKind.SharedWithMe,
            // Libraries shared with everyone are listed as belonging to a group that has no number.
            "grepo" when answer.GroupId is null or 0 => LibraryKind.SharedWithAll,
            "grepo" => LibraryKind.Group,
            _ => LibraryKind.SharedWithMe,
        };

        return new Library
        {
            Id = answer.Id,
            Name = answer.Name,
            Kind = kind,
            GroupId = kind == LibraryKind.Group ? answer.GroupId : null,
            GroupName = kind == LibraryKind.Group ? answer.GroupName : null,
            Owner = answer.Owner ?? string.Empty,
            CanWrite = answer.Permission is "rw" or "admin",
            Encrypted = answer.Encrypted,
            FormatVersion = answer.Version,
            Size = answer.Size ?? 0,
            HeadCommitId = answer.HeadCommitId ?? string.Empty,
        };
    }
}

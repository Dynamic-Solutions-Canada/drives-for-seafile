using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace SeafileSync.Tests;

/// <summary>
/// Changes things on the throwaway server the way another person would, through its web interface. It shares no
/// code with what is being tested, so a mistake there cannot hide itself.
/// </summary>
internal sealed class TestServer : IAsyncDisposable
{
    /// <summary>A server without a licence allows three people, one of whom is the administrator.</summary>
    private static readonly SemaphoreSlim FreePlaces = new(2);

    private readonly HttpClient _client;

    /// <summary>The administrator who made this person and removes them again. Null for the administrator.</summary>
    private readonly TestServer? _maker;

    private TestServer(Uri address, string user, string password, TestServer? maker)
    {
        _maker = maker;
        Address = address;
        User = user;
        Password = password;
        _client = new HttpClient { BaseAddress = address };
    }

    public Uri Address { get; }

    public string User { get; }

    public string Password { get; }

    /// <summary>
    /// A sign-in token that scenarios may share. The server allows only so many sign-ins a minute, so only those that
    /// are about signing in do it themselves.
    /// </summary>
    public string Token { get; private set; } = string.Empty;

    /// <summary>The server that live-tests/run.sh started, signed in as its administrator.</summary>
    public static async Task<TestServer> ConnectAsync()
    {
        Uri address = new(Variable("SEAFILE_TEST_URL") + "/");

        if (!address.IsLoopback)
        {
            throw new InvalidOperationException("The live tests only run against a server on this machine.");
        }

        TestServer server = await SignInAsync(address, Variable("SEAFILE_TEST_USER"), Variable("SEAFILE_TEST_PASSWORD"), null);
        await server.RemoveLeftoverPeopleAsync();
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();

        if (_maker is not null)
        {
            await _maker.RemovePersonAsync(User);
            FreePlaces.Release();
        }
    }

    /// <summary>
    /// Makes a second person and signs in as them. They are removed when disposed of. Waits for its turn when there
    /// are already as many people as the server allows.
    /// </summary>
    public async Task<TestServer> AddPersonAsync(string name)
    {
        await FreePlaces.WaitAsync();
        string email = $"{name.Replace(" ", "-", StringComparison.Ordinal)}-{Guid.NewGuid():N}@example.com";
        const string password = "Throwaway-1-password";
        JsonNode? person = await SendAsync(HttpMethod.Post, "api/v2.1/admin/users/", Form(("email", email), ("password", password), ("name", name)));
        // The server gives every account a name of its own, which is not the address it was made with.
        return await SignInAsync(Address, Text(person, "email"), password, this);
    }

    /// <summary>What other people see this account called.</summary>
    public async Task<string> GetNameAsync() => Text(await SendAsync(HttpMethod.Get, "api2/account/info/"), "name");

    /// <summary>Gives a person another name. Only the administrator can.</summary>
    public Task RenamePersonAsync(TestServer person, string name) =>
        SendAsync(HttpMethod.Put, $"api/v2.1/admin/users/{Uri.EscapeDataString(person.User)}/", Form(("name", name)));

    public async Task<string> CreateLibraryAsync(string name) =>
        Text(await SendAsync(HttpMethod.Post, "api2/repos/", Form(("name", name))), "repo_id");

    /// <summary>Makes a library whose contents the server keeps encrypted.</summary>
    public async Task<string> CreateEncryptedLibraryAsync(string name, string password) =>
        Text(await SendAsync(HttpMethod.Post, "api2/repos/", Form(("name", name), ("passwd", password))), "repo_id");

    /// <summary>The IDs of the account's own libraries.</summary>
    public Task<IReadOnlyList<string>> ListLibrariesAsync() => ListLibrariesAsync("mine");

    /// <summary>The IDs of the libraries that others shared with the account.</summary>
    public Task<IReadOnlyList<string>> ListSharedLibrariesAsync() => ListLibrariesAsync("shared");

    private async Task<IReadOnlyList<string>> ListLibrariesAsync(string type) =>
        [.. (await SendAsync(HttpMethod.Get, "api2/repos/?type=" + type))!.AsArray().Select(library => Text(library, "id"))];

    public Task RenameLibraryAsync(string library, string name) =>
        SendAsync(HttpMethod.Post, $"api2/repos/{library}/?op=rename", Form(("repo_name", name)));

    public Task DeleteLibraryAsync(string library) => SendAsync(HttpMethod.Delete, $"api2/repos/{library}/");

    /// <summary>Makes a department with one library and adds a person to it. Only the administrator can.</summary>
    /// <param name="name">The department's name.</param>
    /// <param name="libraryName">Its library's name.</param>
    /// <param name="member">Who to add. The administrator when null.</param>
    public async Task<(int Department, string Library)> CreateDepartmentAsync(string name, string libraryName, TestServer? member = null)
    {
        JsonNode? group = await SendAsync(HttpMethod.Post, "api/v2.1/admin/address-book/groups/", Form(("group_name", name), ("parent_group", "-1"), ("group_owner", "system admin")));
        int id = group!["id"]!.GetValue<int>();
        await JoinDepartmentAsync(id, member ?? this);
        JsonNode? library = await SendAsync(HttpMethod.Post, $"api/v2.1/admin/groups/{id}/group-owned-libraries/", Form(("repo_name", libraryName)));
        return (id, Text(library, "repo_id"));
    }

    /// <summary>Adds a person to a department. Only the administrator can.</summary>
    public Task JoinDepartmentAsync(int department, TestServer person) =>
        SendAsync(HttpMethod.Post, $"api/v2.1/admin/groups/{department}/members/", Form(("email", person.User)));

    /// <summary>Takes a person out of a department, whose libraries they then no longer see. Only the administrator can.</summary>
    public Task LeaveDepartmentAsync(int department, TestServer person) =>
        SendAsync(HttpMethod.Delete, $"api/v2.1/admin/groups/{department}/members/{Uri.EscapeDataString(person.User)}/");

    /// <summary>
    /// Shares a library that belongs to a department with one person outside it. Only the administrator can, who has to be in the
    /// department and runs it from then on.
    /// </summary>
    public async Task ShareFromDepartmentAsync(int department, string library, TestServer person, string permission)
    {
        await SendAsync(HttpMethod.Put, $"api/v2.1/admin/groups/{department}/members/{Uri.EscapeDataString(User)}/", Form(("is_admin", "true")));
        await SendAsync(HttpMethod.Post, $"api/v2.1/group-owned-libraries/{library}/user-share/", Form(("username", person.User), ("permission", permission), ("path", "/")));
    }

    /// <summary>Shares a library with everyone on the server.</summary>
    public Task ShareWithEveryoneAsync(string library, string permission) =>
        SendAsync(HttpMethod.Put, $"api2/shared-repos/{library}/?share_type=public&permission={permission}");

    /// <summary>Shares a library with one person.</summary>
    /// <param name="library">The library.</param>
    /// <param name="person">Who to share it with.</param>
    /// <param name="permission">"r" to read, "rw" to change it too.</param>
    public Task ShareAsync(string library, TestServer person, string permission) =>
        SendAsync(HttpMethod.Put, $"api2/repos/{library}/dir/shared_items/?p=/", Form(("share_type", "user"), ("username", person.User), ("permission", permission)));

    /// <summary>Shares one folder of a library with one person, who sees it as a library of that name.</summary>
    public Task ShareFolderAsync(string library, string folder, TestServer person, string permission) =>
        SendAsync(HttpMethod.Put, $"api2/repos/{library}/dir/shared_items/?p=/{Uri.EscapeDataString(folder)}", Form(("share_type", "user"), ("username", person.User), ("permission", permission)));

    /// <summary>Ends the sharing of a library with one person.</summary>
    public Task EndShareAsync(string library, TestServer person) =>
        SendAsync(HttpMethod.Delete, $"api2/repos/{library}/dir/shared_items/?p=/&share_type=user&username={Uri.EscapeDataString(person.User)}");

    /// <summary>Gives someone a library is shared with other rights.</summary>
    public Task ChangeShareAsync(string library, TestServer person, string permission) =>
        SendAsync(HttpMethod.Post, $"api2/repos/{library}/dir/shared_items/?p=/&share_type=user&username={Uri.EscapeDataString(person.User)}", Form(("permission", permission)));

    /// <summary>Lets someone the library is shared with only read one folder of it, or takes that back.</summary>
    public Task SetReadOnlyFolderAsync(string library, string folder, TestServer person, bool isReadOnly) =>
        SendAsync(isReadOnly ? HttpMethod.Post : HttpMethod.Delete, $"api2/repos/{library}/user-folder-perm/", Form(("user_email", person.User), ("folder_path", "/" + folder), ("permission", "r")));

    /// <summary>
    /// Hides a folder from a person, or ends that. The server then lets that person open the whole library on its website
    /// only.
    /// </summary>
    public Task SetHiddenFolderAsync(string library, string folder, TestServer person, bool isHidden) =>
        SendAsync(isHidden ? HttpMethod.Post : HttpMethod.Delete, $"api2/repos/{library}/user-folder-perm/", Form(("user_email", person.User), ("folder_path", "/" + folder), ("permission", "invisible")));

    /// <summary>Locks a file for everyone else, or ends that.</summary>
    public Task SetLockAsync(string library, string path, bool isLocked) =>
        SendAsync(HttpMethod.Put, $"api/v2.1/repos/{library}/file/?p=/{Uri.EscapeDataString(path)}", JsonContent.Create(new { operation = isLocked ? "lock" : "unlock" }));

    /// <summary>Whether a file is locked, and whether by this person: "free", "mine" or "theirs".</summary>
    public async Task<string> GetLockAsync(string library, string path)
    {
        int slash = path.LastIndexOf('/');
        JsonNode? items = await SendAsync(HttpMethod.Get, $"api2/repos/{library}/dir/?p=/{Uri.EscapeDataString(path[..Math.Max(slash, 0)])}");
        JsonNode? file = items!.AsArray().FirstOrDefault(item => Text(item, "name") == path[(slash + 1)..]);
        return file?["is_locked"]?.GetValue<bool>() != true ? "free" : file["locked_by_me"]?.GetValue<bool>() == true ? "mine" : "theirs";
    }

    /// <summary>Adds or replaces a file, making any folders it needs.</summary>
    public async Task UploadAsync(string library, string path, byte[] contents)
    {
        int slash = path.LastIndexOf('/');
        JsonNode? link = await SendAsync(HttpMethod.Get, $"api2/repos/{library}/upload-link/?p=/");

        using MultipartFormDataContent form = [];
        form.Add(new StringContent("/"), "parent_dir");
        form.Add(new StringContent("1"), "replace");

        if (slash >= 0)
        {
            form.Add(new StringContent(path[..slash]), "relative_path");
        }

        ByteArrayContent file = new(contents);
        // Written by hand: the usual way encodes accents in a form this server does not read. Header text is sent one
        // byte per character, so the name's UTF-8 bytes are passed as if each were a character.
        string name = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes(path[(slash + 1)..]));
        file.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"file\"; filename=\"{name}\"");
        form.Add(file);

        await SendAsync(HttpMethod.Post, link!.GetValue<string>() + "?ret-json=1", form);
    }

    /// <summary>Adds many small files to a folder in one request.</summary>
    public async Task UploadManyAsync(string library, string folder, IReadOnlyList<string> names)
    {
        JsonNode? link = await SendAsync(HttpMethod.Get, $"api2/repos/{library}/upload-link/?p=/");
        using MultipartFormDataContent form = [];
        form.Add(new StringContent("/"), "parent_dir");
        form.Add(new StringContent(folder), "relative_path");

        foreach (string name in names)
        {
            form.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(name)), "file", name);
        }

        await SendAsync(HttpMethod.Post, link!.GetValue<string>() + "?ret-json=1", form);
    }

    public Task CreateFolderAsync(string library, string path) =>
        SendAsync(HttpMethod.Post, $"api2/repos/{library}/dir/?p=/{Uri.EscapeDataString(path)}", Form(("operation", "mkdir")));

    public Task CreateEmptyFileAsync(string library, string path) =>
        SendAsync(HttpMethod.Post, $"api2/repos/{library}/file/?p=/{Uri.EscapeDataString(path)}", Form(("operation", "create")));

    public Task RenameFileAsync(string library, string path, string newName) =>
        SendAsync(HttpMethod.Post, $"api/v2.1/repos/{library}/file/?p=/{Uri.EscapeDataString(path)}", Form(("operation", "rename"), ("newname", newName)));

    public Task RenameFolderAsync(string library, string path, string newName) =>
        SendAsync(HttpMethod.Post, $"api/v2.1/repos/{library}/dir/?p=/{Uri.EscapeDataString(path)}", Form(("operation", "rename"), ("newname", newName)));

    /// <summary>Moves a file to another folder of the same library.</summary>
    public Task MoveFileAsync(string library, string path, string toFolder) =>
        SendAsync(HttpMethod.Post, $"api/v2.1/repos/{library}/file/?p=/{Uri.EscapeDataString(path)}", Form(("operation", "move"), ("dst_repo", library), ("dst_dir", "/" + toFolder)));

    public Task DeleteFileAsync(string library, string path) =>
        SendAsync(HttpMethod.Delete, $"api2/repos/{library}/file/?p=/{Uri.EscapeDataString(path)}");

    public Task DeleteFolderAsync(string library, string path) =>
        SendAsync(HttpMethod.Delete, $"api2/repos/{library}/dir/?p=/{Uri.EscapeDataString(path)}");

    /// <summary>Brings back a deleted folder the way the web page's trash does.</summary>
    /// <param name="library">The library.</param>
    /// <param name="path">The folder.</param>
    /// <param name="state">A state of the library in which it was still there.</param>
    public Task RestoreFolderAsync(string library, string path, string state) =>
        SendAsync(HttpMethod.Put, $"api2/repos/{library}/dir/revert/", Form(("p", "/" + path), ("commit_id", state)));

    /// <summary>Puts a whole library back to an earlier state the way the web page's history does.</summary>
    public Task RestoreLibraryAsync(string library, string state) =>
        SendAsync(HttpMethod.Post, $"api/v2.1/repos/{library}/commits/{state}/revert/");

    /// <summary>The names of what the web page shows in a folder, in order.</summary>
    public async Task<IReadOnlyList<string>> ListAsync(string library, string folder)
    {
        JsonNode? items = await SendAsync(HttpMethod.Get, $"api2/repos/{library}/dir/?p=/{Uri.EscapeDataString(folder)}");
        return [.. items!.AsArray().Select(item => Text(item, "name")).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Everything in a library, as "folder/file = contents", and "folder/" for each folder, in order.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReadAllAsync(string library)
    {
        JsonNode? answer = await SendAsync(HttpMethod.Get, $"api/v2.1/repos/{library}/dir/?p=/&recursive=1");
        List<string> found = [];

        foreach (JsonNode? item in answer!["dirent_list"]!.AsArray())
        {
            string path = (Text(item, "parent_dir") + "/" + Text(item, "name")).Replace("//", "/", StringComparison.Ordinal).TrimStart('/');
            found.Add(Text(item, "type") == "dir" ? path + "/" : $"{path} = {await ReadAsync(library, path)}");
        }

        return [.. found.Order(StringComparer.Ordinal)];
    }

    /// <summary>When a file was last changed as the server has it, in seconds since 1970 (UTC).</summary>
    public async Task<long> GetDateAsync(string library, string path) =>
        (await SendAsync(HttpMethod.Get, $"api2/repos/{library}/file/detail/?p=/{Uri.EscapeDataString(path)}"))!["mtime"]!.GetValue<long>();

    /// <summary>Downloads a file the way a browser does.</summary>
    public async Task<byte[]> DownloadAsync(string library, string path)
    {
        JsonNode? link = await SendAsync(HttpMethod.Get, $"api2/repos/{library}/file/?p=/{Uri.EscapeDataString(path)}");
        return await _client.GetByteArrayAsync(link!.GetValue<string>());
    }

    /// <summary>A text file's contents, or null when there is no such file.</summary>
    public async Task<string?> ReadAsync(string library, string path)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(await DownloadAsync(library, path));
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>The ID of the account's own library of this name, or null.</summary>
    public Task<string?> FindLibraryAsync(string name) => FindLibraryAsync("mine", name);

    /// <summary>The ID of a library of this name that someone shared with the account, or null.</summary>
    public Task<string?> FindSharedLibraryAsync(string name) => FindLibraryAsync("shared", name);

    private async Task<string?> FindLibraryAsync(string type, string name) =>
        (await SendAsync(HttpMethod.Get, "api2/repos/?type=" + type))!.AsArray().Where(library => Text(library, "name") == name).Select(library => Text(library, "id")).FirstOrDefault();

    /// <summary>How many changes a library's history lists, up to a hundred.</summary>
    public async Task<int> CountChangesAsync(string library) =>
        (await SendAsync(HttpMethod.Get, $"api/v2.1/repos/{library}/history/?page=1&per_page=100"))!["data"]!.AsArray().Count;

    /// <summary>The computer named with the newest change in a library's history.</summary>
    public async Task<string> GetLastDeviceAsync(string library)
    {
        JsonNode? history = await SendAsync(HttpMethod.Get, $"api/v2.1/repos/{library}/history/?page=1&per_page=1");
        return Text(history!["data"]![0], "device_name");
    }

    /// <summary>The names of the computers that signed in to this account.</summary>
    public async Task<IReadOnlyList<string>> GetDeviceNamesAsync()
    {
        JsonNode? devices = await SendAsync(HttpMethod.Get, "api2/devices/");
        return [.. devices!.AsArray().Select(device => Text(device, "device_name"))];
    }

    /// <summary>Removes people an interrupted run left behind.</summary>
    private async Task RemoveLeftoverPeopleAsync()
    {
        JsonNode? answer = await SendAsync(HttpMethod.Get, "api/v2.1/admin/users/?per_page=100");

        foreach (string person in answer!["data"]!.AsArray().Select(person => Text(person, "email")).Where(person => person != User))
        {
            await RemovePersonAsync(person);
        }
    }

    private Task RemovePersonAsync(string email) =>
        SendAsync(HttpMethod.Delete, $"api/v2.1/admin/users/{Uri.EscapeDataString(email)}/");

    private static async Task<TestServer> SignInAsync(Uri address, string user, string password, TestServer? maker)
    {
        TestServer server = new(address, user, password, maker);
        JsonNode? answer = await server.SendAsync(HttpMethod.Post, "api2/auth-token/", Form(("username", user), ("password", password)));
        server.Token = Text(answer, "token");
        server._client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Token", server.Token);
        return server;
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, HttpContent? content = null)
    {
        using HttpRequestMessage request = new(method, path) { Content = content };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using HttpResponseMessage response = await _client.SendAsync(request);

        if (!response.IsSuccessStatusCode)
        {
            string body = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException($"{method} {path} answered {(int)response.StatusCode}: {body[..Math.Min(body.Length, 300)]}", null, response.StatusCode);
        }

        return response.Content.Headers.ContentLength == 0 ? null : await response.Content.ReadFromJsonAsync<JsonNode>();
    }

    private static FormUrlEncodedContent Form(params (string Name, string Value)[] fields) =>
        new(fields.Select(field => KeyValuePair.Create(field.Name, field.Value)));

    private static string Text(JsonNode? node, string name) =>
        node?[name]?.GetValue<string>() ?? throw new InvalidOperationException($"The server's answer has no {name}: {node}");

    private static string Variable(string name) =>
        Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"{name} is not set. Start these tests with npm run test:live.");
}

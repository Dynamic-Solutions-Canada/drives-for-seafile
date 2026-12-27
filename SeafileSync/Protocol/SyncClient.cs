using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using SeafileSync.Http;
using SeafileSync.Objects;

namespace SeafileSync.Protocol;

/// <summary>
/// Reads and changes one library through the server's sync interface, the one its own desktop programs use. See
/// docs/protocol.md for the requests.
/// </summary>
public sealed class SyncClient(SeafileHttp http, string libraryId, ILibraryToken token)
{
    /// <summary>
    /// How many folder records to ask for at once. The server stops after about 1 MB whatever is asked, so this
    /// only bounds the size of the question.
    /// </summary>
    private const int LargestObjectRequest = 2000;

    /// <summary>How often to try a save that the server was too crowded for.</summary>
    private const int MostSaveAttempts = 4;

    /// <summary>How large a bundle of folder and file records to send may grow, in bytes, before another is started.</summary>
    private const int LargestSentBundle = 1024 * 1024;

    public string LibraryId => libraryId;

    private ILibraryToken Token => token;

    /// <summary>
    /// Asks which commit each of several libraries is at. One request covers them all, so checking for changes
    /// costs the same however many libraries there are.
    /// </summary>
    /// <returns>Commit IDs by library ID. A library that was deleted is missing.</returns>
    public static async Task<IReadOnlyDictionary<string, string>> GetHeadsAsync(
        SeafileHttp http,
        IReadOnlyCollection<string> libraryIds,
        CancellationToken cancellation = default)
    {
        if (libraryIds.Count == 0)
        {
            return new Dictionary<string, string>();
        }

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(http.Server, "seafhttp/repo/head-commits-multi/"))
        {
            Content = JsonContent.Create([.. libraryIds], ObjectJson.Default.StringArray),
        };

        return await http.SendForJsonAsync(request, ObjectJson.Default.DictionaryStringString, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks which files are locked in several libraries, with one request. Only the Professional edition has locks; the
    /// others answer that there is no such thing, which is reported as <see cref="SeafileError.NotFound"/>.
    /// </summary>
    /// <remarks>
    /// The server could also be asked for only what is new since its last answer. That goes by whole seconds: of two files
    /// locked in the same second, it may never tell of the second one. So this asks for everything.
    /// </remarks>
    /// <param name="http">The server.</param>
    /// <param name="libraries">The libraries.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <returns>The locks by library. A library without any is left out, and so is one the account may no longer read.</returns>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<FileLock>>> GetLocksAsync(
        SeafileHttp http,
        IReadOnlyCollection<SyncClient> libraries,
        CancellationToken cancellation = default)
    {
        LocksJson[] answer = await AskRulesAsync(http, "locked-files", libraries, RulesJson.Default.LocksJsonArray, cancellation).ConfigureAwait(false);
        return answer.Where(library => library.RepoId is not null).ToDictionary(library => library.RepoId!, LocksIn);

        static IReadOnlyList<FileLock> LocksIn(LocksJson library) =>
            [.. (library.LockedFiles ?? []).Where(file => file.Path is not null).Select(file => new FileLock(file.Path!.Trim('/'), file.ByMe != 0))];
    }

    /// <summary>Asks which folders in several libraries have rights of their own. The same as for locks applies.</summary>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<FolderRight>>> GetFolderRightsAsync(
        SeafileHttp http,
        IReadOnlyCollection<SyncClient> libraries,
        CancellationToken cancellation = default)
    {
        FolderRightsJson[] answer = await AskRulesAsync(http, "folder-perm", libraries, RulesJson.Default.FolderRightsJsonArray, cancellation).ConfigureAwait(false);
        return answer.Where(library => library.RepoId is not null).ToDictionary(
            library => library.RepoId!,
            IReadOnlyList<FolderRight> (library) => [.. RightsIn(library.UserPerms, isPersonal: true), .. RightsIn(library.GroupPerms, isPersonal: false)]);

        static IEnumerable<FolderRight> RightsIn(FolderRightJson[]? rights, bool isPersonal) => (rights ?? [])
            .Where(right => right.Path is not null)
            .Select(right => new FolderRight(right.Path!.Trim('/'), right.Permission is "rw" or "admin", isPersonal)
            {
                IsWebsiteOnly = right.Permission is not ("rw" or "admin" or "r"),
            });
    }

    /// <summary>
    /// Asks one question about several libraries. A library that the account can no longer open is left out, so that it
    /// does not hide the answers about the others.
    /// </summary>
    private static async Task<TAnswer[]> AskRulesAsync<TAnswer>(
        SeafileHttp http,
        string path,
        IReadOnlyCollection<SyncClient> libraries,
        JsonTypeInfo<TAnswer[]> type,
        CancellationToken cancellation)
    {
        List<RulesQuestionJson> question = [];

        foreach (SyncClient client in libraries)
        {
            try
            {
                question.Add(new RulesQuestionJson(client.LibraryId, await client.Token.GetAsync(cancellation).ConfigureAwait(false), Ts: 0));
            }
            catch (SeafileException e) when (!e.IsTemporary && e.Error != SeafileError.SignInRejected)
            {
                // Its own round finds out and says why.
            }
        }

        if (question.Count == 0)
        {
            return [];
        }

        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(http.Server, "seafhttp/repo/" + path))
        {
            Content = JsonContent.Create([.. question], RulesJson.Default.RulesQuestionJsonArray),
        };

        return await http.SendForJsonAsync(request, type, cancellation).ConfigureAwait(false);
    }

    /// <summary>
    /// Locks a file for this account, so that nobody else can change it. Locking it again does no harm: a lock that is
    /// still there stays as it is, and one that ran out is made anew.
    /// </summary>
    /// <param name="path">The file in the library, with forward slashes.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <exception cref="SeafileException"><see cref="SeafileError.FileLocked"/> when somebody else has locked it.</exception>
    public Task LockAsync(string path, CancellationToken cancellation = default) => SetLockAsync("lock-file", path, cancellation);

    /// <summary>Gives a file free that this account locked. Fine when it is not locked.</summary>
    /// <inheritdoc cref="LockAsync"/>
    public Task UnlockAsync(string path, CancellationToken cancellation = default) => SetLockAsync("unlock-file", path, cancellation);

    private Task SetLockAsync(string operation, string path, CancellationToken cancellation) =>
        SendForBytesAsync(() => new HttpRequestMessage(HttpMethod.Put, AddressOf($"{operation}?p={Uri.EscapeDataString("/" + path)}")), cancellation);

    /// <summary>
    /// Tells the server this computer is syncing the library, which lists it under the account's linked devices, and
    /// checks that the account may still read it.
    /// </summary>
    /// <exception cref="SeafileException">The account may no longer read the library, or it is gone.</exception>
    public Task AnnounceAsync(Web.Device device, CancellationToken cancellation = default) =>
        CheckPermissionAsync("download", device, cancellation);

    /// <summary>Checks that the account may change the library.</summary>
    /// <exception cref="SeafileException">It may not, or the library is gone.</exception>
    public Task CheckMayChangeAsync(Web.Device device, CancellationToken cancellation = default) =>
        CheckPermissionAsync("upload", device, cancellation);

    private async Task CheckPermissionAsync(string operation, Web.Device device, CancellationToken cancellation)
    {
        string query = "permission-check/?op=" + operation
            + "&client_id=" + Uri.EscapeDataString(device.Id)
            + "&client_name=" + Uri.EscapeDataString(device.Name)
            + "&client_ver=" + Uri.EscapeDataString(device.AppVersion);

        await GetBytesAsync(query, cancellation).ConfigureAwait(false);
    }

    /// <summary>Asks for the token with which the server sends messages about this library. It lasts for some days.</summary>
    /// <exception cref="SeafileException">The account may not read the library, or the server sends no messages.</exception>
    internal async Task<string> GetMessageTokenAsync(CancellationToken cancellation = default)
    {
        byte[] body = await GetBytesAsync("jwt-token", cancellation).ConfigureAwait(false);

        return SeafileHttp.ParseJson(body, MessagesJson.Default.MessageTokenJson).JwtToken is { Length: > 0 } messageToken
            ? messageToken
            : throw new SeafileException(SeafileError.UnexpectedAnswer, "The server gave no token for its messages.");
    }

    /// <summary>Asks which commit the library is at now.</summary>
    public async Task<string> GetHeadAsync(CancellationToken cancellation = default)
    {
        byte[] body = await GetBytesAsync("commit/HEAD", cancellation).ConfigureAwait(false);
        HeadJson head = SeafileHttp.ParseJson(body, ObjectJson.Default.HeadJson);

        if (head.IsCorrupted != 0)
        {
            throw new SeafileException(SeafileError.LibraryCorrupted, "The server reports the library as damaged.");
        }

        return ObjectId.IsValid(head.HeadCommitId)
            ? head.HeadCommitId!
            : throw new SeafileException(SeafileError.UnexpectedAnswer, "The server did not say which state the library is in.");
    }

    public async Task<Commit> GetCommitAsync(string commitId, CancellationToken cancellation = default)
    {
        byte[] body = await GetBytesAsync("commit/" + commitId, cancellation).ConfigureAwait(false);
        return Commit.Parse(body);
    }

    /// <summary>
    /// Fetches folder and file records. The server answers with as many as fit in one bundle, so this keeps asking
    /// until it has them all.
    /// </summary>
    /// <param name="ids">The records wanted. Repeats and <see cref="ObjectId.Empty"/> are ignored.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <returns>Each record's contents by ID, already checked against it.</returns>
    public async Task<Dictionary<string, byte[]>> GetObjectsAsync(IEnumerable<string> ids, CancellationToken cancellation = default)
    {
        HashSet<string> missing = [.. ids];
        missing.Remove(ObjectId.Empty);
        Dictionary<string, byte[]> found = new(missing.Count);

        while (missing.Count > 0)
        {
            string[] wanted = [.. missing.Take(LargestObjectRequest)];
            byte[] pack = await SendForBytesAsync(
                () => new HttpRequestMessage(HttpMethod.Post, AddressOf("pack-fs/"))
                {
                    Content = JsonContent.Create(wanted, ObjectJson.Default.StringArray),
                },
                cancellation).ConfigureAwait(false);

            int before = missing.Count;

            foreach ((string id, byte[] contents) in ObjectPack.Read(pack))
            {
                if (missing.Remove(id))
                {
                    found.Add(id, contents);
                }
            }

            if (missing.Count == before)
            {
                throw new SeafileException(SeafileError.UnexpectedAnswer, "The server did not send the folders it was asked for.");
            }
        }

        return found;
    }

    public async Task<FileObject> GetFileAsync(string fileId, CancellationToken cancellation = default)
    {
        if (fileId == ObjectId.Empty)
        {
            return FileObject.EmptyFile;
        }

        Dictionary<string, byte[]> objects = await GetObjectsAsync([fileId], cancellation).ConfigureAwait(false);
        return FileObject.Parse(objects[fileId]);
    }

    /// <summary>
    /// Asks how long each of a file's blocks is. Blocks differ in length, so this is how to find the one that holds
    /// a given position.
    /// </summary>
    public async Task<long[]> GetBlockSizesAsync(string fileId, CancellationToken cancellation = default)
    {
        byte[] body = await GetBytesAsync("block-map/" + fileId, cancellation).ConfigureAwait(false);
        return SeafileHttp.ParseJson(body, ObjectJson.Default.Int64Array);
    }

    /// <summary>Downloads one block and checks it against its ID.</summary>
    public async Task<byte[]> GetBlockAsync(string blockId, CancellationToken cancellation = default)
    {
        byte[] block = await GetBytesAsync("block/" + blockId, cancellation).ConfigureAwait(false);

        return ObjectId.For(block) == blockId
            ? block
            : throw new SeafileException(SeafileError.UnexpectedAnswer, "Part of a file does not match its checksum.");
    }

    /// <summary>Checks that the library's owner has room for this much more.</summary>
    /// <exception cref="SeafileException"><see cref="SeafileError.QuotaExceeded"/> when there is not.</exception>
    public Task CheckSpaceAsync(long bytes, CancellationToken cancellation = default) =>
        GetBytesAsync("quota-check/?delta=" + bytes.ToString(CultureInfo.InvariantCulture), cancellation);

    /// <summary>Asks which of these blocks the server does not have yet, so that only those are sent.</summary>
    public Task<IReadOnlySet<string>> FindMissingBlocksAsync(IEnumerable<string> ids, CancellationToken cancellation = default) =>
        FindMissingAsync("check-blocks/", ids, cancellation);

    /// <summary>Asks which of these folder and file records the server does not have yet.</summary>
    public Task<IReadOnlySet<string>> FindMissingObjectsAsync(IEnumerable<string> ids, CancellationToken cancellation = default) =>
        FindMissingAsync("check-fs/", ids, cancellation);

    public Task SendBlockAsync(string id, ReadOnlyMemory<byte> contents, CancellationToken cancellation = default) =>
        SendForBytesAsync(() => new HttpRequestMessage(HttpMethod.Put, AddressOf("block/" + id)) { Content = Binary(new ReadOnlyMemoryContent(contents)) }, cancellation);

    /// <summary>Sends folder and file records. The server checks none of them, so they must be right.</summary>
    public async Task SendObjectsAsync(IEnumerable<KeyValuePair<string, byte[]>> objects, CancellationToken cancellation = default)
    {
        using MemoryStream bundle = new();

        foreach ((string id, byte[] contents) in objects)
        {
            ObjectPack.Append(bundle, id, contents);

            if (bundle.Length >= LargestSentBundle)
            {
                await SendBundleAsync(bundle, cancellation).ConfigureAwait(false);
            }
        }

        if (bundle.Length > 0)
        {
            await SendBundleAsync(bundle, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Makes a commit the library's present state. Everything it refers to must have been sent before. When the
    /// library moved on since the commit's parent, the server merges the two itself and keeps both versions of a file
    /// that changed in both.
    /// </summary>
    /// <returns>The state the library is in now, which is the commit itself or the merged one.</returns>
    public async Task<string> SaveAsync(Commit commit, CancellationToken cancellation = default)
    {
        await SendForBytesAsync(
            () => new HttpRequestMessage(HttpMethod.Put, AddressOf("commit/" + commit.Id)) { Content = Binary(new ByteArrayContent(commit.Contents)) },
            cancellation).ConfigureAwait(false);
        await SetHeadAsync(commit.Id, cancellation).ConfigureAwait(false);
        string head = await GetHeadAsync(cancellation).ConfigureAwait(false);

        // Something between here and the server can still give the answer from before. Following that would undo here what
        // was just saved.
        return head == commit.ParentId ? commit.Id : head;
    }

    /// <summary>
    /// Makes a commit the present state. When several computers save in the same instant, the server gives up on some
    /// of them with a fault and saves nothing of theirs, so those try again after a short wait of random length.
    /// </summary>
    private async Task SetHeadAsync(string commitId, CancellationToken cancellation)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await SendForBytesAsync(() => new HttpRequestMessage(HttpMethod.Put, AddressOf("commit/HEAD/?head=" + commitId)), cancellation).ConfigureAwait(false);
                return;
            }
            catch (SeafileException e) when (e.Error == SeafileError.ServerFault && attempt < MostSaveAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(200, 700) * attempt), cancellation).ConfigureAwait(false);
            }
        }
    }

    private async Task SendBundleAsync(MemoryStream bundle, CancellationToken cancellation)
    {
        byte[] body = bundle.ToArray();
        bundle.SetLength(0);
        await SendForBytesAsync(() => new HttpRequestMessage(HttpMethod.Post, AddressOf("recv-fs/")) { Content = Binary(new ByteArrayContent(body)) }, cancellation).ConfigureAwait(false);
    }

    private async Task<IReadOnlySet<string>> FindMissingAsync(string path, IEnumerable<string> ids, CancellationToken cancellation)
    {
        HashSet<string> missing = [];

        foreach (string[] some in ids.Where(id => id != ObjectId.Empty).Distinct().Chunk(LargestObjectRequest))
        {
            byte[] answer = await SendForBytesAsync(
                () => new HttpRequestMessage(HttpMethod.Post, AddressOf(path)) { Content = JsonContent.Create(some, ObjectJson.Default.StringArray) },
                cancellation).ConfigureAwait(false);
            missing.UnionWith(SeafileHttp.ParseJson(answer, ObjectJson.Default.StringArray));
        }

        return missing;
    }

    private Task<byte[]> GetBytesAsync(string path, CancellationToken cancellation) =>
        SendForBytesAsync(() => new HttpRequestMessage(HttpMethod.Get, AddressOf(path)), cancellation);

    /// <summary>
    /// Sends a request with the library's token. The server answers "not allowed" both for a token it has ended and
    /// for an account that lost access, so the first refusal is retried once with a new token, which tells them apart.
    /// </summary>
    /// <param name="create">Makes the request. Called again for the second attempt, because a request is sent only once.</param>
    /// <param name="cancellation">Stops the request.</param>
    private async Task<byte[]> SendForBytesAsync(Func<HttpRequestMessage> create, CancellationToken cancellation)
    {
        string current = await Token.GetAsync(cancellation).ConfigureAwait(false);

        try
        {
            return await SendOnceAsync(create, current, cancellation).ConfigureAwait(false);
        }
        catch (SeafileException e) when (e.Error == SeafileError.PermissionDenied)
        {
            string renewed = await Token.RenewAsync(current, cancellation).ConfigureAwait(false);
            return await SendOnceAsync(create, renewed, cancellation).ConfigureAwait(false);
        }
    }

    private async Task<byte[]> SendOnceAsync(
        Func<HttpRequestMessage> create,
        string libraryToken,
        CancellationToken cancellation)
    {
        using HttpRequestMessage request = create();
        request.Headers.Add("Seafile-Repo-Token", libraryToken);
        return await http.SendForBytesAsync(request, cancellation).ConfigureAwait(false);
    }

    /// <summary>Says what is being sent. Some firewalls refuse a request that does not.</summary>
    private static HttpContent Binary(HttpContent content)
    {
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return content;
    }

    private Uri AddressOf(string path) => new(http.Server, $"seafhttp/repo/{libraryId}/{path}");
}

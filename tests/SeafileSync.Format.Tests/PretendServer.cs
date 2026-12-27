using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SeafileSync.Http;
using SeafileSync.Objects;
using SeafileSync.Protocol;

namespace SeafileSync.Tests;

/// <summary>
/// A Seafile server with one library in memory, quick enough for thousands of rounds. It refuses a saved state in which
/// anything is missing or out of order, which a real server accepts and then serves to everyone.
/// </summary>
internal sealed class PretendServer : HttpMessageHandler
{
    public const string LibraryId = "11111111-2222-3333-4444-555555555555";

    private readonly Dictionary<string, byte[]> _records = [];
    private readonly Dictionary<string, byte[]> _blocks = [];
    private readonly Dictionary<string, JsonObject> _commits = [];

    /// <summary>Names that somebody else gave to two things, with other capital letters.</summary>
    private readonly HashSet<string> _alike = [];

    /// <summary>What the record of a file says that it is.</summary>
    private const int FileType = 1;

    private string _head = new('1', 40);

    /// <summary>
    /// Held while the library is changed or something is answered. Like a real server, it loses nothing when two do so at the
    /// same time.
    /// </summary>
    private readonly Lock _changing = new();

    private long _clock = 1_600_000_000;

    public PretendServer()
    {
        _commits[_head] = new JsonObject { ["commit_id"] = _head, ["root_id"] = ObjectId.Empty, ["repo_name"] = "Pretend", ["ctime"] = 1, ["parent_id"] = null };
    }

    /// <summary>The ID of the present state.</summary>
    public string Head => _head;

    /// <summary>When the present state says it was made, in seconds since 1970 (UTC).</summary>
    public long HeadTime => _commits[_head]["ctime"]!.GetValue<long>();

    /// <summary>How many states were saved by the app.</summary>
    public int Saves { get; private set; }

    /// <summary>What the last saved state says about itself.</summary>
    public string LastDescription => _commits[_head]["description"]?.GetValue<string>() ?? string.Empty;

    /// <summary>The bytes of file contents the app sent.</summary>
    public long BytesReceived { get; private set; }

    /// <summary>Runs just before the app's next save is accepted, as when someone else is quicker.</summary>
    public Action? BeforeNextSave { get; set; }

    /// <summary>Runs when the next part of a file arrives, so in the middle of a round.</summary>
    public Action? BeforeNextBlock { get; set; }

    /// <summary>Refuses the next save with this status, for a reason of the server's own.</summary>
    public HttpStatusCode? RefuseNextSave { get; set; }

    /// <summary>Every state the library had since the app's first save.</summary>
    public List<SortedDictionary<string, string?>> History { get; } = [];

    /// <summary>The files somebody else has locked. As on the real server, locks stop only changes to the contents.</summary>
    public HashSet<string> Locked { get; } = [];

    /// <summary>The files this account has locked.</summary>
    public HashSet<string> LockedByMe { get; } = [];

    /// <summary>Every lock and unlock the app asked for that worked, in order.</summary>
    public List<string> LockRequests { get; } = [];

    /// <summary>The folders the account may only read.</summary>
    public HashSet<string> ReadOnly { get; } = [];

    /// <summary>
    /// How long the parts are into which others cut their files, in bytes. Every Seafile program does that its own way, so
    /// the same contents can have several IDs. Null when they cut like this app.
    /// </summary>
    public int? OthersCutAt { get; set; }

    /// <summary>Whether it says where a file is cut.</summary>
    public bool TellsCuts { get; set; } = true;

    public bool IsOffline { get; set; }

    /// <summary>Whether parts of files arrive with other contents than they have.</summary>
    public bool DamagesBlocks { get; set; }

    /// <summary>How many parts of files were asked for and given.</summary>
    public int BlocksGiven => _blocksGiven;

    private int _blocksGiven;

    /// <summary>Runs before each request is looked at.</summary>
    public Action? BeforeRequest { get; set; }

    /// <summary>
    /// Runs before a request for the contents of a file, in place of <see cref="BeforeRequest"/> when there is one. That is for
    /// its record, for where it is cut and for its parts. For an ordinary folder those are made beside a round, so that both
    /// run at the same time.
    /// </summary>
    public Action? BeforeContents { get; set; }

    /// <summary>
    /// Whether answers take a moment, as real ones do. Requests that are made side by side then overlap. Without it, each
    /// is answered before the next is made, so that a test can count them.
    /// </summary>
    public bool TakesTime { get; set; }

    /// <summary>
    /// Whether requests that arrive side by side are answered one after another, for tests that do something in between.
    /// </summary>
    public bool IsOrderly { get; init; }

    /// <summary>The most requests that waited for an answer at one time, while <see cref="TakesTime"/> is on.</summary>
    public int MostAtOnce { get; private set; }

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private int _open;

    /// <summary>The time, in seconds since 1970 (UTC).</summary>
    public Func<long>? Now { get; set; }

    /// <summary>Accepts the next save but loses the connection before saying so.</summary>
    public bool LoseNextAnswer { get; set; }

    /// <summary>Whether the first answer after the next save names the state from before it, as an answer that was kept does.</summary>
    public bool NamesOldHeadOnce { get; set; }

    private string? _oldHead;

    /// <summary>
    /// The folder in the library that a test is about. Everything a test sees or changes here is in it, and has a path
    /// relative to it. Empty for the whole library.
    /// </summary>
    public string Place { get; init; } = string.Empty;

    /// <summary>Every file by path, and every folder with null.</summary>
    public SortedDictionary<string, string?> Contents => Place.Length == 0
        ? AllContents
        : new(AllContents.Where(item => IsInPlace(item.Key)).ToDictionary(item => item.Key[(Place.Length + 1)..], item => item.Value), StringComparer.Ordinal);

    /// <summary>The same for what is outside <see cref="Place"/>.</summary>
    public IReadOnlyList<string> ShownOutside => [.. AllContents.Where(item => !IsInPlace(item.Key)).Select(item => $"{item.Key} = {item.Value ?? "folder"}")];

    private SortedDictionary<string, string?> AllContents => ContentsOf(_head);

    /// <summary>The path in the library of something in <see cref="Place"/>.</summary>
    public string InLibrary(string path) => Place.Length == 0 ? path : $"{Place}/{path}";

    private bool IsInPlace(string path) => path.StartsWith(Place + "/", StringComparison.Ordinal);

    /// <summary>
    /// How many bytes the account has left. A real server refuses files that are too big, and once nothing is left every
    /// save, even one that only deletes.
    /// </summary>
    public long SpaceLeft { get; set; } = long.MaxValue;

    /// <summary>When each file was last changed, by path.</summary>
    public IReadOnlyDictionary<string, long> FileDates => Contents
        .Where(item => item.Value is not null)
        .ToDictionary(item => item.Key, item => FolderDates()[InLibrary(item.Key)].Modified);

    /// <summary>Everything there is, in the form <see cref="PretendFolder.Shown"/> has.</summary>
    public IReadOnlyList<string> Shown => [.. Contents.Select(item => $"{item.Key} = {item.Value ?? "folder"}")];

    public SyncClient Connect() => new(
        new SeafileHttp(new Uri("https://seafile.test/"), new ProductInfoHeaderValue("Test", "1.0"), this),
        LibraryId,
        new LibraryToken(_ => Task.FromResult("token")));

    /// <summary>Does several things with the library while no request comes in between.</summary>
    public void DoAtOnce(Action action)
    {
        using Lock.Scope alone = _changing.EnterScope();
        action();
    }

    /// <summary>Changes the library the way someone else would.</summary>
    public void Edit(Action<SortedDictionary<string, string?>> change)
    {
        using Lock.Scope alone = _changing.EnterScope();
        SortedDictionary<string, string?> all = Contents;
        change(all);

        if (Place.Length > 0)
        {
            all = new(
                AllContents.Where(item => !IsInPlace(item.Key)).Concat(all.Select(item => KeyValuePair.Create(InLibrary(item.Key), item.Value))).ToDictionary(),
                StringComparer.Ordinal);
            all.TryAdd(Place, null);
        }

        EditLibrary(all);
    }

    /// <summary>Changes something outside <see cref="Place"/> the way someone else would.</summary>
    public void EditOutside(Action<SortedDictionary<string, string?>> change)
    {
        using Lock.Scope alone = _changing.EnterScope();
        SortedDictionary<string, string?> all = AllContents;
        change(all);
        EditLibrary(all);
    }

    private void EditLibrary(SortedDictionary<string, string?> all)
    {
        AddFoldersAround(all);
        _alike.UnionWith(all.Keys.GroupBy(path => path.ToUpperInvariant()).Where(group => group.Count() > 1).Select(group => group.Key[(group.Key.LastIndexOf('/') + 1)..]));
        Commit(all, FolderDates(), second: null);
    }

    /// <summary>Changes only the date of a file, the way someone else would.</summary>
    public void SetDate(string path, long modified)
    {
        using Lock.Scope alone = _changing.EnterScope();
        Dictionary<string, (string Id, long Modified)> dates = FolderDates();
        dates[InLibrary(path)] = (dates[InLibrary(path)].Id, modified);

        // The folders around it change with it.
        Commit(AllContents, dates, second: null);
    }

    /// <summary>Deletes a folder with everything in it.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="backAs">Its name when it comes back. The same one if null.</param>
    /// <returns>Brings it back exactly as it was, dates included, as the website does.</returns>
    public Action TakeAway(string folder, string? backAs = null)
    {
        using Lock.Scope alone = _changing.EnterScope();
        (folder, backAs) = (InLibrary(folder), InLibrary(backAs ?? folder));
        (string Path, string? Contents, (string Id, long Modified) Date)[] taken = [.. AllContents
            .Where(item => item.Key == folder || item.Key.StartsWith(folder + "/", StringComparison.Ordinal))
            .Select(item => (item.Key, item.Value, FolderDates()[item.Key]))];
        EditOutside(all => Array.ForEach(taken, item => all.Remove(item.Path)));

        return () =>
        {
            using Lock.Scope alone = _changing.EnterScope();
            SortedDictionary<string, string?> all = AllContents;
            Dictionary<string, (string Id, long Modified)> dates = FolderDates();

            foreach ((string path, string? contents, (string Id, long Modified) date) in taken)
            {
                string back = backAs + path[folder.Length..];
                (all[back], dates[back]) = (contents, date);
            }

            Commit(all, dates, second: null);
        };
    }

    /// <summary>Makes a backup.</summary>
    /// <returns>Puts the server back to how it is now. It then knows nothing of what was saved since.</returns>
    public Action BackUp()
    {
        string head = _head;
        string[] commits = [.. _commits.Keys];
        string[] records = [.. _records.Keys];
        string[] blocks = [.. _blocks.Keys];

        return () =>
        {
            _head = head;
            Keep(_commits, commits);
            Keep(_records, records);
            Keep(_blocks, blocks);
        };

        static void Keep<T>(Dictionary<string, T> all, IEnumerable<string> known)
        {
            foreach (string id in all.Keys.Except(known).ToArray())
            {
                all.Remove(id);
            }
        }
    }

    /// <summary>Makes a backup of nothing but which state is the present one. All the others stay on the server.</summary>
    /// <returns>Puts it back.</returns>
    public Action BackUpHead()
    {
        string head = _head;
        return () => _head = head;
    }

    /// <summary>Makes a backup of the states only. What they consist of stays.</summary>
    /// <returns>Puts it back.</returns>
    public Action BackUpStates()
    {
        string head = _head;
        string[] commits = [.. _commits.Keys];
        return () =>
        {
            _head = head;

            foreach (string id in _commits.Keys.Except(commits).ToArray())
            {
                _commits.Remove(id);
            }
        };
    }

    /// <summary>Clears out every state but the present one, as servers do that keep no history.</summary>
    public void ForgetOldStates()
    {
        foreach (string id in _commits.Keys.Where(id => id != _head).ToArray())
        {
            _commits.Remove(id);
        }
    }

    /// <summary>Throws away the records of folders that the present state does not need, as the server's clean-up does.</summary>
    public void ForgetUnusedRecords()
    {
        ForgetOldStates();
        string root = RootOf(_head);
        HashSet<string> used = [root, .. FolderIds(root), .. FileIds(root)];

        foreach (string id in _records.Keys.Where(id => !used.Contains(id)).ToArray())
        {
            _records.Remove(id);
        }
    }

    private IEnumerable<string> FolderIds(string folderId) => folderId == ObjectId.Empty
        ? []
        : FolderObject.Parse(_records[folderId]).Entries.Where(entry => entry.IsFolder).SelectMany(entry => FolderIds(entry.Id).Prepend(entry.Id));

    /// <summary>Throws away file contents that no state needs, as the server's clean-up does.</summary>
    public void ForgetUnusedBlocks()
    {
        HashSet<string> used = [.. FileIds(RootOf(_head)).SelectMany(id => FileObject.Parse(_records[id]).BlockIds)];

        foreach (string id in _blocks.Keys.Where(id => !used.Contains(id)).ToArray())
        {
            _blocks.Remove(id);
        }
    }

    private IEnumerable<string> FileIds(string folderId) => folderId == ObjectId.Empty
        ? []
        : FolderObject.Parse(_records[folderId]).Entries.Where(entry => entry.Id != ObjectId.Empty).SelectMany(entry => entry.IsFolder ? FileIds(entry.Id) : [entry.Id]);

    /// <summary>Makes this the present state.</summary>
    /// <param name="all">Everything in it.</param>
    /// <param name="dates">The dates of what did not change.</param>
    /// <param name="second">The other state it joins, if it does.</param>
    private void Commit(SortedDictionary<string, string?> all, Dictionary<string, (string Id, long Modified)> dates, string? second)
    {
        string root = Store(string.Empty, all, dates);
        string id = ObjectId.For(Encoding.UTF8.GetBytes(root + _head + second));
        JsonObject commit = _commits[_head].DeepClone().AsObject();
        (commit["commit_id"], commit["root_id"], commit["parent_id"], commit["second_parent_id"]) = (id, root, _head, second);
        commit["ctime"] = Now?.Invoke() ?? commit["ctime"]!.GetValue<long>() + 1;
        _commits[id] = commit;
        _head = id;
    }

    /// <summary>
    /// Joins a save with what others saved meanwhile. Files that both changed are both kept, and a change counts for more
    /// than a deletion, as on the real server.
    /// </summary>
    private void Merge(string saved)
    {
        SortedDictionary<string, string?> theirs = AllContents;
        SortedDictionary<string, string?> before = ContentsOf(_commits[saved]["parent_id"]!.GetValue<string>());
        SortedDictionary<string, string?> ours = ContentsOf(saved);
        SortedDictionary<string, string?> merged = new(StringComparer.Ordinal);

        foreach (string path in before.Keys.Union(theirs.Keys).Union(ours.Keys))
        {
            (string? Contents, bool IsThere) old = (before.GetValueOrDefault(path), before.ContainsKey(path));
            (string? Contents, bool IsThere) there = (theirs.GetValueOrDefault(path), theirs.ContainsKey(path));
            (string? Contents, bool IsThere) here = (ours.GetValueOrDefault(path), ours.ContainsKey(path));
            bool isOurs = there == old || (here != old && !there.IsThere);
            (string? Contents, bool IsThere) result = isOurs ? here : there;

            if (here != old && there != old && here != there && here is { IsThere: true, Contents: not null } && there.IsThere)
            {
                Put($"{path} (SFConflict merge)", here.Contents);
            }

            if (result.IsThere)
            {
                Put(path, result.Contents);
            }
        }

        // Names that differ only in capital letters have a scenario of their own, so none are made here. A file that is
        // in the way of a folder makes room for it, as on the real server.
        void Put(string path, string? contents)
        {
            string[] names = path.Split('/');
            string folder = string.Empty;

            foreach (string name in names[..^1])
            {
                folder = PutFolder(folder + name) + "/";
            }

            string place = folder + names[^1];

            if (contents is null)
            {
                PutFolder(place);
            }
            else
            {
                merged[FindAlike(place) is null ? place : NameBeside(place)] = contents;
            }
        }

        string PutFolder(string place)
        {
            string? there = FindAlike(place);

            if (there is not null && merged[there] is { } file)
            {
                merged.Remove(there);
                merged[NameBeside(there)] = file;
                there = null;
            }

            merged[there ?? place] = null;
            return there ?? place;
        }

        string? FindAlike(string place) => merged.Keys.FirstOrDefault(key => key.Equals(place, StringComparison.OrdinalIgnoreCase));

        // The number is only a start: something can be left from before with that name, in other capitals too.
        string NameBeside(string place) => Enumerable.Range(merged.Count, int.MaxValue - merged.Count)
            .Select(number => $"{place} (SFConflict beside {number})")
            .First(name => FindAlike(name) is null);

        AddFoldersAround(merged);
        Dictionary<string, (string Id, long Modified)> dates = [];
        AddDates(RootOf(saved), string.Empty, dates);
        AddDates(RootOf(_head), string.Empty, dates);
        Commit(merged, dates, saved);
    }

    private SortedDictionary<string, string?> ContentsOf(string commit)
    {
        SortedDictionary<string, string?> all = new(StringComparer.Ordinal);
        Collect(RootOf(commit), string.Empty, all);
        return all;
    }

    /// <summary>The ID that file contents have on the server.</summary>
    public static string IdOf(string contents)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(contents);
        return new FileObject(bytes.Length, bytes.Length == 0 ? [] : [ObjectId.For(bytes)]).Write().Id;
    }

    private static void AddFoldersAround(SortedDictionary<string, string?> all)
    {
        foreach (string path in all.Keys.ToArray())
        {
            for (int slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1))
            {
                all.TryAdd(path[..slash], null);
            }
        }
    }

    /// <summary>The file contents with an ID.</summary>
    public string Read(string fileId) => fileId == ObjectId.Empty
        ? string.Empty
        : Encoding.UTF8.GetString([.. FileObject.Parse(_records[fileId]).BlockIds.SelectMany(block => _blocks[block])]);

    /// <summary>The contents of every file in the folder with an ID.</summary>
    public IEnumerable<string> ReadFolder(string folderId) => folderId.Length == 0 ? [] : FileIds(folderId).Select(Read);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsOrderly)
        {
            await _oneAtATime.WaitAsync(cancellationToken);

            try
            {
                return await AnswerAsync(request, cancellationToken);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }

        if (!TakesTime)
        {
            return await AnswerAsync(request, cancellationToken);
        }

        int open = Interlocked.Increment(ref _open);

        try
        {
            // Not all equally long, so that they do not end in the order they began.
            await Task.Delay(1 + (open % 3), cancellationToken);
            await _oneAtATime.WaitAsync(cancellationToken);

            try
            {
                MostAtOnce = Math.Max(MostAtOnce, open);
                return await AnswerAsync(request, cancellationToken);
            }
            finally
            {
                _oneAtATime.Release();
            }
        }
        finally
        {
            Interlocked.Decrement(ref _open);
        }
    }

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath[("/seafhttp/repo/" + LibraryId + "/").Length..].TrimEnd('/');
        byte[] body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        (BeforeContents is { } before && IsForContents(path, body) ? before : BeforeRequest)?.Invoke();

        if (IsOffline)
        {
            throw new HttpRequestException("The pretend server is off.");
        }

        return Handle(request, path, body);
    }

    /// <summary>Whether a request is one that a download makes.</summary>
    private bool IsForContents(string path, byte[] body)
    {
        if (path != "pack-fs")
        {
            return path.StartsWith("block/", StringComparison.Ordinal) || path.StartsWith("block-map/", StringComparison.Ordinal);
        }

        using Lock.Scope alone = _changing.EnterScope();
        return JsonSerializer.Deserialize<string[]>(body)!.Any(id => _records.TryGetValue(id, out byte[]? record) && JsonNode.Parse(record)!["type"]!.GetValue<int>() == FileType);
    }

    private HttpResponseMessage Handle(HttpRequestMessage request, string path, byte[] body)
    {
        using Lock.Scope alone = _changing.EnterScope();
        bool isPut = request.Method == HttpMethod.Put;

        return path switch
        {
            "commit/HEAD" when isPut => SetHead(request.RequestUri!.Query["?head=".Length..]),
            "commit/HEAD" => Answer($$"""{"head_commit_id": "{{Interlocked.Exchange(ref _oldHead, null) ?? _head}}", "is_corrupted": 0}"""),
            "pack-fs" => Pack(JsonSerializer.Deserialize<string[]>(body)!),
            "recv-fs" => Receive(body),
            "check-fs" => Answer(JsonSerializer.Serialize(JsonSerializer.Deserialize<string[]>(body)!.Where(id => !_records.ContainsKey(id)))),
            "check-blocks" => Answer(JsonSerializer.Serialize(JsonSerializer.Deserialize<string[]>(body)!.Where(id => !_blocks.ContainsKey(id)))),
            "lock-file" or "unlock-file" => SetLock(Uri.UnescapeDataString(request.RequestUri!.Query["?p=".Length..]).TrimStart('/'), path == "lock-file"),
            "quota-check" => long.Parse(request.RequestUri!.Query["?delta=".Length..], CultureInfo.InvariantCulture) > SpaceLeft || SpaceLeft <= 0
                ? new HttpResponseMessage(QuotaReached)
                : Answer(string.Empty),
            _ when path.StartsWith("commit/", StringComparison.Ordinal) && isPut => SaveCommit(path["commit/".Length..], body),
            _ when path.StartsWith("commit/", StringComparison.Ordinal) =>
                _commits.TryGetValue(path["commit/".Length..], out JsonObject? commit) ? Answer(commit.ToJsonString()) : new HttpResponseMessage(HttpStatusCode.NotFound),
            _ when path.StartsWith("block-map/", StringComparison.Ordinal) && TellsCuts =>
                Answer(JsonSerializer.Serialize(FileObject.Parse(_records[path["block-map/".Length..]]).BlockIds.Select(id => _blocks[id].Length))),
            _ when path.StartsWith("block/", StringComparison.Ordinal) && isPut => SaveBlock(path["block/".Length..], body),
            _ when path.StartsWith("block/", StringComparison.Ordinal) => GiveBlock(path["block/".Length..]),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    /// <summary>What the real server does: see docs/protocol.md.</summary>
    private HttpResponseMessage SetLock(string path, bool isLock)
    {
        bool isThere = AllContents.ContainsKey(path);
        path = Place.Length > 0 && IsInPlace(path) ? path[(Place.Length + 1)..] : path;

        if (Locked.Contains(path) || !isThere)
        {
            string reason = Locked.Contains(path) ? "locked by others" : "permission denied";
            return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(reason + "\n") };
        }

        LockRequests.Add($"{(isLock ? "lock" : "unlock")} {path}");
        _ = isLock ? LockedByMe.Add(path) : LockedByMe.Remove(path);
        return Answer(string.Empty);
    }

    private HttpResponseMessage GiveBlock(string id)
    {
        if (!_blocks.TryGetValue(id, out byte[]? block))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        Interlocked.Increment(ref _blocksGiven);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(DamagesBlocks ? [.. block.Select(b => (byte)~b)] : block) };
    }

    private HttpResponseMessage SetHead(string id)
    {
        BeforeNextSave?.Invoke();
        BeforeNextSave = null;
        JsonObject commit = _commits[id];

        if (RefuseNextSave is { } status)
        {
            RefuseNextSave = null;
            return new HttpResponseMessage(status);
        }

        if (SpaceLeft <= 0)
        {
            return new HttpResponseMessage(QuotaReached);
        }

        Verify(commit["root_id"]!.GetValue<string>(), "the top folder");

        if (FindRefusal(commit["root_id"]!.GetValue<string>()) is { } refusal)
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent(refusal + "\n") };
        }

        if (NamesOldHeadOnce)
        {
            (NamesOldHeadOnce, _oldHead) = (false, _head);
        }

        if (commit["parent_id"]!.GetValue<string>() == _head)
        {
            _head = id;
        }
        else
        {
            Merge(id);
        }

        Saves++;
        History.Add(Contents);

        if (LoseNextAnswer)
        {
            LoseNextAnswer = false;
            throw new HttpRequestException("The connection was lost.");
        }

        return Answer(string.Empty);
    }

    /// <summary>What the server says to a new state that changes something it may not. Null when it is fine.</summary>
    private string? FindRefusal(string rootId)
    {
        SortedDictionary<string, string?> before = AllContents;

        // Only what somebody changed in place is refused. Moving something along with the folder around it is fine, and
        // the real server then moves the lock or the right along.
        SortedDictionary<string, string?> after = new(StringComparer.Ordinal);
        Collect(rootId, string.Empty, after);

        bool IsReadOnly(string path) => ReadOnly.Select(InLibrary).Any(folder => path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal));
        string? locked = Locked.Select(InLibrary).FirstOrDefault(path => after.ContainsKey(path) && before.ContainsKey(path) && after[path] != before[path]);
        bool IsMovedAlong(string path) => path.LastIndexOf('/') is > 0 and int slash && !after.ContainsKey(path[..slash]);
        string? changed = before.Keys.Union(after.Keys).Where(path => IsReadOnly(path) && !IsMovedAlong(path)).FirstOrDefault(path =>
            !before.TryGetValue(path, out string? old) || !after.TryGetValue(path, out string? now) || old != now);
        return locked is not null ? $"File {locked} is locked"
            : changed is not null ? $"Update to path /{changed} is not allowed by folder permission settings"
            : null;
    }

    /// <summary>Checks that a folder and everything below it is there and in the order servers rely on.</summary>
    private void Verify(string folderId, string where)
    {
        if (folderId == ObjectId.Empty)
        {
            return;
        }

        Harness.Check(_records.ContainsKey(folderId), $"the record of {where} to have been sent");
        FolderObject folder = FolderObject.Parse(_records[folderId]);
        string[] names = [.. JsonNode.Parse(_records[folderId])!["dirents"]!.AsArray().Select(entry => entry!["name"]!.GetValue<string>())];
        Harness.Same(names.OrderByDescending(Encoding.UTF8.GetBytes, Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b))), names, $"the order of {where}");
        string[] alike = [.. names.GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key.ToUpperInvariant())];
        Harness.Check(alike.All(_alike.Contains), $"different names in {where}, not {string.Join(", ", alike)}");

        foreach (FolderEntry entry in folder.Entries)
        {
            if (entry.IsFolder)
            {
                Verify(entry.Id, $"{where}/{entry.Name}");
            }
            else if (entry.Id != ObjectId.Empty)
            {
                Harness.Check(_records.ContainsKey(entry.Id), $"the record of {where}/{entry.Name} to have been sent");
                FileObject file = FileObject.Parse(_records[entry.Id]);
                Harness.Check(file.BlockIds.All(_blocks.ContainsKey), $"the contents of {where}/{entry.Name} to have been sent");
                Harness.Equal(file.Size, file.BlockIds.Sum(id => (long)_blocks[id].Length), $"the size of {where}/{entry.Name}");
                Harness.Equal(file.Size, entry.Size, $"the size shown for {where}/{entry.Name}");
            }
        }
    }

    private HttpResponseMessage SaveCommit(string id, byte[] body)
    {
        JsonObject commit = JsonNode.Parse(body)!.AsObject();
        Harness.Equal(id, commit["commit_id"]!.GetValue<string>(), "the commit's ID");
        _commits[id] = commit;
        return Answer(string.Empty);
    }

    private HttpResponseMessage SaveBlock(string id, byte[] body)
    {
        Harness.Equal(id, ObjectId.For(body), "the block's ID");
        Action? before = BeforeNextBlock;
        BeforeNextBlock = null;
        before?.Invoke();
        _blocks[id] = body;
        BytesReceived += body.Length;
        return Answer(string.Empty);
    }

    private HttpResponseMessage Receive(byte[] body)
    {
        foreach ((string id, byte[] contents) in ObjectPack.Read(body))
        {
            _records[id] = contents;
        }

        return Answer(string.Empty);
    }

    private HttpResponseMessage Pack(string[] ids)
    {
        if (ids.Any(id => !_records.ContainsKey(id)))
        {
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        }

        using MemoryStream pack = new();

        foreach (string id in ids)
        {
            ObjectPack.Append(pack, id, _records[id]);
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(pack.ToArray()) };
    }

    private void Collect(string folderId, string path, SortedDictionary<string, string?> all)
    {
        if (folderId == ObjectId.Empty)
        {
            return;
        }

        foreach (FolderEntry entry in FolderObject.Parse(_records[folderId]).Entries)
        {
            string entryPath = path.Length == 0 ? entry.Name : $"{path}/{entry.Name}";
            all[entryPath] = entry.IsFolder ? null : Read(entry.Id);

            if (entry.IsFolder)
            {
                Collect(entry.Id, entryPath, all);
            }
        }
    }

    private Dictionary<string, (string Id, long Modified)> FolderDates()
    {
        Dictionary<string, (string, long)> dates = [];
        AddDates(RootOf(_head), string.Empty, dates);
        return dates;
    }

    private void AddDates(string folderId, string path, Dictionary<string, (string Id, long Modified)> dates)
    {
        foreach (FolderEntry entry in folderId == ObjectId.Empty ? [] : FolderObject.Parse(_records[folderId]).Entries)
        {
            string entryPath = path.Length == 0 ? entry.Name : $"{path}/{entry.Name}";
            dates[entryPath] = (entry.Id, entry.Modified);

            if (entry.IsFolder)
            {
                AddDates(entry.Id, entryPath, dates);
            }
        }
    }

    /// <summary>Stores a folder and everything below it, keeping the dates of what did not change or only moved.</summary>
    private string Store(string path, SortedDictionary<string, string?> all, Dictionary<string, (string Id, long Modified)> dates)
    {
        List<FolderEntry> entries = [];
        string start = path.Length == 0 ? string.Empty : path + "/";

        foreach ((string itemPath, string? contents) in all.Where(item => item.Key.StartsWith(start, StringComparison.Ordinal) && item.Key.Length > start.Length && !item.Key[start.Length..].Contains('/')).ToArray())
        {
            string id = contents is null ? Store(itemPath, all, dates) : StoreFile(contents);
            long modified = DateOf(itemPath, id, all, dates) ?? ++_clock;
            entries.Add(new FolderEntry(itemPath[start.Length..], id, contents is null, contents is null ? 0 : Encoding.UTF8.GetByteCount(contents), modified, "other@example.com"));
        }

        (string folderId, byte[] record) = new FolderObject(entries, []).Write();
        _records[folderId] = record;
        return folderId;
    }

    /// <summary>The date an item had where it was before, or null when it is new or changed.</summary>
    private static long? DateOf(string path, string id, SortedDictionary<string, string?> all, Dictionary<string, (string Id, long Modified)> dates)
    {
        if (dates.TryGetValue(path, out (string Id, long Modified) old) && old.Id == id)
        {
            return old.Modified;
        }

        return dates.Where(item => item.Value.Id == id && !all.ContainsKey(item.Key)).Select(item => (long?)item.Value.Modified).FirstOrDefault();
    }

    private string StoreFile(string contents)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(contents);
        List<string> blocks = [];

        foreach (byte[] part in bytes.Chunk(OthersCutAt ?? int.MaxValue))
        {
            string block = ObjectId.For(part);
            _blocks[block] = part;
            blocks.Add(block);
        }

        (string id, byte[] record) = new FileObject(bytes.Length, blocks).Write();
        _records[id] = record;
        return id;
    }

    private string RootOf(string commit) => _commits[commit]["root_id"]!.GetValue<string>();

    private const HttpStatusCode QuotaReached = (HttpStatusCode)443;

    private static HttpResponseMessage Answer(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
}

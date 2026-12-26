using System.Text;
using SeafileSync.Local;
using SeafileSync.Sync;
using SeafileSync.Trees;

namespace SeafileSync.Tests;

/// <summary>
/// Stands in for the folder on Windows, both for the app and for the person using the computer. It is as strict as
/// Windows about what can be made, moved and deleted, and forgets nothing when the app restarts.
/// </summary>
public sealed class PretendFolder : ILocalFolder, IDocumentFolder, ITestFolder
{
    private readonly Item _top = new() { Name = string.Empty, Children = [] };
    private long _clock = 1_700_000_000;

    /// <summary>Paths that behave as if a program had them open.</summary>
    public HashSet<string> InUse { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Paths that can be read but not renamed, as when a program has the file open and lets others read it.</summary>
    public HashSet<string> KeepsName { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names that cannot be shown for some reason of the folder's own.</summary>
    public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files that are there but cannot be read.</summary>
    public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>False once "Windows took the drive away".</summary>
    public bool IsIntact { get; set; } = true;

    /// <summary>Folders whose contents cannot be listed.</summary>
    public HashSet<string> Unlistable { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What programs may do with what the app decided about.</summary>
    public Dictionary<string, ItemAccess> Access { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Makes the app's next change fail as if the app were stopped in the middle of it.</summary>
    public int? StopAfterChanges { get; set; }

    /// <summary>
    /// Whether the person changes things while the app does. What would be the app's mistake otherwise is then refused, as
    /// Windows does.
    /// </summary>
    public bool ChangesAnytime { get; set; }

    /// <summary>Runs before each of the app's changes.</summary>
    public Action? BeforeChange { get; set; }

    /// <summary>Runs once the app read half of the next file it sends.</summary>
    public Action? WhileReading { get; set; }

    /// <summary>Stops the next listing of a folder after this many items, as if the app were stopped.</summary>
    public int? StopListingAfter { get; set; }

    /// <summary>Decides at random whether a change fails because "a program has the file open".</summary>
    public Func<bool> IsBusy { get; set; } = () => false;

    /// <summary>Everything there is, as "path = contents", with the server's ID for contents that are not here.</summary>
    public IReadOnlyList<string> Shown => [.. Walk(_top, string.Empty)
        .Select(found => $"{found.Path} = {(found.Item.Children is not null ? "folder" : found.Item.Contents is null ? found.Item.ContentsId?[..6] ?? "online, with a new date" : Encoding.UTF8.GetString(found.Item.Contents))}")
        .Order(StringComparer.Ordinal)];

    /// <summary>Every file by path. Contents that are not here are null.</summary>
    public IReadOnlyDictionary<string, (string? Contents, string? Id)> Files => Walk(_top, string.Empty)
        .Where(found => found.Item is { Children: null, IsLink: false })
        .ToDictionary(found => found.Path, found => (found.Item.Contents is null ? null : Encoding.UTF8.GetString(found.Item.Contents), found.Item.ContentsId));

    /// <summary>The folders that were never opened, by path, with the server's ID for what is in them.</summary>
    public IReadOnlyDictionary<string, string> Unopened => Walk(_top, string.Empty)
        .Where(found => found.Item is { Children: not null, IsListed: false, FolderId: not null })
        .ToDictionary(found => found.Path, found => found.Item.FolderId!);

    public IReadOnlyList<string> Folders => [.. Walk(_top, string.Empty).Where(found => found.Item.Children is not null).Select(found => found.Path)];

    // What the person does.

    /// <summary>Opens a folder the way Explorer would.</summary>
    public async Task OpenAsync(LibrarySync sync, string path)
    {
        Item folder = Find(path) ?? throw new InvalidOperationException($"There is no '{path}' to open.");

        if (folder.IsListed)
        {
            return;
        }

        bool found = await sync.ListAsync(path.Length == 0 ? SyncedTree.Top : folder.Key!.Value, new Listing(folder, this));
        Harness.Check(found || ChangesAnytime, $"the folder '{path}' to be known");
    }

    /// <summary>Opens every folder there is.</summary>
    public async Task OpenAllAsync(LibrarySync sync, string path = "")
    {
        await OpenAsync(sync, path);

        foreach (Item folder in Find(path)!.Children!.Where(child => child.Children is not null).ToArray())
        {
            await OpenAllAsync(sync, LibraryTree.Join(path, folder.Name));
        }
    }

    /// <summary>Saves a file, making it when it is not there.</summary>
    public void Write(string path, string contents)
    {
        if (Find(path) is { } there)
        {
            Harness.Check(there.Children is null, $"'{path}' to be a file");
            (there.Contents, there.ContentsId, there.Modified) = (Encoding.UTF8.GetBytes(contents), null, ++_clock);
            return;
        }

        FolderFor(path).Children!.Add(new Item { Name = NameOf(path), Contents = Encoding.UTF8.GetBytes(contents), Modified = ++_clock });
    }

    /// <summary>Saves a file the way Word does: as a new file that then takes the old one's name.</summary>
    public void Replace(string path, string contents)
    {
        FolderFor(path).Children!.Remove(Find(path)!);
        Write(path, contents);
    }

    /// <summary>Changes only when a file was last changed.</summary>
    public void SetDate(string path, long modified)
    {
        Item item = Find(path)!;
        item.Modified = modified;

        // Without contents here, it is certain that those did not change.
        (item.HasNewDate, item.ContentsId) = item.Contents is null ? (true, item.ContentsId) : (false, null);
    }

    /// <summary>Downloads a file, as opening it does.</summary>
    public void Download(string path, PretendServerContents server) => Find(path)!.Contents ??= Encoding.UTF8.GetBytes(server(Find(path)!.ContentsId!));

    /// <summary>When a file was last changed.</summary>
    public long DateOf(string path) => Find(path)!.Modified;

    public void MakeFolder(string path) => FolderFor(path).Children!.Add(new Item { Name = NameOf(path), Children = [], IsListed = true, Modified = ++_clock });

    public void MakeLink(string path) => FolderFor(path).Children!.Add(new Item { Name = NameOf(path), IsLink = true, Modified = ++_clock });

    public void Delete(string path) => Harness.Check(FolderFor(path).Children!.Remove(Find(path)!), $"'{path}' to be there to delete");

    public void MoveTo(string from, string to)
    {
        Item item = Find(from)!;
        Harness.Check(Find(to) is null || Find(to) == item, $"nothing at '{to}'");
        FolderFor(from).Children!.Remove(item);
        FolderFor(to).Children!.Add(item);
        item.Name = NameOf(to);
    }

    public long KeyOf(string path) => Find(path)!.Key!.Value;

    /// <summary>Looks an item up, ignoring capital letters.</summary>
    public bool Exists(string path) => Find(path) is not null;

    // What the app does.

    public bool IsListed(string path) => Find(path) is { Children: not null, IsListed: true };

    public IReadOnlyList<FilledFolder> FindFilled() => [.. FilledIn(string.Empty, Find(string.Empty)!)];

    private IEnumerable<FilledFolder> FilledIn(string path, Item folder) => folder switch
    {
        { IsListed: true } => folder.Children!.Where(child => child.Children is not null).SelectMany(child => FilledIn(LibraryTree.Join(path, child.Name), child)),
        { Children.Count: > 0, Key: { } key } => [new FilledFolder(path, key, new Listing(folder, this))],
        _ => [],
    };

    public IReadOnlyList<LocalItem> Read(string path, IReadOnlyDictionary<string, SyncedItem> known)
    {
        if (Find(path) is not { Children: { } children, IsListed: true })
        {
            throw new DirectoryNotFoundException(path);
        }

        if (Unlistable.Contains(path))
        {
            throw new UnauthorizedAccessException($"Access to the path '{path}' is denied.");
        }

        return [.. children.Select(item => new LocalItem(item.Name, item.IsLink ? LocalKind.Link : item.Children is null ? LocalKind.File : LocalKind.Folder)
        {
            Key = item.Key,
            ContentsId = item.ContentsId,
            IsListed = item.IsListed || item.Children is null,
            Size = item.Contents?.Length ?? item.Size,
            Modified = item.Modified,
            IsOnline = item is { Contents: null, Children: null, IsLink: false },
            NewDateStamp = item.HasNewDate ? StampOf(item) : null,
        })];
    }

    public LocalFile? Open(string path)
    {
        if (InUse.Contains(path) || IsBusy() || Find(path) is not { Contents: { } contents } item)
        {
            return null;
        }

        if (Unreadable.Contains(path))
        {
            throw new IOException("Another process has locked a portion of the file.");
        }

        return new LocalFile(new LiveContents(this, item), contents.Length, item.Modified, StampOf(item));
    }

    public bool IsStill(string path, string stamp) => !InUse.Contains(path) && Find(path) is { } item && StampOf(item) == stamp;

    public bool Settle(string path, SyncedItem item, string? stamp, long? carried)
    {
        StopIfAsked();

        if (Find(path) is not { } there
            || there.Children is null == item.IsFolder
            || (stamp is null ? there.Key != carried && there.Key != item.Key : stamp != StampOf(there)))
        {
            return false;
        }

        there.Key = item.Key;
        there.FolderId = item.IsFolder ? item.Entry.Id : null;

        if (stamp is not null)
        {
            (there.ContentsId, there.Modified, there.HasNewDate) = (item.Entry.Id, item.Entry.Modified, false);
        }

        return true;
    }

    public bool Add(string folder, SyncedItem item)
    {
        StopIfAsked();

        if (ChangesAnytime && Find(folder) is not { IsListed: true })
        {
            return false;
        }

        Item parent = Find(folder) ?? throw new InvalidOperationException($"'{folder}' is not there to add to.");
        Harness.Check(parent.IsListed, $"additions only in listed folders, not '{folder}'");

        if (Refused.Contains(item.Name) || Find(LibraryTree.Join(folder, item.Name)) is not null)
        {
            return false;
        }

        parent.Children!.Add(Placeholder(item));
        return true;
    }

    public bool Remove(string path, SyncedItem item)
    {
        StopIfAsked();

        if (Find(path) is not { } there)
        {
            return true;
        }

        if (InUse.Contains(path) || IsBusy() || there.IsLink)
        {
            return false;
        }

        if (ChangesAnytime && (there.Key != item.Key || (there.Children is null ? there.ContentsId is null || there.HasNewDate : there.IsListed && there.Children.Exists(child => !LocalNames.IsLeftover(child.Name)))))
        {
            return false;
        }

        // Anything lost here would be lost for good, so the pretend folder refuses what a mistake would delete.
        Harness.Check(there.Children is not null || there.ContentsId is not null, $"'{path}' not to be deleted with changes in it");
        Harness.Check(there.Children is null || there.Children.TrueForAll(child => LocalNames.IsLeftover(child.Name)), $"'{path}' to be empty before it is deleted");
        FolderFor(path).Children!.Remove(there);
        return true;
    }

    public bool RemoveUnopened(string path)
    {
        StopIfAsked();
        return Find(path) is { Children: not null, IsListed: false } there && !IsBusy() && FolderFor(path).Children!.Remove(there);
    }

    public bool Change(string path, SyncedItem before, SyncedItem after)
    {
        StopIfAsked();

        if (Find(path) is not { } there || InUse.Contains(path) || IsBusy() || there.IsLink || there.Key != before.Key || (there.Children is null && (there.ContentsId is null || there.HasNewDate)))
        {
            return false;
        }

        if (there.Children is null && there.ContentsId != after.Entry.Id)
        {
            (there.Contents, there.ContentsId, there.Size) = (null, after.Entry.Id, after.Entry.Size);
        }

        there.Modified = after.Entry.Modified;
        there.FolderId = after.IsFolder ? after.Entry.Id : null;
        return true;
    }

    public bool Move(string from, string to, SyncedItem after)
    {
        StopIfAsked();

        if (ChangesAnytime && (Find(from) is not { } moving || (moving.Key is { } key && key != after.Key) || FindFolderFor(to) is not { IsListed: true } goal || goal == moving || Walk(moving, string.Empty).Any(inside => inside.Item == goal)))
        {
            return false;
        }

        Item item = Find(from) ?? throw new InvalidOperationException($"'{from}' is not there to move.");
        Item? there = Find(to);

        if ((there is not null && there != item) || InUse.Contains(from) || KeepsName.Contains(from) || IsBusy())
        {
            return false;
        }

        Item folder = FolderFor(to);
        Harness.Check(folder.IsListed, $"moves only into listed folders, not to '{to}'");
        Harness.Check(!Walk(item, string.Empty).Any(inside => inside.Item == folder) && folder != item, $"'{from}' not to be moved into itself");
        FolderFor(from).Children!.Remove(item);
        folder.Children!.Add(item);
        item.Name = NameOf(to);
        item.Modified = after.Entry.Modified;
        return true;
    }

    public bool Rename(string path, string name)
    {
        StopIfAsked();

        if (ChangesAnytime && (Find(path) is null || FolderFor(path).Children!.Exists(child => child.Name.Equals(name, StringComparison.OrdinalIgnoreCase))))
        {
            return false;
        }

        Item item = Find(path) ?? throw new InvalidOperationException($"'{path}' is not there to rename.");
        Harness.Check(item.ContentsId is null || item.Key is not null, "only new and moved items to step aside");
        Harness.Check(!FolderFor(path).Children!.Exists(child => child.Name.Equals(name, StringComparison.OrdinalIgnoreCase)), $"nothing named '{name}'");

        if (InUse.Contains(path) || IsBusy())
        {
            return false;
        }

        item.Name = name;
        return true;
    }

    public void Finish(IReadOnlyCollection<string> folders)
    {
    }

    public IReadOnlyList<string> FilesIn(string folder) => [.. (Find(folder)?.Children ?? []).Where(item => item.Children is null).Select(item => item.Name)];

    public bool IsInUse(string path) => InUse.Contains(path) && Find(path) is not null;

    public bool IsSent(string path, SyncedItem item) => Find(path) is { ContentsId: { } id } there && there.Key == item.Key && id == item.Entry.Id;

    public bool SetAccess(string path, SyncedItem item, ItemAccess access)
    {
        if (Find(path)?.Key != item.Key || IsBusy())
        {
            return false;
        }

        Access.Remove(path);

        if (access != ItemAccess.AsUsual)
        {
            Access.Add(path, access);
        }

        return true;
    }

    private static Item Placeholder(SyncedItem item) => new()
    {
        Name = item.Name,
        Key = item.Key,
        Children = item.IsFolder ? [] : null,
        ContentsId = item.IsFolder ? null : item.Entry.Id,
        FolderId = item.IsFolder ? item.Entry.Id : null,
        Size = item.Entry.Size,
        Modified = item.Entry.Modified,
    };

    private static string StampOf(Item item) => $"{item.Modified} {item.Contents?.Length}";

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static IEnumerable<(string Path, Item Item)> Walk(Item folder, string path)
    {
        foreach (Item child in folder.Children ?? [])
        {
            string childPath = LibraryTree.Join(path, child.Name);
            yield return (childPath, child);

            foreach ((string, Item) inside in Walk(child, childPath))
            {
                yield return inside;
            }
        }
    }

    private Item? FindFolderFor(string path) => Find(path.LastIndexOf('/') is >= 0 and int slash ? path[..slash] : string.Empty);

    private Item FolderFor(string path) => FindFolderFor(path)
        ?? throw new InvalidOperationException($"There is no folder for '{path}'.");

    private Item? Find(string path)
    {
        Item? current = _top;

        foreach (string name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = current?.Children?.Find(child => child.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        }

        return current;
    }

    private void StopIfAsked()
    {
        BeforeChange?.Invoke();

        if (StopAfterChanges is { } left)
        {
            StopAfterChanges = left > 0 ? left - 1 : null;

            if (left == 0)
            {
                throw new StoppedException();
            }
        }
    }

    /// <summary>
    /// Reads a file the way a disk does: what is not read yet is what the file has by then.
    /// </summary>
    private sealed class LiveContents(PretendFolder folder, Item item) : MemoryStream
    {
        private int _read;

        public override long Position
        {
            get => _read;
            set => _read = (int)value;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            byte[] contents = item.Contents!;

            // The first look gets one half, and then whatever the test does happens.
            int end = _read == 0 && folder.WhileReading is not null ? contents.Length / 2 : contents.Length;
            int length = Math.Max(0, Math.Min(buffer.Length, end - _read));
            contents.AsSpan(Math.Min(_read, contents.Length), length).CopyTo(buffer.Span);
            _read += length;
            Action? now = folder.WhileReading;
            folder.WhileReading = null;
            now?.Invoke();
            return ValueTask.FromResult(length);
        }
    }

    /// <summary>Shows a folder's contents when it is first opened.</summary>
    private sealed class Listing(Item folder, PretendFolder all) : IFolderListing
    {
        public bool IsListed => folder.IsListed;

        public IReadOnlyCollection<SyncedItem> Show(IReadOnlyList<SyncedItem> items)
        {
            // One that was interrupted has shown some of them already, and those may have changed since.
            Item[] missing = [.. items
                .Where(item => !all.Refused.Contains(item.Name) && !folder.Children!.Exists(child => child.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(Placeholder)];
            folder.Children!.AddRange(missing.Take(all.StopListingAfter ?? missing.Length));

            if (all.StopListingAfter is not null)
            {
                all.StopListingAfter = null;
                throw new StoppedException();
            }

            return [.. items.Where(item => all.Refused.Contains(item.Name)
                || folder.Children!.Exists(child => child.Key != item.Key && child.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))];
        }

        public void Complete() => folder.IsListed = true;
    }

    private sealed class Item
    {
        public required string Name { get; set; }

        public List<Item>? Children { get; init; }

        public bool IsListed { get; set; }

        public bool IsLink { get; init; }

        public long? Key { get; set; }

        /// <summary>Null for a file whose contents are only on the server.</summary>
        public byte[]? Contents { get; set; }

        /// <summary>For a folder, the server's ID for what is in it.</summary>
        public string? FolderId { get; set; }

        /// <summary>Whether a file that is not here got another date.</summary>
        public bool HasNewDate { get; set; }

        /// <summary>Null once someone changed the file.</summary>
        public string? ContentsId { get; set; }

        public long Size { get; set; }

        public long Modified { get; set; }
    }
}

/// <summary>Finds the contents that the server has under an ID.</summary>
public delegate string PretendServerContents(string fileId);

/// <summary>Stands for the app being closed in the middle of something.</summary>
public sealed class StoppedException : Exception;

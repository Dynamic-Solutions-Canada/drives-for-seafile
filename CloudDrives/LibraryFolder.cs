using NLog;
using SeafileSync.Contents;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace CloudDrives;

/// <summary>What the libraries of an account share.</summary>
/// <param name="State">What is remembered between runs.</param>
/// <param name="Blocks">Parts of files that were read lately.</param>
/// <param name="Connect">Makes the connection to a library.</param>
/// <param name="Device">This computer.</param>
/// <param name="Author">Who changes are saved as.</param>
/// <param name="Slots">Limits how many libraries are synced side by side.</param>
/// <param name="Transfers">Counts the files that are being sent and downloaded.</param>
internal sealed record LibraryServices(
    StateDatabase State,
    BlockCache Blocks,
    Func<string, SyncClient> Connect,
    Device Device,
    Author Author,
    SemaphoreSlim Slots,
    Transfers Transfers);

/// <summary>One library as a drive shows it: its folder, and how its files are read.</summary>
internal sealed class LibraryFolder : SyncedPlace
{
    private readonly LibrarySync _sync;
    private readonly SyncedTree _synced;

    private LibraryFolder(string driveKey, string place, PlaceholderFolder local, SyncedTree synced, SyncParts parts, bool canWrite, LibraryServices services)
        : base(services, parts, canWrite)
    {
        (DriveKey, Place, Local, _synced, _sync) = (driveKey, place, local, synced, parts.Sync);
        Path = local.FullPath(string.Empty);
        Reader = new FileReader(parts.Client, services.Blocks);
    }

    public override string DriveKey { get; }

    /// <inheritdoc/>
    /// <remarks>It is where its folder is in the drive, with forward slashes. For most that is a name alone.</remarks>
    public override string Name => Place.Replace(LibraryPlaces.Separator, '/');

    /// <summary>Where its folder is in the drive. See <see cref="LibraryPlaces"/>.</summary>
    public string Place { get; }

    public override string Path { get; }

    public PlaceholderFolder Local { get; }

    public FileReader Reader { get; }

    /// <summary>Opens a library.</summary>
    /// <param name="driveKey">The drive it is in.</param>
    /// <param name="driveFolder">The drive's folder.</param>
    /// <param name="shown">What was shown of it before.</param>
    /// <param name="canWrite">Whether the account may change it.</param>
    /// <param name="services">What all libraries share.</param>
    /// <param name="download">Told about files that are to be kept on this computer and are not here.</param>
    /// <param name="moved">Knows what was moved between the drive's libraries.</param>
    public static LibraryFolder Open(string driveKey, string driveFolder, MirrorState shown, bool canWrite, LibraryServices services, Action<string> download, MovedItems moved)
    {
        SyncClient client = services.Connect(shown.LibraryId);
        PlaceholderFolder local = new(System.IO.Path.Combine(driveFolder, shown.FolderName), shown.LibraryId, download);
        SyncedTree synced = services.State.OpenTree(driveKey, shown.LibraryId);
        DocumentLocks documents = new(client, synced, local);
        LibrarySync sync = new(client, services.State, driveKey, local, canWrite ? services.Author : null, null, () => moved.FindFrom(shown.LibraryId), transfers: services.Transfers);
        local.OwnerFilesSeen += documents.NoticeFolder;
        local.Moving += () => moved.Stir(shown.FolderName);

        // Something may have been moved here while the app was not running.
        moved.Expect(shown.FolderName);
        return new LibraryFolder(driveKey, shown.FolderName, local, synced, new SyncParts(client, sync, documents, new ItemProtection(synced, local)), canWrite, services);
    }

    /// <summary>Whether something may be deleted, as far as the server's rules go.</summary>
    /// <param name="item">What it stands for. Null for something this app did not make.</param>
    /// <param name="relative">Where it is, with forward slashes.</param>
    public bool MayDelete(PlaceholderIdentity? item, string relative) => Rules.IsEmpty || Rules.MayDelete(OnServer(item, relative));

    /// <summary>Whether something may be renamed, or moved to another place in the library.</summary>
    /// <param name="item">What it stands for. Null for something this app did not make.</param>
    /// <param name="relative">Where it is, with forward slashes.</param>
    /// <param name="target">Where it is to be.</param>
    public bool MayMove(PlaceholderIdentity? item, string relative, string target) =>
        Rules.IsEmpty || (Rules.MayChange(OnServer(item, relative)) && !Rules.IsReadOnly(target));

    /// <inheritdoc/>
    public override DriveItem? Describe(string relative)
    {
        string name = relative.Length == 0 ? LibraryPlaces.NameOf(Place) : relative[(relative.LastIndexOf('/') + 1)..];

        if (relative.Length == 0)
        {
            return new DriveItem(LibraryId, string.Empty, name, IsFolder: true, IsOnServer: true);
        }

        using OpenedItem? item = OpenedItem.Open(Local.FullPath(relative), Others.MayWrite);

        if (item is null)
        {
            return null;
        }

        string? path = item.Identity is { } identity && identity.LibraryId == LibraryId ? _synced.PathOf(identity.Key) : null;
        return new DriveItem(LibraryId, path ?? relative, name, item.Attributes.HasFlag(FileAttributes.Directory), path is not null)
        {
            UnchangedContents = item.IsUnchanged ? item.Identity?.FileId : null,
        };
    }

    /// <inheritdoc/>
    public override void Notice(string? folder)
    {
        if (folder is not null)
        {
            Local.ExpectIn(folder);
        }

        base.Notice(folder);
    }

    /// <inheritdoc cref="LibrarySync.MeanDeletion"/>
    public void MeanDeletion(long key) => _sync.MeanDeletion(key);

    /// <inheritdoc cref="LibrarySync.HoldAsync"/>
    public Task<IDisposable> HoldAsync(TimeSpan patience) => _sync.HoldAsync(patience);

    /// <inheritdoc cref="LibrarySync.ListAsync"/>
    public Task<bool> ListAsync(long key, IFolderListing listing, CancellationToken cancellation) => _sync.ListAsync(key, listing, cancellation);

    protected override bool GetReady()
    {
        Local.MarkClosed();
        return true;
    }

    protected override string FullPath(string relative) => Local.FullPath(relative);

    protected override string OnServer(string relative)
    {
        using OpenedItem? item = OpenedItem.Open(System.IO.Path.Combine(Path, relative.Replace('/', '\\')), Others.MayWrite);
        return OnServer(item?.Identity, relative);
    }

    /// <summary>
    /// The name the server knows something by. It can be another than here for a moment, until a new name was sent.
    /// </summary>
    private string OnServer(PlaceholderIdentity? item, string relative) =>
        item?.LibraryId == LibraryId && item.Key != SyncedTree.Top && _synced.PathOf(item.Key) is { } path ? path : relative;
}

using SeafileSync.Contents;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;

namespace SeafileSync.Folders;

/// <summary>A folder of this computer and the folder on the server that it is kept the same as.</summary>
/// <param name="Id">Tells it apart from every other pair for good.</param>
/// <param name="Folder">The folder's full path.</param>
/// <param name="Identity">
/// What <see cref="IDisk.IdentityOf"/> said about the folder when it was chosen. Another folder in its place, such as on
/// another disk with the same letter, must never pass for it.
/// </param>
/// <param name="LibraryId">The library it is synced with.</param>
/// <param name="CloudPath">The folder in the library, with forward slashes. Empty for all of it.</param>
public sealed record FolderPair(string Id, string Folder, string Identity, string LibraryId, string CloudPath)
{
    /// <summary>
    /// Which of the person's usual folders it was when it was chosen, such as "MyDocuments". Null for any other. Windows can
    /// be told to keep such a folder elsewhere, and then its files are being moved away rather than deleted.
    /// </summary>
    public string? UsualFolder { get; init; }

    /// <summary>What the keys of folders begin with. Those of drives never do.</summary>
    private const string KeyStart = "folder:";

    /// <summary>What <see cref="StateDatabase"/> remembers it by.</summary>
    public string StateKey => KeyStart + Id;

    /// <summary>Whether a key is that of a folder and not of a drive.</summary>
    public static bool IsKey(string key) => key.StartsWith(KeyStart, StringComparison.Ordinal);
}

/// <summary>Everything that keeps one ordinary folder and its place on the server the same.</summary>
public sealed class FolderSync : IAsyncDisposable
{
    private readonly OrdinaryFolder _local;

    /// <param name="client">The connection to the library.</param>
    /// <param name="state">Where what both sides agreed on is remembered.</param>
    /// <param name="blocks">Parts of files that were read lately.</param>
    /// <param name="disk">The disk.</param>
    /// <param name="pair">What is synced with what.</param>
    /// <param name="author">Who changes are saved as. Null when the account may only read the library.</param>
    /// <param name="clock">Tells the time. The computer's own when null.</param>
    /// <param name="transfers">Counts what is being sent and downloaded. Null when nobody wants to know.</param>
    public FolderSync(SyncClient client, StateDatabase state, BlockCache blocks, IDisk disk, FolderPair pair, Author? author, TimeProvider? clock = null, Transfers? transfers = null)
    {
        clock ??= TimeProvider.System;
        transfers ??= new Transfers(clock);

        if (state.GetMirrors(pair.StateKey).All(mirror => mirror.LibraryId != pair.LibraryId))
        {
            // The files are here already, so from the start they are compared rather than shown.
            state.SaveMirror(pair.StateKey, new MirrorState(pair.LibraryId, Path.GetFileName(pair.Folder), SyncedTree.Incomplete));
        }

        Synced = state.OpenTree(pair.StateKey, pair.LibraryId);
        Downloads = new FileDownloads(new FileReader(client, blocks), disk, pair.Folder, clock, transfers);
        _local = new OrdinaryFolder(disk, pair, state.OpenRecords(pair.StateKey, pair.LibraryId), Synced, Downloads, clock);
        Documents = new DocumentLocks(client, Synced, _local, clock, pair.CloudPath);
        Protection = new ItemProtection(Synced, _local);
        _local.OwnerFilesSeen += Documents.NoticeFolder;
        Sync = new LibrarySync(client, state, pair.StateKey, _local, author, clock, paired: new PairedFolder(pair.CloudPath, Downloads), transfers: transfers);
    }

    public LibrarySync Sync { get; }

    /// <summary>What both sides last agreed on.</summary>
    public SyncedTree Synced { get; }

    public DocumentLocks Documents { get; }

    public ItemProtection Protection { get; }

    /// <summary>Brings the contents of files here. Another round is due once <see cref="FileDownloads.Arrived"/> is raised.</summary>
    public FileDownloads Downloads { get; }

    /// <summary>Whether the folder is there and still the one that was chosen.</summary>
    public bool IsIntact => _local.IsIntact;

    /// <summary>The full path of something in the folder.</summary>
    /// <param name="relative">Where it is, with forward slashes.</param>
    public string FullPath(string relative) => _local.FullPath(relative);

    /// <summary>
    /// Notes that the disk said of an item that it changed. The folder it is in has to be looked at too, which
    /// <see cref="LibrarySync.Notice"/> is for.
    /// </summary>
    /// <param name="relative">Where it is, with forward slashes.</param>
    /// <param name="isGone">Whether it was deleted or moved away.</param>
    public void NoticeItem(string relative, bool isGone)
    {
        if (isGone)
        {
            _local.ForgetNoticed(relative);
            return;
        }

        int slash = relative.LastIndexOf('/');
        _local.Notice(slash < 0 ? string.Empty : relative[..slash], relative[(slash + 1)..]);
    }

    /// <summary>
    /// Where the server has something that is in the folder, seen from the folder. That can be another place than here for a
    /// moment, until a move was sent.
    /// </summary>
    /// <param name="relative">Where it is here, with forward slashes.</param>
    /// <returns>Null for something new that was not sent yet.</returns>
    public string? PlaceOnServer(string relative) => _local.Known(relative) is { } item ? Synced.PathOf(item.Key) : null;

    /// <summary>Makes both sides the same as far as that is possible now, and starts downloading what is missing for the rest.</summary>
    /// <param name="headId">The state the server says the library is in. Asked for when null.</param>
    /// <param name="cancellation">Stops the round. What was done stays, and the next round does the rest.</param>
    public async Task<SyncResult> RunAsync(string? headId = null, CancellationToken cancellation = default)
    {
        SyncResult result = await Sync.RunAsync(headId, cancellation).ConfigureAwait(false);
        Downloads.Start();
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        await Downloads.DisposeAsync().ConfigureAwait(false);
        Sync.Dispose();
        Documents.Dispose();
    }
}

using SeafileSync.Local;

namespace SeafileSync.Sync;

public enum LocalKind
{
    File,

    Folder,

    /// <summary>
    /// A folder or file that only points somewhere else, such as the hidden "My Music" that Windows keeps in
    /// Documents. It is never followed, sent, replaced or taken for a deletion.
    /// </summary>
    Link,
}

/// <summary>An item as it is in a folder on this computer now.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Kind">What it is.</param>
public sealed record LocalItem(string Name, LocalKind Kind)
{
    /// <summary>The <see cref="SyncedItem"/> it was made for. Null for anything this app did not put there.</summary>
    public long? Key { get; init; }

    /// <summary>
    /// The server's ID of the contents it holds, for a file that nobody changed since it got them. Null for any other
    /// file, and for folders.
    /// </summary>
    public string? ContentsId { get; init; }

    /// <summary>False for a folder whose contents were never asked for here, so that nothing can be said about them.</summary>
    public bool IsListed { get; init; } = true;

    public long Size { get; init; }

    /// <summary>When it was last changed, in seconds since 1970 (UTC).</summary>
    public long Modified { get; init; }

    /// <summary>Whether it is a file whose contents are only on the server.</summary>
    public bool IsOnline { get; init; }

    /// <summary>
    /// For a file that got another date here and nothing else, which can be told without reading it: what
    /// <see cref="ILocalFolder.Settle"/> knows it by. Otherwise null.
    /// </summary>
    public string? NewDateStamp { get; init; }
}

/// <summary>A file on this computer, opened to be sent.</summary>
/// <param name="Contents">Its contents.</param>
/// <param name="Size">How long it was when it was opened.</param>
/// <param name="Modified">When it was last changed, in seconds since 1970 (UTC).</param>
/// <param name="Stamp">Changes whenever the contents do. Only the folder it came from knows what it means.</param>
public sealed record LocalFile(Stream Contents, long Size, long Modified, string Stamp) : IDisposable
{
    /// <summary>
    /// Whether the contents are a copy that was made when the file was opened. Otherwise they are read from the file
    /// itself, which others can change meanwhile.
    /// </summary>
    public bool IsCopy { get; init; }

    public void Dispose() => Contents.Dispose();
}

/// <summary>
/// The folder on this computer that shows one library. On Windows it holds placeholders; tests use a pretend one.
/// Paths are relative to the library and use forward slashes.
/// </summary>
/// <remarks>
/// People and programs change the folder at any time. So whatever changes something here first makes sure that it is
/// still as expected, and returns false when it is not or when a program has it open. It is then tried again later.
/// </remarks>
public interface ILocalFolder
{
    /// <summary>
    /// Whether a folder's contents were ever listed here. One that was not has nothing in it to keep up to date.
    /// </summary>
    bool IsListed(string path);

    /// <summary>Lists everything in a listed folder.</summary>
    /// <param name="path">The folder.</param>
    /// <param name="known">
    /// What was last there, by name. An item that is plainly still the same can be recognised by this without being
    /// opened, which makes looking through large folders quick.
    /// </param>
    /// <exception cref="IOException">It could not be read. That is not the same as being empty.</exception>
    IReadOnlyList<LocalItem> Read(string path, IReadOnlyDictionary<string, SyncedItem> known);

    /// <summary>
    /// Finds folders that were never opened and into which something was moved. Until such a folder is listed, what was
    /// moved there cannot be told from something that was deleted.
    /// </summary>
    IReadOnlyList<FilledFolder> FindFilled();

    /// <summary>
    /// Whether the folder is still the one this app looks after. When Windows takes a drive away, everything in it that was
    /// not downloaded disappears, and none of that was deleted by anyone.
    /// </summary>
    bool IsIntact { get; }

    /// <summary>
    /// Whether a file is a shortcut that is of use on this computer only, in a folder where programs put such shortcuts by
    /// themselves. Asked only about files that <see cref="ProgramShortcut.CanBe"/> one.
    /// </summary>
    /// <remarks>Programs put none into a drive, so whoever has one there wants it there.</remarks>
    bool IsProgramShortcut(string path) => false;

    /// <summary>Opens a file to send it. Null while a program is still writing it, or when it is gone.</summary>
    LocalFile? Open(string path);

    /// <summary>
    /// Whether a file is still exactly as it was when it was opened to be sent, and nobody is writing to it. Only then is
    /// what was read of it one version, and not the start of one and the end of another.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="stamp">Its <see cref="LocalFile.Stamp"/> from then.</param>
    bool IsStill(string path, string stamp);

    /// <summary>
    /// Records that an item is what the server has. It is then no longer shown as waiting, and recognised by its key.
    /// </summary>
    /// <param name="path">The item.</param>
    /// <param name="item">What it is from now on.</param>
    /// <param name="stamp">
    /// For a file that was sent, the <see cref="LocalFile.Stamp"/> of what was sent. If the file changed since, it is
    /// left as changed.
    /// </param>
    /// <param name="carried">
    /// The key the item carried when it was looked at. Something else can have taken its place since, and without a stamp
    /// to tell, that is left as it is.
    /// </param>
    bool Settle(string path, SyncedItem item, string? stamp, long? carried);

    /// <summary>Shows a new item. Fails when something with that name is there.</summary>
    bool Add(string folder, SyncedItem item);

    /// <summary>
    /// Deletes a file that nobody changed, or a folder that holds nothing of value. Fine when it is already gone.
    /// </summary>
    bool Remove(string path, SyncedItem item);

    /// <summary>
    /// Deletes a folder that was put here by this app, for this library or another, and that nobody ever opened. There is
    /// nothing in it.
    /// </summary>
    bool RemoveUnopened(string path);

    /// <summary>Gives an item its new contents or date. Fails for a file that someone changed.</summary>
    bool Change(string path, SyncedItem before, SyncedItem after);

    /// <summary>Moves or renames an item, keeping its contents, also when someone changed them.</summary>
    /// <param name="from">Where it is.</param>
    /// <param name="to">Where it goes. Fails when something else is there.</param>
    /// <param name="after">What it is from now on.</param>
    bool Move(string from, string to, SyncedItem after);

    /// <summary>
    /// Gives something that was added or moved here another name, to make room for what the server has. It stays
    /// something the server does not know yet.
    /// </summary>
    /// <param name="path">The item.</param>
    /// <param name="name">Its new name, which nothing beside it has.</param>
    bool Rename(string path, string name);

    /// <summary>Called once changes are made, with the folders they were in.</summary>
    void Finish(IReadOnlyCollection<string> folders);
}

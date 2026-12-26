using SeafileSync.Sync;

namespace SeafileSync.Folders;

/// <summary>A file or folder as the disk describes it, which takes no reading of its contents.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Id">The disk's own number for it. It stays the same whatever it is renamed to or moved into on this disk.</param>
/// <param name="Size">Its length in bytes. Zero for a folder.</param>
/// <param name="Written">When its contents were last written, by its own account, in ticks (UTC). Programs can set this.</param>
/// <param name="Changed">
/// When anything about it last changed, its name and attributes included, in ticks (UTC). The disk notes this itself, so it
/// also tells of new contents that a program gave the old date and length.
/// </param>
public sealed record DiskItem(string Name, LocalKind Kind, string Id, long Size, long Written, long Changed)
{
    /// <summary>The latest date there is, in seconds since 1970.</summary>
    private const long Latest = 253402300799;

    /// <summary>
    /// When it was last changed, in seconds since 1970 (UTC), as the server keeps it. Earlier dates count as that year.
    /// </summary>
    public long Modified => Possible(new DateTimeOffset(Written, TimeSpan.Zero).ToUnixTimeSeconds());

    /// <summary>The nearest date that both sides can keep.</summary>
    /// <param name="seconds">A date in seconds since 1970, by anyone's account.</param>
    public static long Possible(long seconds) => Math.Clamp(seconds, 0, Latest);

    /// <summary>Changes whenever the item does.</summary>
    public string Stamp => $"{Id} {Size} {Written} {Changed}";
}

/// <summary>A file opened to be read.</summary>
/// <param name="Contents">Its contents, from the start.</param>
/// <param name="Item">The file as it was then.</param>
public sealed record DiskFile(Stream Contents, DiskItem Item) : IDisposable
{
    public void Dispose() => Contents.Dispose();
}

/// <summary>A program has a file open in a way that does not go with what was tried.</summary>
public sealed class FileInUseException(string message) : IOException(message);

/// <summary>
/// What syncing ordinary folders needs from the computer's file system. All paths are full ones. Links are never followed.
/// </summary>
/// <remarks>
/// People and programs change files at any time. So whatever replaces, deletes or changes a file is told what the file was,
/// keeps everyone from writing to it, makes sure that it still is that, and only then does it, as one step.
/// </remarks>
public interface IDisk
{
    /// <summary>
    /// The longest time two changes can be apart and still get the same time from the disk.
    /// </summary>
    TimeSpan ClockStep { get; }

    /// <summary>Lists what is in a folder.</summary>
    /// <exception cref="IOException">It could not be read, or is not there. That is not the same as being empty.</exception>
    IReadOnlyList<DiskItem> List(string folder);

    /// <summary>Looks at one item.</summary>
    /// <param name="path">The item.</param>
    /// <param name="whileQuiet">Whether to make sure that no program has the file open for writing.</param>
    /// <returns>Null when there is nothing.</returns>
    /// <exception cref="FileInUseException">A program may be writing to it.</exception>
    DiskItem? Find(string path, bool whileQuiet = false);

    /// <summary>Tells a folder apart from every other, also from one on another disk that is connected in its place later.</summary>
    /// <returns>Null when there is no such folder.</returns>
    string? IdentityOf(string folder);

    /// <summary>
    /// Whether the system still uses a folder for what it did when the person chose it, such as their documents. When it uses
    /// another one now, what is gone from this one was moved there.
    /// </summary>
    /// <param name="usualFolder">See <see cref="FolderPair.UsualFolder"/>. Null for a folder that the system has no use for.</param>
    /// <param name="folder">The folder that was chosen.</param>
    bool IsStillUsual(string? usualFolder, string folder) => true;

    /// <summary>Opens a file to read it. Others may go on using it as they like afterwards.</summary>
    /// <param name="path">The file.</param>
    /// <param name="whileQuiet">
    /// Whether to make sure that no program had the file open for writing at that moment, so that what is said about it
    /// belongs to its contents.
    /// </param>
    /// <returns>Null when there is no such file.</returns>
    /// <exception cref="FileInUseException">A program may be writing to it.</exception>
    DiskFile? Open(string path, bool whileQuiet);

    /// <summary>Makes a folder.</summary>
    /// <returns>The folder, or null when something has that name.</returns>
    DiskItem? MakeFolder(string path);

    /// <summary>Moves or renames something on the same disk. Fails when something else is there.</summary>
    /// <returns>What it is from then on.</returns>
    DiskItem Move(string from, string to);

    /// <summary>Puts a finished download in its place, in one step, so that there is always either the old file or the new one.</summary>
    /// <param name="download">The download.</param>
    /// <param name="path">Its place.</param>
    /// <param name="replaced">The file it takes the place of, whose attributes it gets. Null when nothing may be there.</param>
    /// <returns>False when something else is in the place.</returns>
    bool Put(string download, string path, DiskItem? replaced);

    /// <summary>Deletes a file, or a folder that is empty.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="item">What it has to be. A folder only has to be the same one.</param>
    /// <returns>False when it is something else by now.</returns>
    bool Delete(string path, DiskItem item);

    /// <summary>Gives a file another date.</summary>
    /// <param name="path">The file.</param>
    /// <param name="item">What it has to be.</param>
    /// <param name="modified">The date, in seconds since 1970 (UTC).</param>
    /// <returns>What it is from then on. Null when it is something else by now.</returns>
    DiskItem? SetDate(string path, DiskItem item, long modified);

    /// <summary>Keeps programs from changing a file, or ends that.</summary>
    /// <param name="path">The file.</param>
    /// <param name="item">What it has to be.</param>
    /// <param name="isReadOnly">Whether to keep them from it.</param>
    /// <returns>What it is from then on. Null when it is something else by now.</returns>
    DiskItem? SetReadOnly(string path, DiskItem item, bool isReadOnly);

    /// <summary>Opens a download to go on with it, at its end. It is made when it is not there, hidden from people.</summary>
    Stream OpenDownload(string path);

    /// <summary>Has the disk really write a download, so that not even a power failure leaves a file without its contents.</summary>
    void Secure(Stream download);

    /// <summary>How much room there is on a folder's disk, in bytes.</summary>
    long FreeSpace(string folder);
}

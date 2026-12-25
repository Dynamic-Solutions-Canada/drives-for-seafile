using System.Text;
using SeafileSync.Http;

namespace SeafileSync.Objects;

/// <summary>One file or folder inside a folder.</summary>
/// <param name="Name">Its name, exactly as the server stores it.</param>
/// <param name="Id">The <see cref="ObjectId"/> of its contents. Two entries with the same ID hold the same thing.</param>
/// <param name="IsFolder">True for a folder, false for a file.</param>
/// <param name="Size">The file's size in bytes. Zero for a folder.</param>
/// <param name="Modified">When it was last changed, in seconds since 1970 (UTC).</param>
/// <param name="ModifiedBy">Who last changed the file. Empty for a folder.</param>
public sealed record FolderEntry(string Name, string Id, bool IsFolder, long Size, long Modified, string ModifiedBy)
{
    // What the server itself gives to files and folders made on its website.
    private const int UsualFolderMode = 0x4000;
    private const int UsualFileMode = 0x81A4;

    /// <summary>
    /// The kind and permissions as Linux keeps them, such as whether a file is a program. They mean nothing on
    /// Windows and are kept only so that saving a folder does not lose them.
    /// </summary>
    public int Mode { get; init; } = IsFolder ? UsualFolderMode : UsualFileMode;
}

/// <summary>A stored folder: the list of what is directly inside it.</summary>
public sealed class FolderObject
{
    // The type numbers and file mode bits below are Seafile's storage format.
    private const int FolderType = 3;
    private const int ModeTypeMask = 0xF000;
    private const int FolderMode = 0x4000;
    private const int FileMode = 0x8000;

    public static readonly FolderObject EmptyFolder = new([], []);

    /// <param name="entries">The files and folders.</param>
    /// <param name="others">What <see cref="Others"/> holds.</param>
    public FolderObject(IReadOnlyList<FolderEntry> entries, IReadOnlyList<FolderEntry> others)
    {
        Entries = entries;
        Others = others;
    }

    public IReadOnlyList<FolderEntry> Entries { get; }

    /// <summary>
    /// Entries that are neither a file nor a folder, such as Linux symbolic links. Nothing here uses them, but a
    /// folder that is saved again has to keep them.
    /// </summary>
    public IReadOnlyList<FolderEntry> Others { get; }

    /// <summary>
    /// Reads a stored folder.
    /// </summary>
    /// <exception cref="SeafileException">The contents are not a folder.</exception>
    public static FolderObject Parse(ReadOnlySpan<byte> json)
    {
        FolderJson folder = SeafileHttp.ParseJson(json, ObjectJson.Default.FolderJson);

        if (folder.Type != FolderType)
        {
            throw new SeafileException(SeafileError.UnexpectedAnswer, "A stored folder has the wrong type.");
        }

        List<FolderEntry> entries = new(folder.Dirents?.Length ?? 0);
        List<FolderEntry> others = [];

        foreach (EntryJson entry in folder.Dirents ?? [])
        {
            int type = entry.Mode & ModeTypeMask;

            if (string.IsNullOrEmpty(entry.Name) || !ObjectId.IsValid(entry.Id))
            {
                throw new SeafileException(SeafileError.UnexpectedAnswer, "A stored folder has an entry that cannot be read.");
            }

            bool isFolder = type == FolderMode;
            FolderEntry item = new(entry.Name, entry.Id!, isFolder, isFolder ? 0 : entry.Size, entry.Mtime, entry.Modifier ?? string.Empty) { Mode = entry.Mode };
            (type is FolderMode or FileMode ? entries : others).Add(item);
        }

        return new FolderObject(entries, others);
    }

    /// <summary>Writes the folder the way Seafile stores it.</summary>
    /// <returns>The record and its ID. An empty folder has <see cref="ObjectId.Empty"/> and is not to be stored.</returns>
    public (string Id, byte[] Contents) Write()
    {
        if (Entries.Count + Others.Count == 0)
        {
            return (ObjectId.Empty, []);
        }

        // The server walks folders side by side when it merges, and relies on this order: by bytes, last name first.
        IEnumerable<FolderEntry> sorted = Entries.Concat(Others)
            .Select(entry => (Entry: entry, Name: Encoding.UTF8.GetBytes(entry.Name)))
            .OrderByDescending(item => item.Name, Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b)))
            .Select(item => item.Entry);

        RecordText text = new();
        text.Raw("{\"dirents\": [");
        string separator = string.Empty;

        foreach (FolderEntry entry in sorted)
        {
            text.Raw(separator).Raw("{\"id\": ").Quoted(entry.Id).Raw(", \"mode\": ").Number(entry.Mode);

            if (!entry.IsFolder)
            {
                text.Raw(", \"modifier\": ").Quoted(entry.ModifiedBy);
            }

            text.Raw(", \"mtime\": ").Number(entry.Modified).Raw(", \"name\": ").Quoted(entry.Name);

            if (!entry.IsFolder)
            {
                text.Raw(", \"size\": ").Number(entry.Size);
            }

            text.Raw("}");
            separator = ", ";
        }

        byte[] contents = text.Raw("], \"type\": 3, \"version\": 1}").ToBytes();
        return (ObjectId.For(contents), contents);
    }
}

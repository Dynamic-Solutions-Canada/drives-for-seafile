using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using SeafileSync.Local;
using SeafileSync.Objects;

namespace CloudDrives;

/// <summary>What a placeholder stands for.</summary>
/// <param name="LibraryId">The library it is from.</param>
/// <param name="Key">The <see cref="SyncedItem"/> it was made for, or <see cref="SyncedTree.Top"/> for the library's own folder.</param>
/// <param name="FileId">The contents, for a file. Null for a folder.</param>
/// <param name="Size">How long a file with these contents is.</param>
/// <param name="Modified">The date it was given, in seconds since 1970 (UTC).</param>
/// <remarks>
/// Windows keeps this with each placeholder, also while it is renamed or moved, and hands it back when the file is
/// opened. The size and date tell whether a file is still as it was, even after a rename took away Windows' own mark.
/// </remarks>
internal sealed record PlaceholderIdentity(string LibraryId, long Key, string? FileId, long Size, long Modified)
{
    private const char Separator = '|';

    /// <summary>The first field, raised if the format ever changes, so that an old placeholder is recognised.</summary>
    private const string Version = "2";

    /// <summary>Longer than any identity made here, and well under the 4 KB Windows allows.</summary>
    private const int LongestLength = 256;

    /// <summary>What <see cref="HolderFolders"/> stand for. No library has this ID, so nothing takes one for a library's folder.</summary>
    public static PlaceholderIdentity Holder { get; } = ForFolder(Guid.Empty.ToString("D"), 1);

    /// <summary>Whether it is one of the <see cref="HolderFolders"/>.</summary>
    public bool IsHolder => LibraryId == Holder.LibraryId;

    public static PlaceholderIdentity For(string libraryId, SyncedItem item) => item.IsFolder
        ? ForFolder(libraryId, item.Key)
        : new(libraryId, item.Key, item.Entry.Id, item.Entry.Size, FileDates.Shown(item.Entry.Modified));

    public static PlaceholderIdentity ForFolder(string libraryId, long key) => new(libraryId, key, null, 0, 0);

    public byte[] ToBytes() => Encoding.ASCII.GetBytes(string.Join(
        Separator,
        Version,
        LibraryId,
        Key.ToString(CultureInfo.InvariantCulture),
        FileId ?? string.Empty,
        Size.ToString(CultureInfo.InvariantCulture),
        Modified.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Reads what <see cref="ToBytes"/> wrote. False for anything this app did not write.</summary>
    public static bool TryRead(ReadOnlySpan<byte> bytes, [NotNullWhen(true)] out PlaceholderIdentity? identity)
    {
        identity = null;

        if (bytes.IsEmpty || bytes.Length > LongestLength)
        {
            return false;
        }

        string[] fields = Encoding.ASCII.GetString(bytes).Split(Separator);

        if (fields.Length != 6
            || fields[0] != Version
            || !Guid.TryParseExact(fields[1], "D", out _)
            || !TryReadNumber(fields[2], out long key)
            || (fields[3].Length > 0 && !ObjectId.IsValid(fields[3]))
            || !TryReadNumber(fields[4], out long size)
            || !TryReadNumber(fields[5], out long modified))
        {
            return false;
        }

        identity = new PlaceholderIdentity(fields[1], key, fields[3].Length > 0 ? fields[3] : null, size, modified);
        return true;
    }

    private static bool TryReadNumber(string field, out long number) =>
        long.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out number);
}

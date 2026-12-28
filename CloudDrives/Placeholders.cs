using SeafileSync.Local;
using SeafileSync.Objects;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.CloudFilters;
using Windows.Win32.Storage.FileSystem;

namespace CloudDrives;

/// <summary>
/// Makes placeholders: files and folders that Explorer shows in full while their contents are still on the server.
/// </summary>
internal static unsafe class Placeholders
{
    // Attributes that .NET's own list lacks. See "File Attribute Constants" in the Windows documentation.
    public const FileAttributes AlwaysKeep = (FileAttributes)0x00080000;
    public const FileAttributes OnlineOnly = (FileAttributes)0x00100000;

    /// <summary>On a folder that was never listed, and on a file that is not all here.</summary>
    public const FileAttributes NotFullyHere = (FileAttributes)0x00400000;

    /// <summary>
    /// Makes placeholders inside a folder. Windows does this itself on the app's behalf, so it works in a folder the
    /// person may not write to.
    /// </summary>
    /// <param name="folder">The folder's full path.</param>
    /// <param name="libraryId">The library the items are from.</param>
    /// <param name="items">What to make.</param>
    /// <returns>The items Windows refused, with its reason for each.</returns>
    public static IReadOnlyList<(SyncedItem Item, HRESULT Reason)> Create(string folder, string libraryId, IReadOnlyList<SyncedItem> items)
    {
        if (items.Count == 0)
        {
            return [];
        }

        using PlaceholderBatch batch = new(libraryId, items);
        HRESULT result = PInvoke.CfCreatePlaceholders(folder, batch.Infos, CF_CREATE_FLAGS.CF_CREATE_FLAG_NONE, out uint processed);

        // An item that was not reached has no reason of its own, only the call's.
        return batch.Refused((int)processed, result);
    }

    /// <summary>Makes a single folder that is no item of a library, such as a library's own.</summary>
    /// <param name="folder">The full path of the folder it goes into.</param>
    /// <param name="name">Its name.</param>
    /// <param name="identity">What it stands for.</param>
    public static void CreateFolder(string folder, string name, PlaceholderIdentity identity)
    {
        FolderEntry entry = new(name, ObjectId.Empty, true, 0, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), string.Empty);

        foreach ((_, HRESULT reason) in Create(folder, identity.LibraryId, [new SyncedItem(identity.Key, SyncedTree.Top, entry)]))
        {
            reason.ThrowOnFailure();
        }
    }

    /// <summary>Whether something was refused because its name is taken.</summary>
    public static bool IsAlreadyThere(HRESULT reason) => (reason.Value & 0xFFFF) == (int)WIN32_ERROR.ERROR_ALREADY_EXISTS;

    /// <summary>Tells Explorer to look at a folder again.</summary>
    public static void RefreshExplorer(string folder)
    {
        fixed (char* path = folder)
        {
            PInvoke.SHChangeNotify(Windows.Win32.UI.Shell.SHCNE_ID.SHCNE_UPDATEDIR, Windows.Win32.UI.Shell.SHCNF_FLAGS.SHCNF_PATHW, path, null);
        }
    }

    /// <summary>The size and dates Explorer shows for an item. Seafile keeps one date per item, so it stands for all of them.</summary>
    public static CF_FS_METADATA MetadataOf(FolderEntry item)
    {
        long time = FileDates.ToFileTime(item.Modified);

        return new CF_FS_METADATA
        {
            FileSize = item.Size,
            BasicInfo = new FILE_BASIC_INFO
            {
                CreationTime = time,
                LastAccessTime = time,
                LastWriteTime = time,
                ChangeTime = time,
                FileAttributes = (uint)(item.IsFolder ? FileAttributes.Directory : FileAttributes.Normal),
            },
        };
    }

    /// <summary>Replaces short names in a path, such as "PROGRA~1", by the real ones. Null when it is not there.</summary>
    public static string? WithLongNames(string path)
    {
        const int longestPath = 32768;
        char[] buffer = new char[longestPath];
        uint length;

        fixed (char* from = path, to = buffer)
        {
            length = PInvoke.GetLongPathName(from, to, longestPath);
        }

        return length is > 0 and < longestPath ? new string(buffer, 0, (int)length) : null;
    }

    /// <summary>Writes a path in the form that has no 260-character limit.</summary>
    public static string LongPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
}

using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>Tells ordinary files and folders from what only looks like one.</summary>
internal static class ItemKinds
{
    // Windows marks special items with these numbers. See "Reparse Point Tags" in its documentation.
    private const uint PointsElsewhere = 0x20000000;
    private const uint CloudTag = 0x9000001A;
    private const uint CloudTagMask = 0xFFFF0FFF;
    private const uint CompressedByWindows = 0x80000017;
    private const uint Deduplicated = 0x80000013;

    /// <summary>
    /// What an item is to the sync. Everything that is not certain to be an ordinary file or folder counts as a link, which is
    /// left alone.
    /// </summary>
    /// <param name="attributes">Its attributes.</param>
    /// <param name="tag">What kind of special item it is, or 0 for an ordinary one.</param>
    public static LocalKind Of(FileAttributes attributes, uint tag)
    {
        bool isPlain = tag is 0 or CompressedByWindows or Deduplicated || IsFromCloud(tag);
        return !isPlain || (tag & PointsElsewhere) != 0
            ? LocalKind.Link
            : attributes.HasFlag(FileAttributes.Directory) ? LocalKind.Folder : LocalKind.File;
    }

    /// <summary>Whether a program such as OneDrive, or this app, made an item what it is.</summary>
    public static bool IsFromCloud(uint tag) => (tag & CloudTagMask) == CloudTag;
}

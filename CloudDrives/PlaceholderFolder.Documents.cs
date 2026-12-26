using SeafileSync.Local;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>What locking documents needs to know about the folder, and what it does in it.</summary>
internal sealed partial class PlaceholderFolder : IDocumentFolder
{
    /// <summary>Raised when a folder turns out to have files that say who has a document open. They may be old.</summary>
    public event Action<string>? OwnerFilesSeen;

    public IReadOnlyList<string> FilesIn(string folder)
    {
        string target = FullPath(folder);

        try
        {
            return IsListedFolder(target) ? [.. ListedItem.In(target).Where(item => item.Kind == LocalKind.File).Select(item => item.Name)] : [];
        }
        catch (Exception e) when (IsExpected(e))
        {
            Failed("list", target, e);
            return [];
        }
    }

    public bool IsInUse(string relative)
    {
        try
        {
            using OpenedItem? item = OpenedItem.Open(FullPath(relative), Others.MayRead);
            return false;
        }
        catch (IOException e)
        {
            return FileHandles.IsInUse(e);
        }
    }

    public bool IsSent(string relative, SyncedItem item)
    {
        try
        {
            using OpenedItem? file = OpenedItem.Open(FullPath(relative), Others.MayRead);
            return file is { IsUnchanged: true } && file.Is(libraryId, item.Key) && file.Identity!.FileId == item.Entry.Id;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A file gets Windows' own read-only mark, which programs know and which anyone can take off again if this app is gone
    /// one day. Such a mark says nothing about what is in a folder, so folders get a rule instead.
    /// </remarks>
    public bool SetAccess(string relative, SyncedItem item, ItemAccess access)
    {
        string target = FullPath(relative);

        try
        {
            if (AttributesOf(target) is not { } attributes || attributes.HasFlag(FileAttributes.Directory) != item.IsFolder)
            {
                return false;
            }

            if (!item.IsFolder)
            {
                File.SetAttributes(target, access == ItemAccess.ReadOnly ? attributes | FileAttributes.ReadOnly : attributes & ~FileAttributes.ReadOnly);
                return true;
            }

            switch (access)
            {
                case ItemAccess.ReadOnly:
                    FolderProtection.RefuseChanges(target);
                    break;
                case ItemAccess.Writable:
                    FolderProtection.AllowChanges(target);
                    break;
                default:
                    FolderProtection.Clear(target);
                    break;
            }

            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("protect", target, e);
        }
    }
}

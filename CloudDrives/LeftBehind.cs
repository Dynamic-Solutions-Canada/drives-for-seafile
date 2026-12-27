using NLog;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>
/// Takes placeholders away together with everything below them, for a library or drive that is no longer shown. What
/// exists nowhere else stays, with the folders around it: files that were added or changed here, or moved here from
/// another library, and never sent. What was downloaded can stay as well.
/// </summary>
internal static class LeftBehind
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>Takes a file or folder away.</summary>
    /// <param name="fullPath">The file or folder. It may be gone already.</param>
    /// <param name="libraryId">The library it is in.</param>
    /// <param name="keepDownloaded">Whether files that are all here stay too.</param>
    /// <returns>True when nothing was left.</returns>
    public static bool Clear(string fullPath, string libraryId, bool keepDownloaded = false)
    {
        try
        {
            using OpenedItem? item = OpenedItem.Open(fullPath, Others.MayWrite, toDelete: true);

            if (item is null)
            {
                return true;
            }

            if (item.Identity is null)
            {
                return false;
            }

            return item.Attributes.HasFlag(FileAttributes.Directory) ? ClearFolder(fullPath, libraryId, item, keepDownloaded) : ClearFile(fullPath, libraryId, keepDownloaded);
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("An item could not be taken away: {0}", e.Message);
            return false;
        }
    }

    /// <summary>
    /// Takes away a folder that this app made and nobody ever opened, which has nothing in it. Does nothing for any other.
    /// </summary>
    public static bool ClearUnopened(string fullPath)
    {
        using OpenedItem? folder = OpenedItem.Open(fullPath, Others.MayWrite, toDelete: true);

        if (folder?.Identity is null || !folder.Attributes.HasFlag(FileAttributes.Directory | Placeholders.NotFullyHere))
        {
            return false;
        }

        folder.Delete();
        return true;
    }

    /// <summary>
    /// Makes what was left ordinary: nothing refuses changes any more because of a folder's rights or somebody's lock.
    /// Comes before Windows forgets the drive, because only until then it can be told what this app made read-only.
    /// </summary>
    public static void Release(string folder)
    {
        FolderProtection.Clear(folder);

        foreach (ListedItem item in ListedItem.In(folder))
        {
            string path = Path.Combine(folder, item.Name);

            try
            {
                if (item.Kind == LocalKind.Folder && item.IsFullyHere)
                {
                    Release(path);
                }
                else if (item is { Kind: LocalKind.File, IsPlaceholder: true } && item.Attributes.HasFlag(FileAttributes.ReadOnly))
                {
                    File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
                }
            }
            catch (Exception e) when (PlaceholderFolder.IsExpected(e))
            {
                Logger.Info("Something that was left could not be made ordinary: {0}", e.Message);
            }
        }
    }

    /// <summary>
    /// Finds what can go once everything that is only online is gone: files that are as the server has them, and folders
    /// with nothing else in them. Comes before Windows forgets the drive, because after that nothing tells them from files
    /// that were never sent.
    /// </summary>
    /// <param name="fullPath">The file or folder to look at.</param>
    /// <param name="libraryId">The library it is in.</param>
    /// <returns>The largest such folders, and the files outside them. Only the path itself when all of it can go.</returns>
    public static IReadOnlyList<string> FindDownloaded(string fullPath, string libraryId)
    {
        List<string> found = [];

        if (CollectDownloaded(fullPath, libraryId, found))
        {
            return [fullPath];
        }

        return found;
    }

    /// <param name="fullPath">The file or folder.</param>
    /// <param name="libraryId">The library it is in.</param>
    /// <param name="found">Takes the parts that can go when not all of it can.</param>
    /// <returns>True when all of it can go.</returns>
    private static bool CollectDownloaded(string fullPath, string libraryId, List<string> found)
    {
        try
        {
            using OpenedItem? item = OpenedItem.Open(fullPath, Others.MayWrite);

            if (item?.Identity is not { } identity || item.Attributes.HasFlag(Placeholders.NotFullyHere))
            {
                return false;
            }

            if (!item.Attributes.HasFlag(FileAttributes.Directory))
            {
                return item.IsUnchanged && identity.LibraryId == libraryId;
            }

            List<string> below = [];
            bool isAll = true;

            foreach (ListedItem child in ListedItem.In(fullPath))
            {
                // Leftovers go with their folder and are no reason to keep it.
                if (child.Kind == LocalKind.File && LocalNames.IsLeftover(child.Name))
                {
                    continue;
                }

                string path = Path.Combine(fullPath, child.Name);

                if (CollectDownloaded(path, libraryId, below))
                {
                    below.Add(path);
                }
                else
                {
                    isAll = false;
                }
            }

            if (!isAll)
            {
                found.AddRange(below);
            }

            return isAll;
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("An item could not be looked at and stays: {0}", e.Message);
            return false;
        }
    }

    private static bool ClearFile(string fullPath, string libraryId, bool keepDownloaded)
    {
        // Opened anew, so that nobody can write to it between the check and the deletion.
        using OpenedItem? item = OpenedItem.Open(fullPath, Others.MayRead, toDelete: true);

        if (item is not null && !(item.IsUnchanged && item.Identity?.LibraryId == libraryId))
        {
            return false;
        }

        if (keepDownloaded && item?.Attributes.HasFlag(Placeholders.NotFullyHere) == false)
        {
            return false;
        }

        item?.Delete();
        return true;
    }

    private static bool ClearFolder(string fullPath, string libraryId, OpenedItem folder, bool keepDownloaded)
    {
        // One that was never listed is empty, unless something was moved into it. Looking would make Windows ask for the
        // rest of its contents, so that has to end first.
        if (folder.Attributes.HasFlag(Placeholders.NotFullyHere))
        {
            if (TryDelete(folder))
            {
                return true;
            }

            folder.MarkListed();
        }

        List<ListedItem> left = [.. ListedItem.In(fullPath).Where(item => !Clear(Path.Combine(fullPath, item.Name), libraryId, keepDownloaded))];

        if (left.Exists(item => item.Kind != LocalKind.File || !LocalNames.IsLeftover(item.Name)))
        {
            return false;
        }

        foreach (ListedItem item in left)
        {
            using OpenedItem? file = OpenedItem.Open(Path.Combine(fullPath, item.Name), Others.MayRead, toDelete: true);
            file?.Delete();
        }

        folder.Delete();
        return true;
    }

    /// <returns>False when there is something in the folder.</returns>
    private static bool TryDelete(OpenedItem folder)
    {
        const int notEmpty = 145;

        try
        {
            folder.Delete();
            return true;
        }
        catch (IOException e) when ((e.HResult & 0xFFFF) == notEmpty)
        {
            return false;
        }
    }
}

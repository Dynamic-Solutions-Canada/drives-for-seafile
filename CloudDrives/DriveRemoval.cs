using NLog;
using SeafileSync.Local;
using Windows.Win32.Foundation;

namespace CloudDrives;

/// <summary>
/// Takes drives and libraries away again. Files that were added or changed here and never sent stay in the drive's
/// folder, which is an ordinary folder from then on.
/// </summary>
internal static class DriveRemoval
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>
    /// Takes a drive away that is not mounted, together with everything it showed. If files are left in its folder that were
    /// never sent, the folder is remembered, so that the drive gets it back and sends them when it is turned on again.
    /// </summary>
    /// <param name="accountId">The account it belongs to.</param>
    /// <param name="key">Which of the account's drives it is.</param>
    /// <param name="state">What is remembered about the account.</param>
    /// <param name="keepDownloaded">Whether files that were downloaded stay as well, as ordinary files.</param>
    public static void Remove(string accountId, string key, StateDatabase state, bool keepDownloaded = false)
    {
        string id = SyncRoots.IdFor(accountId, key);

        string? folder = state.GetDriveFolder(key);

        if (SyncRoots.GetAll().FirstOrDefault(root => root.Id == id) is { } registered)
        {
            folder = registered.Folder;
            Remove(registered, keepDownloaded);
        }

        state.RemoveMirrors(key);

        if (folder is not null && Directory.Exists(folder))
        {
            state.SaveDriveFolder(key, folder);
        }
    }

    /// <summary>
    /// Takes away the folder of a library that is not opened any more. Also fine for a folder that belongs to none, which
    /// stays as it is.
    /// </summary>
    /// <param name="path">The folder.</param>
    /// <param name="keepDownloaded">Whether files that were downloaded stay as well, as ordinary files.</param>
    public static void RemoveLibrary(string path, bool keepDownloaded = false)
    {
        try
        {
            if (Directory.Exists(path))
            {
                FolderProtection.Clear(path);

                if (!LeftBehind.Clear(path, LibraryOf(path), keepDownloaded))
                {
                    LeftBehind.Release(path);
                    Logger.Info("A library was taken away and files stayed. Asked for: {0}", keepDownloaded);
                }
            }
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Warn(e, "Part of a removed library's folder is still in use");
        }
    }

    /// <summary>The library that a folder in a drive belongs to, or nothing for one that belongs to none.</summary>
    private static string LibraryOf(string path)
    {
        using OpenedItem? folder = OpenedItem.Open(path, Others.MayWrite);
        return folder?.Identity is { Key: SyncedTree.Top } identity ? identity.LibraryId : string.Empty;
    }

    /// <summary>Whether Windows lets anyone look into a drive that is not connected.</summary>
    private static bool CanBeListed(string folder)
    {
        try
        {
            ListedItem.In(folder);
            return true;
        }
        catch (IOException e) when (FileHandles.Code(e) == (int)WIN32_ERROR.ERROR_CLOUD_FILE_PROVIDER_NOT_RUNNING)
        {
            return false;
        }
    }

    private static void Remove(RegisteredRoot registered, bool keepDownloaded)
    {
        if (Directory.Exists(registered.Folder))
        {
            // Windows refuses to list a drive that was registered and never connected, as when the app was stopped in between.
            using DriveConnection? connection = CanBeListed(registered.Folder) ? null : DriveConnection.Open(registered.Folder, NoContents.Instance);

            foreach (string library in Directory.EnumerateDirectories(registered.Folder).ToArray())
            {
                RemoveLibrary(library, keepDownloaded);
            }
        }

        SyncRoots.Unregister(registered.Id);

        if (Directory.Exists(registered.Folder))
        {
            FolderProtection.Clear(registered.Folder);

            if (ListedItem.In(registered.Folder).Count == 0)
            {
                Directory.Delete(registered.Folder);
            }
        }
    }
}

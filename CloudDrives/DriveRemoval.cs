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
    /// <param name="downloaded">What happens to files that were downloaded.</param>
    public static void Remove(string accountId, string key, StateDatabase state, DownloadedFiles downloaded = DownloadedFiles.Delete)
    {
        string id = SyncRoots.IdFor(accountId, key);

        string? folder = state.GetDriveFolder(key);

        if (SyncRoots.GetAll().FirstOrDefault(root => root.Id == id) is { } registered)
        {
            folder = registered.Folder;
            Remove(registered, downloaded);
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

    /// <summary>
    /// Drops what is only online in a library, and finds what of the rest can go to the recycle bin. Nothing of a library
    /// that cannot be looked through goes there. That must not keep the other libraries, or the drive, from being taken away.
    /// </summary>
    private static IReadOnlyList<Recyclable> FindToRecycle(string path)
    {
        try
        {
            string libraryId = LibraryOf(path);
            FolderProtection.Clear(path);

            if (LeftBehind.Clear(path, libraryId, keepDownloaded: true))
            {
                return [];
            }

            // Looked at before the check, so that whatever changes from here on is noticed by one of the two.
            FolderContents before = FolderContents.Of(path);
            return [.. LeftBehind.FindDownloaded(path, libraryId).Select(found => new Recyclable(found, before.Below(found)))];
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Warn(e, "A removed library could not be looked through, so what is left of it stays");
            return [];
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

    /// <summary>Something that is to go to the recycle bin once Windows no longer knows the drive.</summary>
    /// <param name="Path">The file or folder.</param>
    /// <param name="Contents">What it held when it was found to be the same as on the server.</param>
    private sealed record Recyclable(string Path, FolderContents Contents)
    {
        /// <summary>
        /// Whether nobody changed or added anything since. People can go on working in a drive while it is taken away, and
        /// what they save then is nowhere else.
        /// </summary>
        public bool IsAsBefore()
        {
            try
            {
                bool isSame = FolderContents.Of(Path).IsSameAs(Contents);

                if (!isSame)
                {
                    Logger.Info("Something was changed while its drive was taken away, and stays");
                }

                return isSame;
            }
            catch (Exception e) when (PlaceholderFolder.IsExpected(e))
            {
                Logger.Info("Something could not be looked at again, and stays: {0}", e.Message);
                return false;
            }
        }
    }

    private static void Remove(RegisteredRoot registered, DownloadedFiles downloaded)
    {
        List<Recyclable> toRecycle = [];

        if (Directory.Exists(registered.Folder))
        {
            // Windows refuses to list a drive that was registered and never connected, as when the app was stopped in between.
            using DriveConnection? connection = CanBeListed(registered.Folder) ? null : DriveConnection.Open(registered.Folder, NoContents.Instance);

            foreach (string library in HolderFolders.LibraryFoldersIn(registered.Folder).Select(found => Path.Combine(registered.Folder, found.Place)))
            {
                if (downloaded == DownloadedFiles.Recycle)
                {
                    toRecycle.AddRange(FindToRecycle(library));
                }

                RemoveLibrary(library, keepDownloaded: downloaded != DownloadedFiles.Delete);
            }

            HolderFolders.ClearEmpty(registered.Folder);
        }

        SyncRoots.Unregister(registered.Id);

        // Only now are they ordinary files. If the app is stopped before this, or the bin refuses them, they stay in the
        // drive's old folder, and the app says so.
        RecycleBin.Take([.. toRecycle.Where(item => item.IsAsBefore()).Select(item => item.Path)]);

        if (Directory.Exists(registered.Folder))
        {
            // Those that still hold something keep their rule, by which the drive knows them when it gets its folder back.
            HolderFolders.ClearEmpty(registered.Folder);
            FolderProtection.Clear(registered.Folder);

            if (ListedItem.In(registered.Folder).Count == 0)
            {
                Directory.Delete(registered.Folder);
            }
        }
    }
}

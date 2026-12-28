using NLog;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>
/// The folders in a drive that belong to no library and only hold those that others shared: "Shared with me", and in it one
/// for each person. This app makes them when something is shared, and takes them away once they are empty.
/// </summary>
/// <remarks>
/// They must never be taken for a folder that someone made, because that would become a new library with everything in it. So
/// each is known by what Windows keeps with it for this app. When Windows forgot the drive that is gone, and then the rule
/// tells that keeps people from adding anything to it: it outlasts the drive.
/// </remarks>
internal static class HolderFolders
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>Whether a folder is one of these.</summary>
    /// <param name="fullPath">The folder. Fine when there is none.</param>
    /// <exception cref="IOException">Windows does not let anyone look at it now.</exception>
    public static bool IsHolder(string fullPath)
    {
        using OpenedItem? item = OpenedItem.Open(fullPath, Others.MayWrite);

        if (item is null || !item.Attributes.HasFlag(FileAttributes.Directory))
        {
            return false;
        }

        return item.IsPlaceholder ? item.Identity?.IsHolder == true : IsHolderByRule(fullPath);
    }

    /// <inheritdoc cref="IsHolder(string)"/>
    /// <param name="listed">The same folder as it was listed, which saves opening one that Windows keeps nothing with.</param>
    /// <param name="fullPath">The folder.</param>
    public static bool IsHolder(string fullPath, ListedItem listed) => listed.IsPlaceholder ? IsHolder(fullPath) : IsHolderByRule(fullPath);

    /// <summary>
    /// Lists the folders in a drive that a library could be in: those directly in it, and those in the folders that hold
    /// libraries. Those themselves are not among them. One that cannot be looked at now is listed as if it were none.
    /// </summary>
    /// <param name="drive">The drive's folder.</param>
    /// <returns>Each folder, and its place as <see cref="LibraryPlaces"/> has it.</returns>
    public static IReadOnlyList<(string Place, ListedItem Item)> LibraryFoldersIn(string drive)
    {
        List<(string, ListedItem)> found = [];
        Walk(drive, string.Empty, (place, item) => found.Add((place, item)), _ => { });
        return found;
    }

    /// <summary>Makes sure that a folder for libraries is there, together with the one around it.</summary>
    /// <param name="drive">The drive's folder.</param>
    /// <param name="place">Its place. Nothing happens for the drive itself.</param>
    /// <returns>False when something else has its name.</returns>
    /// <exception cref="IOException">Windows refused.</exception>
    public static bool Ensure(string drive, string place)
    {
        if (place.Length == 0)
        {
            return true;
        }

        string around = LibraryPlaces.FolderOf(place);

        if (!Ensure(drive, around))
        {
            return false;
        }

        string path = Path.Combine(drive, place);

        if (PlaceholderFolder.AttributesOf(path) is null)
        {
            Placeholders.CreateFolder(Path.Combine(drive, around), LibraryPlaces.NameOf(place), PlaceholderIdentity.Holder);
        }
        else if (!IsHolder(path))
        {
            Logger.Info("Something else has the name of a folder for shared libraries");
            return false;
        }

        using (OpenedItem? item = OpenedItem.Open(path, Others.MayWrite))
        {
            // One that outlasted its drive is an ordinary folder until here.
            if (item is { Identity: null })
            {
                item.Become(PlaceholderIdentity.Holder, isSame: true);
            }

            // Windows would otherwise ask what is in it, and the server knows nothing about it.
            if (item?.Attributes.HasFlag(Placeholders.NotFullyHere) == true)
            {
                item.MarkListed();
            }
        }

        FolderProtection.RefuseNewItems(path, foldersToo: true);
        return true;
    }

    /// <summary>Takes away those that hold nothing any more. One that is in use stays until the next time.</summary>
    public static void ClearEmpty(string drive)
    {
        List<string> holders = [];
        Walk(drive, string.Empty, (_, _) => { }, holders.Add);

        // Each is listed before those in it.
        foreach (string place in Enumerable.Reverse(holders))
        {
            string path = Path.Combine(drive, place);

            try
            {
                if (ListedItem.In(path).Count == 0)
                {
                    using OpenedItem? item = OpenedItem.Open(path, Others.MayWrite, toDelete: true);
                    item?.Delete();
                }
            }
            catch (Exception e) when (PlaceholderFolder.IsExpected(e))
            {
                Logger.Info("An empty folder for shared libraries could not be taken away: {0}", e.Message);
            }
        }
    }

    private static void Walk(string drive, string around, Action<string, ListedItem> onFolder, Action<string> onHolder)
    {
        foreach (ListedItem item in ListedItem.In(Path.Combine(drive, around)).Where(item => item.Kind == LocalKind.Folder))
        {
            string place = around.Length == 0 ? item.Name : around + LibraryPlaces.Separator + item.Name;

            if (!IsKnownHolder(Path.Combine(drive, place), item))
            {
                onFolder(place, item);
                continue;
            }

            onHolder(place);

            try
            {
                Walk(drive, place, onFolder, onHolder);
            }
            catch (Exception e) when (PlaceholderFolder.IsExpected(e))
            {
                // One that cannot be listed now says nothing about the rest of the drive.
                Logger.Info("A folder for shared libraries could not be listed: {0}", e.Message);
            }
        }
    }

    private static bool IsHolderByRule(string path)
    {
        try
        {
            return FolderProtection.RefusesNewItems(path);
        }
        catch (UnauthorizedAccessException)
        {
            // Whoever may not even see the rules of a folder did not get it from this app.
            return false;
        }
    }

    private static bool IsKnownHolder(string path, ListedItem item)
    {
        try
        {
            return IsHolder(path, item);
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            return false;
        }
    }
}

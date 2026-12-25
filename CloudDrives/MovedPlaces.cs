using NLog;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>Looks at the folders in a drive for what came from another library.</summary>
/// <param name="drive">The drive's folder.</param>
internal sealed class MovedPlaces(string drive) : IMovedPlaces
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <inheritdoc/>
    public IReadOnlyList<MovedItem>? Look(string place)
    {
        string folder = Path.Combine(drive, place);
        List<MovedItem> found = [];

        try
        {
            if (PlaceholderFolder.AttributesOf(folder) is null)
            {
                return found;
            }

            PlaceholderIdentity? own = OriginOf(folder);

            if (own is { Key: not SyncedTree.Top })
            {
                found.Add(new MovedItem(folder, own.LibraryId, own.Key));
            }

            Walk(folder, own?.Key == SyncedTree.Top ? own.LibraryId : string.Empty, found);
            return found;
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("A library could not be looked through for what was moved there: {0}", e.Message);
            return null;
        }
    }

    /// <inheritdoc/>
    public bool IsUnchanged(MovedItem item)
    {
        try
        {
            return OriginOf(item.Path) is { } now && now.LibraryId == item.LibraryId && now.Key == item.Key;
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            return false;
        }
    }

    /// <summary>Looks through a folder for what is from another library than its own.</summary>
    private static void Walk(string folder, string ownLibraryId, List<MovedItem> found)
    {
        // Folders that nobody opened as well: things can be moved into those too.
        foreach (ListedItem item in ListedItem.In(folder).Where(item => item.Kind != LocalKind.Link))
        {
            string path = Path.Combine(folder, item.Name);

            // Windows takes its mark off everything that is moved, so a file that has it never was. That leaves few to open.
            if (item.IsPlaceholder && (item.IsFolder || !item.IsInSync) && OriginOf(path) is { } from && from.LibraryId != ownLibraryId)
            {
                found.Add(new MovedItem(path, from.LibraryId, from.Key));
            }

            if (item.IsFolder)
            {
                Walk(path, ownLibraryId, found);
            }
        }
    }

    private static PlaceholderIdentity? OriginOf(string path)
    {
        using OpenedItem? item = OpenedItem.Open(path, Others.MayWrite);
        return item?.Identity;
    }
}

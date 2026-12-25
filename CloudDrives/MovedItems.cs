using System.Collections.Concurrent;
using NLog;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>
/// Finds what was moved from one library in a drive to another and is not on the server there yet. Until it is, the
/// library it came from has the only copy on the server, which must not be deleted.
/// </summary>
/// <remarks>
/// What was moved still says which library it is from, so it is found by looking, also when it was moved while the app was
/// not running. Looking takes a while in a large library. So each is looked through once after a start, and again only when
/// something was moved there.
/// </remarks>
/// <param name="drive">The drive's folder.</param>
internal sealed class MovedItems(string drive)
{
    /// <summary>How long something may take to arrive once it is allowed to move. Within a drive that is quick.</summary>
    private static readonly TimeSpan OnTheWay = TimeSpan.FromSeconds(10);

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>The folders directly in the drive that may have something from another library in them.</summary>
    private readonly ConcurrentDictionary<string, Place> _places = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Notes that a folder directly in the drive may have, or is about to get, something from another library.</summary>
    /// <param name="place">The folder's name.</param>
    public void Expect(string place) => _places[place] = new Place(Environment.TickCount64, null);

    /// <summary>Finds what was moved away from a library and is still to be sent.</summary>
    /// <param name="libraryId">The library.</param>
    /// <returns>Its keys there. Null when some place cannot be looked through now.</returns>
    public IReadOnlyCollection<long>? FindFrom(string libraryId)
    {
        List<long> keys = [];

        foreach ((string name, Place place) in _places)
        {
            try
            {
                IReadOnlyList<Moved> found = LookIn(name, place);
                keys.AddRange(found.Where(moved => moved.From.LibraryId == libraryId).Select(moved => moved.From.Key));
            }
            catch (Exception e) when (PlaceholderFolder.IsExpected(e))
            {
                Logger.Info("A library could not be looked through for what was moved there: {0}", e.Message);
                return null;
            }
        }

        return keys;
    }

    private IReadOnlyList<Moved> LookIn(string name, Place place)
    {
        // What was found before is looked at first. Only once all of that was sent is everything looked through again.
        List<Moved> found = [.. (place.Found ?? []).Where(moved => OriginOf(moved.Path) == moved.From)];

        if (found.Count > 0)
        {
            return found;
        }

        string folder = Path.Combine(drive, name);

        if (PlaceholderFolder.AttributesOf(folder) is not null)
        {
            PlaceholderIdentity? own = OriginOf(folder);

            if (own is { Key: not SyncedTree.Top })
            {
                found.Add(new Moved(folder, own));
            }

            Walk(folder, own?.Key == SyncedTree.Top ? own.LibraryId : string.Empty, found);
        }

        if (found.Count > 0)
        {
            _places.TryUpdate(name, place with { Found = found }, place);
        }
        else if (Environment.TickCount64 - place.Since > OnTheWay.TotalMilliseconds)
        {
            // Not when something was expected there again meanwhile, because then this is another place by now.
            _places.TryRemove(KeyValuePair.Create(name, place));
        }

        return found;
    }

    /// <summary>Looks through a folder for what is from another library than its own.</summary>
    private static void Walk(string folder, string ownLibraryId, List<Moved> found)
    {
        // Folders that nobody opened as well: things can be moved into those too.
        foreach (ListedItem item in ListedItem.In(folder).Where(item => item.Kind != LocalKind.Link))
        {
            string path = Path.Combine(folder, item.Name);

            // Windows takes its mark off everything that is moved, so a file that has it never was. That leaves few to open.
            if (item.IsPlaceholder && (item.IsFolder || !item.IsInSync) && OriginOf(path) is { } from && from.LibraryId != ownLibraryId)
            {
                found.Add(new Moved(path, from));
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

    /// <summary>Something that says it is from another library than the one it is in.</summary>
    private sealed record Moved(string Path, PlaceholderIdentity From);

    /// <param name="Since">When something was last expected there.</param>
    /// <param name="Found">What was found there. Null before it was looked through.</param>
    private sealed record Place(long Since, IReadOnlyList<Moved>? Found);
}

using System.Collections.Concurrent;
using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>Something that says it is from another library than the one it is in.</summary>
/// <param name="Path">Where it is.</param>
/// <param name="LibraryId">The library it is from.</param>
/// <param name="Key">The key it had there.</param>
public sealed record MovedItem(string Path, string LibraryId, long Key);

/// <summary>Looks at the libraries' folders in a drive, and at those that are no library yet, for <see cref="MovedItems"/>.</summary>
public interface IMovedPlaces
{
    /// <summary>Looks through a whole folder for what is from another library than its own.</summary>
    /// <param name="place">Where the folder is in the drive. For most that is a name alone.</param>
    /// <returns>Null when it cannot be looked through now. Empty when there is no such folder.</returns>
    IReadOnlyList<MovedItem>? Look(string place);

    /// <summary>Whether something that was found is still in that place and from that library. False when that is not certain.</summary>
    /// <param name="item">What was found.</param>
    bool IsUnchanged(MovedItem item);
}

/// <summary>
/// Finds what was moved from one library in a drive to another and is not on the server there yet. Until it is, the
/// library it came from has the only copy on the server, which must not be deleted.
/// </summary>
/// <remarks>
/// What was moved still says which library it is from, so it is found by looking, also when it was moved while the app was
/// not running. Looking takes a while in a large library, so what was found is remembered. That may only be relied on while
/// nothing can be missing from it: once nothing more is on its way, and for as long as all of it is still where it was.
/// </remarks>
/// <param name="places">Looks at the folders in the drive.</param>
/// <param name="clock">The clock.</param>
public sealed class MovedItems(IMovedPlaces places, TimeProvider? clock = null)
{
    /// <summary>How long something may take to arrive once it is allowed to move. Within a drive that is quick.</summary>
    public static readonly TimeSpan OnTheWay = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The libraries' folders, and those that are no library yet, that may have something from another library in them.</summary>
    private readonly ConcurrentDictionary<string, Place> _places = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Notes that a library's folder, or one that is no library yet, may have, or is about to get, something from another library.</summary>
    /// <param name="place">Where the folder is in the drive. For most that is a name alone.</param>
    public void Expect(string place) => _places[place] = new Place(_clock.GetTimestamp(), null, null);

    /// <summary>
    /// Notes that something in a folder is about to get another name or place in it. If it is still to be sent, it could be
    /// missed by a look that is going on: gone from one part, and not yet in the other.
    /// </summary>
    /// <param name="place">Where the folder is in the drive. Nothing happens when nothing is expected there.</param>
    public void Stir(string place)
    {
        while (_places.TryGetValue(place, out Place? known)
            && !_places.TryUpdate(place, known with { Stirred = _clock.GetTimestamp() }, known))
        {
        }
    }

    /// <summary>Finds what was moved away from a library and is still to be sent.</summary>
    /// <param name="libraryId">The library.</param>
    /// <returns>Its keys there. Null when some place cannot be looked through now.</returns>
    public IReadOnlyCollection<long>? FindFrom(string libraryId)
    {
        List<long> keys = [];

        foreach ((string name, Place place) in _places)
        {
            if (LookIn(name, place) is not { } found)
            {
                return null;
            }

            keys.AddRange(found.Where(moved => moved.LibraryId == libraryId).Select(moved => moved.Key));
        }

        return keys;
    }

    private IReadOnlyList<MovedItem>? LookIn(string name, Place place)
    {
        // If one of them was sent, renamed or moved on, the others say nothing about where that one is now.
        if (place.Found is { } known && known.All(places.IsUnchanged))
        {
            return known;
        }

        // Asked before looking. What is still on its way can arrive in a part that was looked at already.
        bool isSettled = _clock.GetElapsedTime(place.Since) > OnTheWay;

        if (places.Look(name) is not { } found)
        {
            return null;
        }

        // A rename that was allowed just before can have hidden something from this look, but not from the next one as well.
        if (place.Stirred is { } stirred && _clock.GetElapsedTime(stirred) <= OnTheWay)
        {
            if (places.Look(name) is not { } again)
            {
                return null;
            }

            found = [.. found.Union(again)];
        }

        // One that was allowed since then can have done so in either.
        if (_places.TryGetValue(name, out Place? now) && now.Stirred != place.Stirred)
        {
            return null;
        }

        // Neither changes anything when something was expected there again meanwhile, because then this is another place by now.
        if (isSettled && found.Count > 0)
        {
            _places.TryUpdate(name, place with { Found = found }, place);
        }
        else if (isSettled)
        {
            _places.TryRemove(KeyValuePair.Create(name, place));
        }

        return found;
    }

    /// <param name="Since">When something was last expected there.</param>
    /// <param name="Found">What was found there once nothing more was on its way. Null before that.</param>
    /// <param name="Stirred">When something in it was last about to be renamed or moved. Null when that never was.</param>
    private sealed record Place(long Since, IReadOnlyList<MovedItem>? Found, long? Stirred);
}

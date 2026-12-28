using SeafileSync.Web;

namespace SeafileSync.Local;

/// <summary>What the folders around shared libraries are called, in the person's language.</summary>
/// <param name="Shared">The folder that holds them all, "Shared with me".</param>
/// <param name="Everyone">The folder in it for libraries that are shared with everyone on the server.</param>
public sealed record SharedFolderNames(string Shared, string Everyone);

/// <summary>
/// Chooses where in a drive each library is. Most are directly in it. What other people shared with the account is in the
/// main drive as well, under "Shared with me" and the name of who shared it, so that two people's "Documents" are told apart.
/// </summary>
/// <remarks>
/// A place is the path of a library's folder from the drive on, with backslashes. The folders around it hold libraries and
/// nothing else, whoever they are named after, so nothing depends on which person a folder was made for.
/// </remarks>
public static class LibraryPlaces
{
    public const char Separator = '\\';

    /// <summary>The place of the folder that a library's folder is in. Empty for one directly in the drive.</summary>
    public static string FolderOf(string place) => place.LastIndexOf(Separator) is >= 0 and int end ? place[..end] : string.Empty;

    /// <summary>The name of a library's folder without the folders around it.</summary>
    public static string NameOf(string place) => place[(place.LastIndexOf(Separator) + 1)..];

    /// <summary>
    /// Gives every library a place of its own. It keeps the one it had for as long as that fits its name and who shared it.
    /// </summary>
    /// <param name="libraries">The drive's libraries, each one once.</param>
    /// <param name="previous">
    /// The places in use now, by library ID, also those of libraries that are not in the drive any more. See
    /// <see cref="FolderNames.Assign"/>.
    /// </param>
    /// <param name="loose">Names of folders directly in the drive that belong to no library yet.</param>
    /// <param name="names">What the folders around shared libraries are called.</param>
    /// <returns>Places by library ID.</returns>
    public static IReadOnlyDictionary<string, string> Assign(
        IReadOnlyCollection<Library> libraries,
        IReadOnlyDictionary<string, string> previous,
        IEnumerable<string> loose,
        SharedFolderNames names)
    {
        Library[] direct = [.. libraries.Where(library => !IsShared(library))];
        Library[] shared = [.. libraries.Where(IsShared)];
        Dictionary<string, string> places = new(FolderNames.Assign(direct, NamesIn(string.Empty, previous)));

        if (shared.Length == 0)
        {
            return places;
        }

        // A library or folder of the person's own keeps the name "Shared with me", and the folder made here gets another.
        HashSet<string> own = [.. direct.Select(library => library.Id)];
        IEnumerable<string> left = NamesIn(string.Empty, previous).Where(folder => !own.Contains(folder.Key)).Select(folder => folder.Value);
        string around = FreeName(LocalNames.ToFolderName(names.Shared), new([.. places.Values, .. left, .. loose], StringComparer.OrdinalIgnoreCase));
        IReadOnlyDictionary<string, string> sharers = NameSharers(shared, names.Everyone);

        foreach (IGrouping<string, Library> group in shared.GroupBy(library => around + Separator + sharers[library.Id], StringComparer.OrdinalIgnoreCase))
        {
            foreach ((string id, string name) in FolderNames.Assign([.. group], NamesIn(group.Key, previous)))
            {
                places[id] = group.Key + Separator + name;
            }
        }

        return places;
    }

    private static bool IsShared(Library library) => library.Kind is LibraryKind.SharedWithMe or LibraryKind.SharedWithAll;

    /// <summary>The names of the folders that are directly in one place, by library ID.</summary>
    private static Dictionary<string, string> NamesIn(string folder, IReadOnlyDictionary<string, string> places) => places
        .Where(place => FolderOf(place.Value).Equals(folder, StringComparison.OrdinalIgnoreCase))
        .ToDictionary(place => place.Key, place => NameOf(place.Value));

    private static string FreeName(string plain, HashSet<string> taken)
    {
        string name = plain;

        for (int number = 2; taken.Contains(name); number++)
        {
            name = $"{plain} ({number})";
        }

        return name;
    }

    /// <summary>
    /// Names the folder for each library's sharer, by library ID. People with the same name get their address added. A
    /// department has none, so it can share a folder with a person of its name, which does no harm.
    /// </summary>
    private static Dictionary<string, string> NameSharers(IReadOnlyCollection<Library> shared, string everyone)
    {
        string all = LocalNames.ToFolderName(everyone);
        Dictionary<string, Library> people = shared
            .Where(library => library.Kind == LibraryKind.SharedWithMe)
            .GroupBy(library => library.Owner, StringComparer.Ordinal)
            .ToDictionary(libraries => libraries.Key, libraries => libraries.First());

        ILookup<string, string> namesakes = people.Values
            .Select(library => LocalNames.ToFolderName(library.SharerName))
            .Append(all)
            .ToLookup(name => name, StringComparer.OrdinalIgnoreCase);

        return shared.ToDictionary(library => library.Id, library => library.Kind == LibraryKind.SharedWithAll ? all : NameOfPerson(people[library.Owner]));

        string NameOfPerson(Library library)
        {
            string plain = LocalNames.ToFolderName(library.SharerName);
            return namesakes[plain].Count() > 1 && library.OwnerEmail.Length > 0 ? LocalNames.ToFolderName($"{library.SharerName} ({library.OwnerEmail})") : plain;
        }
    }
}

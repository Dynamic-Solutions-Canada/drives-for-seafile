using SeafileSync.Web;

namespace SeafileSync.Local;

/// <summary>Chooses the folder each library gets inside a drive.</summary>
public static class FolderNames
{
    /// <summary>
    /// Gives every library a folder name of its own. A library keeps the name it had unless it was renamed on the
    /// server, so a second library with the same name never moves the first one's folder.
    /// </summary>
    /// <param name="libraries">The drive's libraries.</param>
    /// <param name="previous">
    /// The folder names in use now, by library ID. Those of libraries that are not in the drive stay theirs: files in there
    /// that were never sent belong to that library, and not to a new one of the same name.
    /// </param>
    /// <returns>Folder names by library ID.</returns>
    public static IReadOnlyDictionary<string, string> Assign(
        IReadOnlyCollection<Library> libraries,
        IReadOnlyDictionary<string, string> previous)
    {
        Dictionary<string, string> assigned = [];
        HashSet<string> shown = [.. libraries.Select(library => library.Id)];
        HashSet<string> taken = new(previous.Where(folder => !shown.Contains(folder.Key)).Select(folder => folder.Value), StringComparer.OrdinalIgnoreCase);

        // Names that still fit come first, so that newcomers have to work around them and not the other way round.
        foreach (Library library in libraries)
        {
            if (previous.TryGetValue(library.Id, out string? current) && StillFits(library, current) && taken.Add(current))
            {
                assigned[library.Id] = current;
            }
        }

        foreach (Library library in libraries.Where(library => !assigned.ContainsKey(library.Id)).OrderBy(library => library.Id, StringComparer.Ordinal))
        {
            string name = FreeName(library, taken);
            taken.Add(name);
            assigned[library.Id] = name;
        }

        return assigned;
    }

    /// <summary>True when a folder name is the library's own name, or that name made distinct by its ID.</summary>
    private static bool StillFits(Library library, string folderName)
    {
        string plain = LocalNames.ToFolderName(library.Name);
        return folderName == plain || folderName == Distinct(plain, library.Id);
    }

    private static string FreeName(Library library, HashSet<string> taken)
    {
        string plain = LocalNames.ToFolderName(library.Name);

        if (!taken.Contains(plain))
        {
            return plain;
        }

        string distinct = Distinct(plain, library.Id);
        return taken.Contains(distinct) ? $"{plain} ({library.Id})" : distinct;
    }

    /// <summary>Adds the start of the library's ID, which never changes, unlike a count or an owner's name.</summary>
    private static string Distinct(string name, string libraryId) => $"{name} ({libraryId[..4]})";
}

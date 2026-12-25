using SeafileSync.Local;
using SeafileSync.Objects;

namespace SeafileSync.Trees;

/// <summary>Something on the server that cannot be shown on this computer, and why.</summary>
/// <param name="Folder">The folder it is in, as a path inside the library. Empty for the top.</param>
/// <param name="Name">Its name on the server.</param>
/// <param name="Problem">Why it cannot be shown.</param>
public sealed record HiddenItem(string Folder, string Name, NameProblem Problem);

/// <summary>
/// A server folder as Windows can show it. Every part of the app looks at folders through this, so an item that
/// cannot be shown is left out everywhere in the same way, and is never mistaken for one that was deleted.
/// </summary>
public sealed class FolderView
{
    private FolderView(Dictionary<string, FolderEntry> items, IReadOnlyList<HiddenItem> hidden)
    {
        Items = items;
        Hidden = hidden;
    }

    /// <summary>The items by name. Looking one up ignores capital letters, as Windows does.</summary>
    public IReadOnlyDictionary<string, FolderEntry> Items { get; }

    /// <summary>The items left out, to be listed for the person.</summary>
    public IReadOnlyList<HiddenItem> Hidden { get; }

    /// <param name="folder">The folder's path inside the library.</param>
    /// <param name="contents">What the server says is in it.</param>
    public static FolderView Of(string folder, FolderObject contents)
    {
        Dictionary<string, FolderEntry> items = new(contents.Entries.Count, StringComparer.OrdinalIgnoreCase);
        List<HiddenItem> hidden = [];

        // A fixed order decides which of two names that differ only in case is shown, so that every look agrees.
        foreach (FolderEntry entry in contents.Entries.OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            if (!entry.IsFolder && LocalNames.IsPerComputerFile(entry.Name))
            {
                continue;
            }

            NameProblem problem = LocalNames.Check(entry.Name);

            if (problem == NameProblem.None && !items.TryAdd(entry.Name, entry))
            {
                problem = NameProblem.DiffersOnlyInCase;
            }

            if (problem != NameProblem.None)
            {
                hidden.Add(new HiddenItem(folder, entry.Name, problem));
            }
        }

        return new FolderView(items, hidden);
    }
}

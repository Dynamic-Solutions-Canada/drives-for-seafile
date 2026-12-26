using SeafileSync.Objects;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>
/// The folder of a library that is synced: the whole library, or one folder in it. Everything else in this namespace treats
/// that folder as if it were a library, and only this knows where it really is.
/// </summary>
/// <param name="tree">Reads the library's folders.</param>
/// <param name="path">The folder, with forward slashes. Empty for the whole library.</param>
internal sealed class CloudPlace(LibraryTree tree, string path)
{
    private readonly string[] _names = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    public string Path => path;

    /// <summary>Finds the folder in a state of the library.</summary>
    /// <param name="rootId">The library's top folder in that state.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    /// <returns>The ID of the folder's record.</returns>
    /// <exception cref="CloudFolderGoneException">It is not there.</exception>
    public async Task<string> FindAsync(string rootId, CancellationToken cancellation)
    {
        string id = rootId;

        foreach (string name in _names)
        {
            FolderObject folder = await tree.ReadAsync(id, cancellation).ConfigureAwait(false);

            // By its exact name: another one that differs only in capitals is another folder on the server.
            id = folder.Entries.FirstOrDefault(entry => entry.IsFolder && entry.Name == name)?.Id ?? throw new CloudFolderGoneException();
        }

        return id;
    }

    /// <summary>Puts a new state of the folder into the library around it.</summary>
    /// <param name="rootId">The library's top folder in the state to start from.</param>
    /// <param name="folderId">The folder's new record.</param>
    /// <param name="now">The date the changed folders get, in seconds since 1970 (UTC).</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    /// <returns>The library's new top folder, and the records of the folders between that and this one.</returns>
    /// <exception cref="CloudFolderGoneException">It is not there.</exception>
    public async Task<(string RootId, Dictionary<string, byte[]> Records)> PutAsync(string rootId, string folderId, long now, CancellationToken cancellation)
    {
        if (_names.Length == 0)
        {
            return (folderId, []);
        }

        List<FolderObject> around = [];
        string id = rootId;

        foreach (string name in _names)
        {
            FolderObject folder = await tree.ReadAsync(id, cancellation).ConfigureAwait(false);
            around.Add(folder);
            id = folder.Entries.FirstOrDefault(entry => entry.IsFolder && entry.Name == name)?.Id ?? throw new CloudFolderGoneException();
        }

        Dictionary<string, byte[]> records = [];
        id = folderId;

        // From the inside out, because each folder's record holds the ID of the next.
        for (int depth = _names.Length - 1; depth >= 0; depth--)
        {
            FolderObject folder = around[depth];
            string name = _names[depth];
            IEnumerable<FolderEntry> entries = folder.Entries.Select(entry => entry.IsFolder && entry.Name == name ? entry with { Id = id, Modified = now } : entry);
            (id, byte[] contents) = new FolderObject([.. entries], folder.Others).Write();
            records[id] = contents;
        }

        return (id, records);
    }
}

/// <summary>
/// The folder that a folder on this computer is synced with is no longer in the library, or has another name now. Nothing
/// here counts as deleted because of that.
/// </summary>
public sealed class CloudFolderGoneException() : Exception("The folder is no longer in the library.");

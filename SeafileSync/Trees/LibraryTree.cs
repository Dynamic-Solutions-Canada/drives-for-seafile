using SeafileSync.Objects;
using SeafileSync.Protocol;

namespace SeafileSync.Trees;

/// <summary>
/// Reads a library's folders, from the ones already fetched where possible. Paths use forward slashes and are
/// relative to the library, so its top folder is the empty path.
/// </summary>
public sealed class LibraryTree(SyncClient client, IFolderStore store)
{
    /// <summary>Lists one folder as it was in a given state of the library.</summary>
    /// <param name="rootId">The library's top folder in that state.</param>
    /// <param name="path">The folder's path.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    /// <returns>Null when there is no such folder.</returns>
    public async Task<FolderView?> ListAsync(string rootId, string path, CancellationToken cancellation = default)
    {
        string id = rootId;
        string walked = string.Empty;

        foreach (string name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            FolderView parent = await ViewAsync(id, walked, cancellation).ConfigureAwait(false);

            if (!parent.Items.TryGetValue(name, out FolderEntry? entry) || !entry.IsFolder)
            {
                return null;
            }

            id = entry.Id;
            walked = Join(walked, entry.Name);
        }

        return await ViewAsync(id, walked, cancellation).ConfigureAwait(false);
    }

    /// <summary>Joins a folder's path and a name inside it.</summary>
    public static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    /// <summary>Lists a folder by the ID of its record.</summary>
    /// <param name="id">The record's ID.</param>
    /// <param name="path">The folder's path, to say where something that cannot be shown is.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    public async Task<FolderView> ViewAsync(string id, string path, CancellationToken cancellation) =>
        FolderView.Of(path, await ReadAsync(id, cancellation).ConfigureAwait(false));

    /// <summary>Reads a folder's record, with everything in it that cannot be shown here.</summary>
    internal async Task<FolderObject> ReadAsync(string id, CancellationToken cancellation)
    {
        if (id == ObjectId.Empty)
        {
            return FolderObject.EmptyFolder;
        }

        if (store.Find(id) is { } kept)
        {
            return FolderObject.Parse(kept);
        }

        Dictionary<string, byte[]> fetched = await client.GetObjectsAsync([id], cancellation).ConfigureAwait(false);
        store.Add(fetched);
        return FolderObject.Parse(fetched[id]);
    }

    /// <summary>Keeps folder records that were made here.</summary>
    internal void Keep(IReadOnlyCollection<KeyValuePair<string, byte[]>> records) => store.Add(records);

    /// <summary>Fetches every one of these folder records that is not kept yet, in as few requests as possible.</summary>
    internal async Task FetchAsync(IEnumerable<string> ids, CancellationToken cancellation)
    {
        string[] missing = [.. ids.Distinct().Where(id => id != ObjectId.Empty && store.Find(id) is null)];

        if (missing.Length > 0)
        {
            store.Add(await client.GetObjectsAsync(missing, cancellation).ConfigureAwait(false));
        }
    }
}

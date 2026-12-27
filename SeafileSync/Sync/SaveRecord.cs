using System.Text.Json;
using System.Text.Json.Serialization;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>One item as both sides have it once a save went through.</summary>
/// <param name="Path">Where it was on this computer when it was saved.</param>
/// <param name="Item">What it is from then on. Its name differs from the one here when it became a second copy.</param>
/// <param name="FormerParent">The key of the folder it was in before.</param>
/// <param name="Stamp">Tells whether the file is still as it was sent. Null when only its place or name was saved.</param>
/// <param name="Carried">The key the item on this computer carried then. Null for something new.</param>
internal sealed record AgreedItem(string Path, SyncedItem Item, long FormerParent, string? Stamp, long? Carried);

/// <summary>
/// What both sides agree on once a save went through. It is kept from just before the save until all of it is written
/// down, because the connection or the app can stop in between. Without it, the app would later meet its own changes
/// on the server and take them for someone else's.
/// </summary>
/// <param name="CommitId">The state that is being saved.</param>
/// <param name="BaseId">The state it follows.</param>
/// <param name="Items">What was added, changed or moved. Each folder comes before what is in it.</param>
/// <param name="Gone">What was deleted.</param>
internal sealed record SaveRecord(string CommitId, string BaseId, IReadOnlyList<AgreedItem> Items, IReadOnlyList<SyncedItem> Gone)
{
    // Usually the save is the newest state or just before it. Beyond this many it is taken for not saved, which can
    // leave a second copy of a file but loses nothing.
    private const int MostStatesToSearch = 200;

    /// <summary>Keeps the record until <see cref="WriteDown"/>.</summary>
    public void Keep(SyncedTree synced) => synced.PendingSave = JsonSerializer.Serialize(this, SaveRecordJson.Default.SaveRecord);

    /// <summary>Finishes a save that was interrupted, or forgets it when it never reached the server.</summary>
    /// <param name="client">The connection to the library.</param>
    /// <param name="present">The state the server is in.</param>
    /// <param name="synced">What both sides agree on.</param>
    /// <param name="local">The folder on this computer.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    /// <returns>Whether a folder got another name here.</returns>
    public static async Task<bool> FinishLastAsync(SyncClient client, Commit present, SyncedTree synced, ILocalFolder local, CancellationToken cancellation)
    {
        if (synced.PendingSave is not { } kept)
        {
            return false;
        }

        bool renamedFolders = false;

        SaveRecord record = JsonSerializer.Deserialize(kept, SaveRecordJson.Default.SaveRecord)!;

        if (local.IsListed(string.Empty) && await record.WasSavedAsync(client, present, cancellation).ConfigureAwait(false))
        {
            // Things may have been moved or replaced here since, so each item is looked up again.
            LocalScan scan = LocalScan.Run(local, synced, null);
            Dictionary<string, LocalNode> added = new(StringComparer.OrdinalIgnoreCase);

            foreach (LocalNode node in scan.Nodes.Where(node => node.IsNew))
            {
                // Where Windows tells capital letters apart, two things can have the same place.
                added.TryAdd(node.Path, node);
            }

            renamedFolders = record.WriteDown(synced, local, item => scan.Find(item.Item.Key)?.Path
                ?? (added.TryGetValue(item.Path, out LocalNode? node) && node.IsFolder == item.Item.IsFolder ? node.Path : null));
        }

        synced.PendingSave = null;
        return renamedFolders;
    }

    /// <summary>Writes down that both sides now have all of this.</summary>
    /// <param name="synced">What both sides agree on.</param>
    /// <param name="local">The folder on this computer.</param>
    /// <param name="pathOf">Finds where an item is now. Null when it is gone, which the next scan then sees as a deletion.</param>
    /// <returns>Whether a folder got another name here.</returns>
    public bool WriteDown(SyncedTree synced, ILocalFolder local, Func<AgreedItem, string?> pathOf)
    {
        List<(AgreedItem Agreed, string Path)> found = [.. Items.Select(agreed => (agreed, pathOf(agreed)!)).Where(item => item.Item2 is not null)];

        foreach ((AgreedItem agreed, string path) in found)
        {
            local.Settle(path, agreed.Item, agreed.Stamp, agreed.Carried);
        }

        synced.InTransaction(() =>
        {
            foreach (AgreedItem agreed in Items)
            {
                synced.Save(agreed.Item);
            }

            foreach (SyncedItem gone in Gone)
            {
                synced.Remove(gone.Key);
            }

            synced.RemoveNamesakes([.. Items.Select(agreed => agreed.Item)]);

            // Only now, because a folder that was renamed is among the items itself, and saving it would undo this. Its ID
            // is from before anything left it. If someone else brings back that very state, it must not pass for the same.
            foreach (long folder in Items.SelectMany(agreed => new[] { agreed.FormerParent, agreed.Item.Parent }).Concat(Gone.Select(gone => gone.Parent)).Distinct())
            {
                synced.MarkIncomplete(folder);
            }

            synced.PendingSave = null;
        });

        bool renamedFolders = RenameCopies(found, local);
        local.Finish([.. Items.Select(item => FolderOf(item.Path)).Distinct()]);
        return renamedFolders;
    }

    /// <summary>
    /// Gives second copies the name they have on the server. One that is in use keeps its name for now, and the next
    /// round tries again.
    /// </summary>
    /// <returns>Whether a folder was among them.</returns>
    private static bool RenameCopies(IEnumerable<(AgreedItem Agreed, string Path)> items, ILocalFolder local)
    {
        bool renamedFolders = false;

        // Backwards, because a folder comes before what is in it and renaming it would change those paths.
        foreach ((AgreedItem agreed, string path) in items.Reverse())
        {
            string name = NameOf(path);

            // Someone may have renamed it again since it was saved, and then that is what counts.
            if (name != agreed.Item.Name && name == NameOf(agreed.Path) && local.Move(path, LibraryTree.Join(FolderOf(path), agreed.Item.Name), agreed.Item))
            {
                renamedFolders |= agreed.Item.IsFolder;
            }
        }

        return renamedFolders;
    }

    /// <summary>Looks back through the library's history for the save.</summary>
    private async Task<bool> WasSavedAsync(SyncClient client, Commit present, CancellationToken cancellation)
    {
        HashSet<string> seen = [present.Id];
        Queue<Commit> states = new([present]);

        for (int i = 0; i < MostStatesToSearch && states.TryDequeue(out Commit? state); i++)
        {
            if (state.Id == CommitId)
            {
                return true;
            }

            // When others saved at the same moment, the server joins both and names each as a parent.
            foreach (string parent in new[] { state.ParentId, state.SecondParentId }.OfType<string>().Where(parent => parent != BaseId && seen.Add(parent)))
            {
                if (parent == CommitId)
                {
                    return true;
                }

                // The server clears out old states, so the history can end at any of them.
                if (await ServerHistory.FindAsync(client, parent, cancellation).ConfigureAwait(false) is { } earlier)
                {
                    states.Enqueue(earlier);
                }
            }
        }

        return false;
    }

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string FolderOf(string path) => path.LastIndexOf('/') is >= 0 and int slash ? path[..slash] : string.Empty;
}

[JsonSerializable(typeof(SaveRecord))]
internal sealed partial class SaveRecordJson : JsonSerializerContext;

using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;

namespace SeafileSync.Sync;

/// <summary>
/// Notices when a server was put back from a backup. Its libraries are then as they were at some earlier time, and
/// following that would replace newer files here with old ones and delete what was added since, on every computer.
/// </summary>
internal static class ServerHistory
{
    /// <summary>How many states to look back through. A server that saved more than this since is not looked at closer.</summary>
    private const int MostStatesToSearch = 200;

    /// <summary>Whether the library's present state is not a later one than the newest that was seen, but an earlier one.</summary>
    /// <param name="client">The connection to the library.</param>
    /// <param name="last">The newest state that was seen, and when it was made.</param>
    /// <param name="present">The state the server is in now.</param>
    /// <param name="cancellation">Stops the requests this needs.</param>
    /// <remarks>
    /// A server that keeps no long history forgets states too. But then nothing older is left either. So only a history
    /// that goes back further than the forgotten state, without having it, shows that it was never made there.
    /// </remarks>
    public static async Task<bool> WentBackAsync(SyncClient client, (string Id, long Created) last, Commit present, CancellationToken cancellation)
    {
        if (last.Id == present.Id || last.Id == present.ParentId || last.Id == present.SecondParentId || await FindAsync(client, last.Id, cancellation).ConfigureAwait(false) is not null)
        {
            return false;
        }

        Commit? state = present;

        for (int i = 0; i < MostStatesToSearch && state is not null; i++)
        {
            if (state.Created <= last.Created)
            {
                return true;
            }

            state = state.ParentId is { } parent ? await FindAsync(client, parent, cancellation).ConfigureAwait(false) : null;
        }

        return false;
    }

    /// <summary>Reads a state, or returns null when the server does not have it.</summary>
    public static async Task<Commit?> FindAsync(SyncClient client, string id, CancellationToken cancellation)
    {
        try
        {
            return await client.GetCommitAsync(id, cancellation).ConfigureAwait(false);
        }
        catch (SeafileException e) when (e.Error == SeafileError.NotFound)
        {
            return null;
        }
    }
}

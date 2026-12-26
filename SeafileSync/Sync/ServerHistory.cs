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

    /// <summary>
    /// How many states in a row have to look older than the last one seen before it is worth finding out whether they are. A
    /// computer whose clock was ahead makes all that follow only look older.
    /// </summary>
    private const int EnoughOlderStates = 50;

    /// <summary>Whether the library's present state does not follow the newest that was seen, but is an earlier one.</summary>
    /// <param name="client">The connection to the library.</param>
    /// <param name="last">The newest state that was seen, and when it was made.</param>
    /// <param name="present">The state the server is in now.</param>
    /// <param name="cancellation">Stops the requests this needs.</param>
    /// <remarks>
    /// Only what a state was made from tells whether it is a later one. That the server still has the last one says nothing: a
    /// backup can bring back which state is the present one and leave all the others there. A server that keeps no long
    /// history forgets states too. But then nothing older is left either, so a forgotten state was never made there only if
    /// older ones are still known.
    /// </remarks>
    public static async Task<bool> WentBackAsync(SyncClient client, (string Id, long Created) last, Commit present, CancellationToken cancellation)
    {
        // The newest first, so that states from before the last one are only reached once nothing newer is left.
        PriorityQueue<Commit, long> waiting = new([(present, -present.Created)]);
        HashSet<string> found = [present.Id];
        bool? isLastKnown = null;
        bool isCutOff = false;
        bool wentPastLast = false;
        int olderInARow = 0;
        HashSet<string>? beforeLast = null;

        for (int i = 0; i < MostStatesToSearch && waiting.TryDequeue(out Commit? state, out _); i++)
        {
            if (state.Id == last.Id || state.ParentId == last.Id || state.SecondParentId == last.Id)
            {
                return false;
            }

            if (state.Created <= last.Created)
            {
                wentPastLast = true;
                olderInARow++;
                isLastKnown ??= await FindAsync(client, last.Id, cancellation).ConfigureAwait(false) is not null;

                if (isLastKnown == false)
                {
                    return true;
                }

                if (olderInARow >= EnoughOlderStates)
                {
                    // Times can be wrong, but what the last one was made from is older for certain.
                    beforeLast ??= await FindBeforeAsync(client, last.Id, cancellation).ConfigureAwait(false);

                    if (beforeLast.Overlaps(found))
                    {
                        return true;
                    }
                }
            }
            else
            {
                olderInARow = 0;
            }

            foreach (string id in new[] { state.ParentId, state.SecondParentId }.OfType<string>().Where(found.Add))
            {
                if (await FindAsync(client, id, cancellation).ConfigureAwait(false) is { } parent)
                {
                    waiting.Enqueue(parent, -parent.Created);
                }
                else
                {
                    isCutOff = true;
                }
            }
        }

        if (waiting.Count > 0)
        {
            return false;
        }

        // Every state the present one was made from was looked at. The last one was not among them, although the server has it.
        isLastKnown ??= await FindAsync(client, last.Id, cancellation).ConfigureAwait(false) is not null;
        return isLastKnown == true && (!isCutOff || wentPastLast);
    }

    /// <summary>Lists the states that one was made from, the nearest first and not more than are searched.</summary>
    private static async Task<HashSet<string>> FindBeforeAsync(SyncClient client, string id, CancellationToken cancellation)
    {
        HashSet<string> before = [];
        Queue<string> unread = new([id]);

        for (int i = 0; i < MostStatesToSearch && unread.TryDequeue(out string? next); i++)
        {
            if (await FindAsync(client, next, cancellation).ConfigureAwait(false) is { } state)
            {
                foreach (string parent in new[] { state.ParentId, state.SecondParentId }.OfType<string>().Where(before.Add))
                {
                    unread.Enqueue(parent);
                }
            }
        }

        return before;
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

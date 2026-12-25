using SeafileSync.Http;
using SeafileSync.Protocol;

namespace SeafileSync.Sync;

/// <summary>
/// Keeps up with which files are locked and which folders have rights of their own, with one question for all of an
/// account's libraries.
/// </summary>
/// <remarks>
/// Only the Professional edition has either. A server that knows nothing of them is not asked again until
/// <see cref="AskAgain"/>. Trouble with these questions never keeps files from syncing: the last answer stays in force, and
/// the server checks each save anyway.
/// </remarks>
/// <param name="http">The server.</param>
public sealed class RulesWatch(SeafileHttp http)
{
    private readonly Dictionary<string, ChangeRules> _known = [];
    private bool _asksForLocks = true;
    private bool _asksForRights = true;

    /// <summary>Why the server could not say something the last time, for the log. Null when it could.</summary>
    public SeafileException? Problem { get; private set; }

    /// <summary>Whether the server can lock files at all. False until it has answered.</summary>
    public bool HasLocks { get; private set; }

    /// <summary>What the server last said about a library. The same object for as long as nothing changes.</summary>
    public ChangeRules For(string libraryId) => _known.GetValueOrDefault(libraryId) ?? ChangeRules.None;

    /// <summary>Has a server asked again that did not know these questions, in case it was updated.</summary>
    public void AskAgain() => (_asksForLocks, _asksForRights) = (true, true);

    /// <summary>Asks about all of these libraries. Never fails because of the server.</summary>
    public async Task UpdateAsync(IReadOnlyCollection<SyncClient> libraries, CancellationToken cancellation = default)
    {
        if (libraries.Count == 0)
        {
            return;
        }

        Problem = null;
        var locks = _asksForLocks ? await AskAsync(SyncClient.GetLocksAsync, () => (_asksForLocks, HasLocks) = (false, false)).ConfigureAwait(false) : null;
        var rights = _asksForRights ? await AskAsync(SyncClient.GetFolderRightsAsync, () => _asksForRights = false).ConfigureAwait(false) : null;
        HasLocks |= locks is not null;

        foreach (string library in libraries.Select(client => client.LibraryId))
        {
            ChangeRules known = For(library);

            // A library that is missing from an answer has none.
            IReadOnlyCollection<FileLock> newLocks = locks is null ? known.Locks : locks.GetValueOrDefault(library) ?? [];
            IReadOnlyCollection<FolderRight> newRights = rights is null ? known.Rights : rights.GetValueOrDefault(library) ?? [];

            if (!newLocks.SequenceEqual(known.Locks) || !newRights.SequenceEqual(known.Rights))
            {
                _known[library] = new ChangeRules(newLocks, newRights);
            }
        }

        async Task<IReadOnlyDictionary<string, IReadOnlyList<T>>?> AskAsync<T>(
            Func<SeafileHttp, IReadOnlyCollection<SyncClient>, CancellationToken, Task<IReadOnlyDictionary<string, IReadOnlyList<T>>>> ask,
            Action isUnknown)
        {
            try
            {
                return await ask(http, libraries, cancellation).ConfigureAwait(false);
            }
            catch (SeafileException e) when (e.Error == SeafileError.NotFound)
            {
                isUnknown();
                return null;
            }
            catch (SeafileException e)
            {
                Problem = e;
                return null;
            }
        }
    }
}

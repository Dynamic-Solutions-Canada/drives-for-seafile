using System.Collections.Concurrent;
using NLog;
using SeafileSync.Folders;

namespace CloudDrives;

/// <summary>The ordinary folders of this computer that an account keeps the same as folders on its server.</summary>
/// <param name="services">What all of the account's libraries share.</param>
internal sealed class SyncedFolderSet(LibraryServices services) : IAsyncDisposable
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>By the ID of the pair. Changed by the worker only, but looked up from other threads too.</summary>
    private readonly ConcurrentDictionary<string, SyncedFolder> _open = [];

    /// <inheritdoc cref="SyncedPlace.Changed"/>
    public event Action<SyncedPlace, bool>? Changed;

    /// <inheritdoc cref="SyncedFolder.RoundDue"/>
    public event Action? RoundDue;

    /// <inheritdoc cref="SyncedPlace.RulesOutdated"/>
    public event Action? RulesOutdated;

    public IEnumerable<SyncedFolder> All => _open.Values;

    public SyncedFolder? Find(string stateKey) => All.FirstOrDefault(folder => folder.DriveKey == stateKey);

    /// <summary>The synced folder that something is in, and where in it.</summary>
    /// <param name="fullPath">The full path.</param>
    public (SyncedFolder Folder, string Relative)? Locate(string fullPath)
    {
        foreach (SyncedFolder folder in All)
        {
            if (folder.Contains(fullPath, out string relative))
            {
                return (folder, relative);
            }
        }

        return null;
    }

    /// <summary>Syncs these folders and no others. One that is not among them any more stays as it is, with everything in it.</summary>
    /// <param name="pairs">The folders, and what they are synced with.</param>
    /// <param name="canWrite">
    /// Whether the account may change a library. Null when that is not known, because the server was not asked yet or does not
    /// list it. A folder then goes on as before.
    /// </param>
    /// <param name="limit">How long to try to send the last changes of a folder that is not synced any more.</param>
    public async Task SetAsync(IReadOnlyList<FolderPair> pairs, Func<string, bool?> canWrite, TimeSpan limit)
    {
        foreach (SyncedFolder folder in All.Where(folder => !pairs.Contains(folder.Pair)).ToArray())
        {
            await folder.FinishAsync(limit).ConfigureAwait(false);
            await CloseAsync(folder).ConfigureAwait(false);
        }

        Forget(pairs);

        foreach (FolderPair pair in pairs)
        {
            bool mayWrite = canWrite(pair.LibraryId) ?? _open.GetValueOrDefault(pair.Id)?.CanWrite ?? true;

            if (_open.TryGetValue(pair.Id, out SyncedFolder? shown) && shown.CanWrite == mayWrite)
            {
                continue;
            }

            if (shown is not null)
            {
                await CloseAsync(shown).ConfigureAwait(false);
            }

            Open(pair, mayWrite);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (SyncedFolder folder in All.ToArray())
        {
            await CloseAsync(folder).ConfigureAwait(false);
        }
    }

    private void Open(FolderPair pair, bool canWrite)
    {
        SyncedFolder folder = SyncedFolder.Open(pair, canWrite, services);
        folder.Changed += (place, isOver) => Changed?.Invoke(place, isOver);
        folder.RoundDue += () => RoundDue?.Invoke();
        folder.RulesOutdated += () => RulesOutdated?.Invoke();
        _open[pair.Id] = folder;
    }

    private async Task CloseAsync(SyncedFolder folder)
    {
        _open.TryRemove(folder.Pair.Id, out _);
        await folder.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Forgets what both sides agreed on for folders that are not synced any more. Should one be synced again, both sides are
    /// compared afresh, and nothing that is missing on one of them counts as deleted.
    /// </summary>
    private void Forget(IReadOnlyList<FolderPair> pairs)
    {
        HashSet<string> current = [.. pairs.Select(pair => pair.StateKey)];

        foreach (string key in services.State.GetMirrorKeys().Where(key => FolderPair.IsKey(key) && !current.Contains(key)))
        {
            services.State.RemoveMirrors(key);
            Logger.Info("A folder is not synced any more. Everything in it stays");
        }
    }
}

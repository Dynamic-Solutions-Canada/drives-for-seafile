using System.Collections.Concurrent;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Protocol;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>What a person can do about the lock of a file.</summary>
public enum LockOffer
{
    /// <summary>Nothing: it is not on the server yet, may not be changed, or is a folder.</summary>
    None,

    /// <summary>Lock it.</summary>
    Lock,

    /// <summary>End the lock, which this account has on it.</summary>
    Unlock,

    /// <summary>Only wait: somebody else has it locked.</summary>
    Wait,
}

/// <summary>
/// Locks a document on the server for as long as it is open on this computer, so that nobody else changes it meanwhile.
/// </summary>
/// <remarks>
/// A lock ends only once the document is closed and its last changes are on the server. Ending it earlier would let
/// someone else open the old version and work on that. Every lock is written down before it is asked for, so that one
/// left over from a crash is ended after the next start.
/// </remarks>
/// <param name="client">The connection to the library.</param>
/// <param name="synced">What both sides last agreed on, which has the names the server knows files by.</param>
/// <param name="local">The library's folder.</param>
/// <param name="clock">Tells the time.</param>
/// <param name="cloudPath">The folder in the library that all paths here are relative to. Empty for the library itself.</param>
public sealed class DocumentLocks(SyncClient client, SyncedTree synced, IDocumentFolder local, TimeProvider? clock = null, string cloudPath = "") : IDisposable
{
    /// <summary>
    /// How long a new owner file is a sign of an open document by itself. After that, the file has to be in use as well:
    /// a program that crashed leaves its owner files behind.
    /// </summary>
    private static readonly TimeSpan Opening = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The least time after which servers let locks run out. A lock that is gone sooner was taken away by someone, and is
    /// not taken back.
    /// </summary>
    private static readonly TimeSpan ShortestExpiry = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>Folders that may have owner files in them.</summary>
    private readonly ConcurrentDictionary<string, bool> _folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Owner files that appeared just now, and when.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _created = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The documents that are open, by their owner file.</summary>
    private readonly Dictionary<string, OpenDocument> _open = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The files this app locked, and since when. The time is the earliest there is when the lock is uncertain.</summary>
    private Dictionary<long, DateTimeOffset>? _held;

    /// <summary>Notes that a program made an owner file just now.</summary>
    public void NoticeCreated(string ownerFile) => _created[ownerFile] = _clock.GetUtcNow();

    /// <summary>Notes that a folder has owner files that may be old.</summary>
    public void NoticeFolder(string folder) => _folders[folder] = true;

    /// <summary>True while there is anything to look after.</summary>
    public bool HasWork => _held is null or { Count: > 0 } || _open.Count > 0 || !_folders.IsEmpty || !_created.IsEmpty;

    public void Dispose() => _turn.Dispose();

    /// <summary>Locks what was opened, and ends the locks of what was closed and is saved.</summary>
    /// <param name="rules">What the server last said about locks and rights.</param>
    /// <param name="cancellation">Stops it. The rest is done the next time.</param>
    /// <returns>True when someone else turned out to have locked a document that is open here.</returns>
    public async Task<bool> UpdateAsync(ChangeRules rules, CancellationToken cancellation = default)
    {
        await _turn.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            Dictionary<long, DateTimeOffset> held = Held();
            LookForOpened();
            LookForClosed();
            return await LockOpenedAsync(held, rules, cancellation).ConfigureAwait(false)
                | await UnlockClosedAsync(held, isLastChance: false, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>What the person can do about a file's lock now. Answers at once, from what is known.</summary>
    /// <param name="rules">What the server last said about locks and rights.</param>
    /// <param name="path">The file on the server, with forward slashes.</param>
    public LockOffer OfferFor(ChangeRules rules, string path)
    {
        if (synced.FindAt(path) is not { IsFolder: false })
        {
            return LockOffer.None;
        }

        if (rules.IsMine(path))
        {
            return LockOffer.Unlock;
        }

        return rules.IsLocked(path) ? LockOffer.Wait : rules.MayChange(path) ? LockOffer.Lock : LockOffer.None;
    }

    /// <summary>Locks or unlocks a file because the person asked for it. Such a lock stays until it is ended the same way.</summary>
    /// <param name="path">The file.</param>
    /// <param name="isLock">Whether to lock it.</param>
    /// <param name="cancellation">Stops the request.</param>
    /// <exception cref="SeafileException">The server refused, or could not be reached.</exception>
    public async Task SetByHandAsync(string path, bool isLock, CancellationToken cancellation = default)
    {
        await _turn.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            await (isLock ? client.LockAsync(InLibrary(path), cancellation) : client.UnlockAsync(InLibrary(path), cancellation)).ConfigureAwait(false);

            if (synced.FindAt(path) is { } item)
            {
                Forget(Held(), item.Key);
            }

            foreach (OpenDocument document in _open.Values.Where(document => document.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                document.IsLeftAlone = true;
            }
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>Ends every lock, for when the library is taken away from this computer.</summary>
    public async Task EndAllAsync(CancellationToken cancellation = default)
    {
        await _turn.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            _open.Clear();
            await UnlockClosedAsync(Held(), isLastChance: true, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>The locks, with those of the last run. Their documents may still be open, or were closed since.</summary>
    private Dictionary<long, DateTimeOffset> Held()
    {
        if (_held is null)
        {
            _held = synced.MarkedAs(ItemMark.LockedHere).ToDictionary(key => key, _ => DateTimeOffset.MinValue);

            foreach (string path in _held.Keys.Select(synced.PathOf).OfType<string>())
            {
                NoticeFolder(FolderOf(path));
            }
        }

        return _held;
    }

    private void LookForOpened()
    {
        Dictionary<string, DateTimeOffset> created = new(_created, StringComparer.OrdinalIgnoreCase);
        HashSet<string> folders = new(_folders.Keys.Concat(created.Keys.Select(FolderOf)), StringComparer.OrdinalIgnoreCase);

        foreach (string folder in folders)
        {
            _folders.TryRemove(folder, out _);
            IReadOnlyList<string> names = local.FilesIn(folder);

            foreach (string name in names.Where(OwnerFiles.IsOwnerFile))
            {
                string owner = LibraryTree.Join(folder, name);

                if (!_open.ContainsKey(owner) && FindDocument(folder, name, names, created.ContainsKey(owner)) is { } document)
                {
                    _open.Add(owner, new OpenDocument(document, created.GetValueOrDefault(owner)));
                }
            }
        }

        DateTimeOffset tooOld = _clock.GetUtcNow() - Opening;

        foreach ((string owner, DateTimeOffset since) in created.Where(file => _open.ContainsKey(file.Key) || file.Value < tooOld))
        {
            // Unless it was made anew in the meantime.
            _created.TryRemove(KeyValuePair.Create(owner, since));
        }
    }

    /// <summary>
    /// The document an owner file belongs to. Being in use settles it. Where nothing is, a new owner file still says
    /// enough when only one document fits, because some programs open the document a moment later.
    /// </summary>
    private string? FindDocument(string folder, string owner, IReadOnlyList<string> names, bool isNew)
    {
        string[] documents = [.. OwnerFiles.DocumentsOf(owner, names).Select(name => LibraryTree.Join(folder, name))];
        string[] inUse = [.. documents.Where(local.IsInUse)];
        return inUse.Length == 1 ? inUse[0] : isNew && documents.Length == 1 ? documents[0] : null;
    }

    private void LookForClosed()
    {
        DateTimeOffset now = _clock.GetUtcNow();

        foreach (IGrouping<string, KeyValuePair<string, OpenDocument>> group in _open.GroupBy(open => FolderOf(open.Key), StringComparer.OrdinalIgnoreCase).ToArray())
        {
            HashSet<string> names = new(local.FilesIn(group.Key), StringComparer.OrdinalIgnoreCase);

            foreach ((string owner, OpenDocument document) in group)
            {
                bool isOpen = names.Contains(owner[(owner.LastIndexOf('/') + 1)..])
                    && (now - document.Since < Opening || local.IsInUse(document.Path) || local.IsInUse(owner));

                if (!isOpen)
                {
                    _open.Remove(owner);
                }
            }
        }
    }

    private async Task<bool> LockOpenedAsync(Dictionary<long, DateTimeOffset> held, ChangeRules rules, CancellationToken cancellation)
    {
        bool isTaken = false;

        foreach (OpenDocument document in _open.Values.Where(document => !document.IsLeftAlone).ToArray())
        {
            // A new document gets its lock once the server has it.
            if (synced.FindAt(document.Path) is not { IsFolder: false } item || !NeedsLock(held, rules, document.Path, item.Key))
            {
                continue;
            }

            synced.Mark(item.Key, ItemMark.LockedHere);

            try
            {
                await client.LockAsync(InLibrary(document.Path), cancellation).ConfigureAwait(false);
                held[item.Key] = _clock.GetUtcNow();
            }
            catch (SeafileException e) when (IsPassing(e))
            {
                // It may have been locked all the same, so it counts as such, and is asked for again.
                held[item.Key] = DateTimeOffset.MinValue;
                break;
            }
            catch (SeafileException e)
            {
                Forget(held, item.Key);
                document.IsLeftAlone = true;
                isTaken |= e.Error == SeafileError.FileLocked;
            }
        }

        return isTaken;
    }

    private bool NeedsLock(Dictionary<long, DateTimeOffset> held, ChangeRules rules, string path, long key)
    {
        bool isMine = rules.IsMine(path);

        // One of the person's own that this app did not set was set by hand, or on another computer.
        return held.TryGetValue(key, out DateTimeOffset since)
            ? !isMine && _clock.GetUtcNow() - since >= ShortestExpiry
            : !isMine && rules.MayChange(path);
    }

    /// <summary>Ends the locks of documents that are not open any more.</summary>
    /// <param name="held">The locks.</param>
    /// <param name="isLastChance">Whether to end them also when something is not saved.</param>
    /// <param name="cancellation">Stops it.</param>
    /// <returns>True when the server refused because someone else has the lock by now.</returns>
    private async Task<bool> UnlockClosedAsync(Dictionary<long, DateTimeOffset> held, bool isLastChance, CancellationToken cancellation)
    {
        HashSet<long> open = [.. _open.Values.Select(document => synced.FindAt(document.Path)?.Key).OfType<long>()];
        bool isTaken = false;

        foreach (long key in held.Keys.Where(key => !open.Contains(key)).ToArray())
        {
            if (synced.Find(key) is not { } item || synced.PathOf(key) is not { } path)
            {
                // Deleted, and its lock with it.
                Forget(held, key);
                continue;
            }

            if (!isLastChance && !local.IsSent(path, item))
            {
                continue;
            }

            try
            {
                await client.UnlockAsync(InLibrary(path), cancellation).ConfigureAwait(false);
                Forget(held, key);
            }
            catch (SeafileException e) when (IsPassing(e))
            {
                break;
            }
            catch (SeafileException e)
            {
                Forget(held, key);
                isTaken |= e.Error == SeafileError.FileLocked;
            }
        }

        return isTaken;
    }

    private void Forget(Dictionary<long, DateTimeOffset> held, long key)
    {
        held.Remove(key);
        synced.Unmark(key, ItemMark.LockedHere);
    }

    private string InLibrary(string path) => LibraryTree.Join(cloudPath, path);

    private static bool IsPassing(SeafileException e) => e.IsTemporary || e.Error == SeafileError.SignInRejected;

    private static string FolderOf(string path) => path.LastIndexOf('/') is >= 0 and int slash ? path[..slash] : string.Empty;

    /// <param name="path">The document.</param>
    /// <param name="since">When its owner file appeared, or the earliest time when that was before the app looked.</param>
    private sealed class OpenDocument(string path, DateTimeOffset since)
    {
        public string Path => path;

        public DateTimeOffset Since => since;

        /// <summary>Whether its lock is not for the app to decide: somebody else has it, or the person chose.</summary>
        public bool IsLeftAlone { get; set; }
    }
}

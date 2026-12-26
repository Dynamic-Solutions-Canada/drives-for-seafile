using System.Collections.Concurrent;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>
/// Sends files that a program keeps open for writing, as Word and Excel do with a document for as long as it is on
/// screen. Waiting until they are closed could mean a whole day without a copy on the server.
/// </summary>
/// <remarks>
/// <see cref="SettledContents"/> finds out when that is safe. Windows also cannot vouch for a file while a program may write to it, so what was
/// sent is remembered here until the file is closed and can be marked.
/// </remarks>
internal sealed class FilesInUse
{
    private readonly SettledContents _settled = new(TimeProvider.System);
    private readonly ConcurrentDictionary<long, SentFile> _sent = [];

    /// <summary>Opens a file to send it, if its contents have settled.</summary>
    /// <returns>The file, or null when it has to wait.</returns>
    /// <exception cref="IOException">The program lets nobody read it.</exception>
    public LocalFile? Open(string path)
    {
        using OpenedItem? item = OpenedItem.Open(path, Others.MayWrite);

        if (item is null)
        {
            _settled.Forget(path);
            return null;
        }

        byte[]? contents = _settled.Read(path, item.Size, () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return contents is null ? null : new LocalFile(new MemoryStream(contents), contents.Length, item.Modified, item.Stamp) { IsCopy = true };
    }

    /// <summary>Remembers what was sent of a file that is still open.</summary>
    /// <param name="path">The file.</param>
    /// <param name="identity">What was sent.</param>
    /// <param name="stamp">The file's stamp since then.</param>
    public void Remember(string path, PlaceholderIdentity identity, string stamp) => _sent[identity.Key] = new SentFile(path, identity, stamp);

    /// <summary>The server's ID of what a file holds, when that was sent while the file was open. Null otherwise.</summary>
    /// <param name="path">Where the file is now.</param>
    /// <param name="item">The file.</param>
    public string? ContentsOf(string path, OpenedItem item)
    {
        if (item.Identity is not { } identity || !_sent.TryGetValue(identity.Key, out SentFile? sent) || sent.Stamp != item.Stamp)
        {
            return null;
        }

        _sent[identity.Key] = sent with { Path = path };
        return sent.Identity.FileId;
    }

    /// <summary>Marks files that were closed since they were sent, and have not changed, as up to date.</summary>
    public void MarkClosed()
    {
        foreach ((long key, SentFile sent) in _sent)
        {
            try
            {
                using OpenedItem? item = OpenedItem.Open(sent.Path, Others.MayRead);

                if (item is not null && item.Is(sent.Identity.LibraryId, key) && item.Stamp == sent.Stamp)
                {
                    item.Become(sent.Identity, isSame: true);
                }

                // Either it is marked, or it is not what was sent any more and will be sent again.
                _sent.TryRemove(key, out _);
            }
            catch (Exception e) when (PlaceholderFolder.IsExpected(e))
            {
                // Still open.
            }
        }
    }

    private sealed record SentFile(string Path, PlaceholderIdentity Identity, string Stamp);
}

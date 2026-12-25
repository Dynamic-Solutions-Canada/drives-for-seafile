using System.Collections.Concurrent;
using System.Security.Cryptography;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>
/// Sends files that a program keeps open for writing, as Word and Excel do with a document for as long as it is on
/// screen. Waiting until they are closed could mean a whole day without a copy on the server.
/// </summary>
/// <remarks>
/// A file that is still being written, such as a download, must not be sent half done. So its contents have to be the
/// same at two looks some time apart. Windows also cannot vouch for a file while a program may write to it, so what was
/// sent is remembered here until the file is closed and can be marked.
/// </remarks>
internal sealed class FilesInUse
{
    /// <summary>Larger files wait until they are closed, because each look reads all of the file into memory.</summary>
    private const long LargestFile = 64 * 1024 * 1024;

    /// <summary>How long the contents have to stay the same.</summary>
    private static readonly TimeSpan LongEnough = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, Look> _looks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<long, SentFile> _sent = [];

    /// <summary>Opens a file to send it, if its contents have settled.</summary>
    /// <returns>The file, or null when it has to wait.</returns>
    /// <exception cref="IOException">The program lets nobody read it.</exception>
    public LocalFile? Open(string path)
    {
        using OpenedItem? item = OpenedItem.Open(path, Others.MayWrite);

        if (item is null || item.Size > LargestFile)
        {
            _looks.TryRemove(path, out _);
            return null;
        }

        byte[] contents = Read(path, item.Size);
        string hash = Convert.ToHexString(SHA256.HashData(contents));
        Look look = _looks.AddOrUpdate(path, new Look(hash, DateTime.UtcNow), (_, last) => last.Hash == hash ? last : new Look(hash, DateTime.UtcNow));

        if (DateTime.UtcNow - look.Since < LongEnough)
        {
            return null;
        }

        _looks.TryRemove(path, out _);
        return new LocalFile(new MemoryStream(contents), contents.Length, item.Modified, item.Stamp) { IsCopy = true };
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

    private static byte[] Read(string path, long size)
    {
        using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] contents = new byte[size];
        file.ReadExactly(contents);
        return contents;
    }

    /// <summary>What a file held when it was first seen that way.</summary>
    private sealed record Look(string Hash, DateTime Since);

    private sealed record SentFile(string Path, PlaceholderIdentity Identity, string Stamp);
}

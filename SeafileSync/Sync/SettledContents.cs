using System.Collections.Concurrent;
using System.Security.Cryptography;
using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>
/// Finds out when a file that a program keeps open for writing can be sent all the same, as Word and Excel do with a
/// document for as long as it is on screen. Waiting until it is closed could mean a whole day without a copy on the server.
/// </summary>
/// <remarks>
/// A file that is still being written, such as a download, must not be sent half done. So its contents have to be the same
/// at two looks some time apart. That is not enough for a database, which waits until it is closed.
/// </remarks>
/// <param name="clock">Tells the time.</param>
public sealed class SettledContents(TimeProvider clock)
{
    /// <summary>Larger files, in bytes, wait until they are closed, because each look reads all of the file into memory.</summary>
    private const long LargestFile = 64 * 1024 * 1024;

    /// <summary>How long the contents have to stay the same.</summary>
    private static readonly TimeSpan LongEnough = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<string, Look> _looks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Looks at a file once more.</summary>
    /// <param name="path">The file.</param>
    /// <param name="size">How long it is.</param>
    /// <param name="open">Opens it. Not called for a file that has to be closed first.</param>
    /// <returns>All of its contents, once they have settled. Null while it has to wait.</returns>
    /// <exception cref="IOException">The program lets nobody read it.</exception>
    public byte[]? Read(string path, long size, Func<Stream> open)
    {
        if (size > LargestFile || LocalNames.IsSentOnceClosed(Path.GetFileName(path)))
        {
            Forget(path);
            return null;
        }

        byte[] contents = new byte[size];

        using (Stream file = open())
        {
            file.ReadExactly(contents);
        }

        string hash = Convert.ToHexString(SHA256.HashData(contents));
        long now = clock.GetTimestamp();
        Look look = _looks.AddOrUpdate(path, new Look(hash, now), (_, last) => last.Hash == hash ? last : new Look(hash, now));

        if (clock.GetElapsedTime(look.Since, now) < LongEnough)
        {
            return null;
        }

        Forget(path);
        return contents;
    }

    /// <summary>Forgets what a file held, for when it is gone.</summary>
    public void Forget(string path) => _looks.TryRemove(path, out _);

    /// <summary>What a file held, and when it was first seen that way, as a timestamp of the clock.</summary>
    private sealed record Look(string Hash, long Since);
}

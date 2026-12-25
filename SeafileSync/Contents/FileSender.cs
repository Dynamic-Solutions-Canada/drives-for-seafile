using System.Buffers;
using SeafileSync.Objects;
using SeafileSync.Protocol;

namespace SeafileSync.Contents;

/// <summary>Sends files to a library, leaving out the parts the server already has.</summary>
public sealed class FileSender(SyncClient client)
{
    /// <summary>
    /// How long each part of a file is. The server cuts files sent through its web page the same way. A file may be
    /// cut anywhere, so another length would work too, but then unchanged parts of large files would be sent again.
    /// </summary>
    public const int BlockLength = 8 * 1024 * 1024;

    /// <summary>
    /// How many parts are read before they are sent. It bounds the memory one file needs, and one question about
    /// missing parts covers them all.
    /// </summary>
    private const int PartsAtOnce = 4;

    /// <summary>Sends a file's contents. The file appears in the library only once a commit refers to it.</summary>
    /// <param name="contents">The contents, from the start.</param>
    /// <param name="cancellation">Stops sending. What was sent is not sent again the next time.</param>
    /// <returns>The file's record, which is still to be sent with the folders.</returns>
    public async Task<FileObject> SendAsync(Stream contents, CancellationToken cancellation = default)
    {
        List<string> ids = [];
        long size = 0;

        while (true)
        {
            List<byte[]> parts = await ReadPartsAsync(contents, cancellation).ConfigureAwait(false);

            if (parts.Count == 0)
            {
                return new FileObject(size, ids);
            }

            Dictionary<string, byte[]> byId = [];

            foreach (byte[] part in parts)
            {
                string id = ObjectId.For(part);
                ids.Add(id);
                byId[id] = part;
                size += part.Length;
            }

            IReadOnlySet<string> missing = await client.FindMissingBlocksAsync(byId.Keys, cancellation).ConfigureAwait(false);
            await Task.WhenAll(missing.Where(byId.ContainsKey).Select(id => client.SendBlockAsync(id, byId[id], cancellation))).ConfigureAwait(false);
        }
    }

    private static async Task<List<byte[]>> ReadPartsAsync(Stream contents, CancellationToken cancellation)
    {
        List<byte[]> parts = [];

        // Borrowed, because most files are far smaller than this and there can be thousands of them.
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BlockLength);

        try
        {
            while (parts.Count < PartsAtOnce)
            {
                int read = await contents.ReadAtLeastAsync(buffer.AsMemory(0, BlockLength), BlockLength, throwOnEndOfStream: false, cancellation).ConfigureAwait(false);

                if (read == 0)
                {
                    break;
                }

                parts.Add(buffer[..read]);

                if (read < BlockLength)
                {
                    break;
                }
            }

            return parts;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

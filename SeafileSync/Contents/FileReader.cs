using System.Collections.Concurrent;
using SeafileSync.Http;
using SeafileSync.Objects;
using SeafileSync.Protocol;

namespace SeafileSync.Contents;

/// <summary>Reads any part of a file on the server, downloading only the blocks that part is in.</summary>
public sealed class FileReader(SyncClient client, BlockCache cache)
{
    /// <summary>How many blocks to download side by side, so that a long read is not held up by each round trip.</summary>
    private const int ParallelBlocks = 4;

    /// <summary>How many files' block lists to remember. They are small, but a scan can open thousands of files.</summary>
    private const int RememberedFiles = 256;

    private readonly ConcurrentDictionary<string, Layout> _layouts = [];

    /// <summary>Reads part of a file and hands it over in order, one block's worth at a time.</summary>
    /// <param name="fileId">The file's contents, by ID.</param>
    /// <param name="offset">Where to start.</param>
    /// <param name="length">How many bytes to read. Reading stops at the end of the file.</param>
    /// <param name="deliver">Receives each piece and its position in the file. Awaited before the next piece.</param>
    /// <param name="cancellation">Stops the read.</param>
    public async Task ReadAsync(
        string fileId,
        long offset,
        long length,
        Func<long, ReadOnlyMemory<byte>, CancellationToken, ValueTask> deliver,
        CancellationToken cancellation = default)
    {
        Layout layout = await GetLayoutAsync(fileId, cancellation).ConfigureAwait(false);
        long end = Math.Min(layout.Size, offset + length);

        if (offset >= end)
        {
            return;
        }

        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Queue<(int Index, Task<byte[]> Block)> ahead = [];
        int next = layout.IndexAt(offset);

        try
        {
            while (true)
            {
                while (ahead.Count < ParallelBlocks && next < layout.BlockIds.Count && layout.Starts[next] < end)
                {
                    ahead.Enqueue((next, cache.GetAsync(layout.BlockIds[next], client.GetBlockAsync, stop.Token)));
                    next++;
                }

                if (!ahead.TryPeek(out (int Index, Task<byte[]> Block) first))
                {
                    return;
                }

                byte[] block = await first.Block.ConfigureAwait(false);
                ahead.Dequeue();

                long start = layout.Starts[first.Index];
                long from = Math.Max(offset, start);
                long to = Math.Min(end, layout.Starts[first.Index + 1]);

                if (block.Length != layout.Starts[first.Index + 1] - start)
                {
                    throw new SeafileException(SeafileError.UnexpectedAnswer, "Part of a file is not as long as the server said.");
                }

                await deliver(from, block.AsMemory((int)(from - start), (int)(to - from)), cancellation).ConfigureAwait(false);
            }
        }
        finally
        {
            // Whatever is still arriving is no longer wanted. Wait for it to stop, ignoring how it ended.
            await stop.CancelAsync().ConfigureAwait(false);

            foreach ((_, Task<byte[]> block) in ahead)
            {
                await ((Task)block).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task<Layout> GetLayoutAsync(string fileId, CancellationToken cancellation)
    {
        if (_layouts.TryGetValue(fileId, out Layout? known))
        {
            return known;
        }

        FileObject file = await client.GetFileAsync(fileId, cancellation).ConfigureAwait(false);

        // A single block is as long as the file, which saves most small files a request.
        long[] sizes = file.BlockIds.Count switch
        {
            0 => [],
            1 => [file.Size],
            _ => await client.GetBlockSizesAsync(fileId, cancellation).ConfigureAwait(false),
        };

        Layout layout = Layout.Create(file, sizes);

        if (_layouts.Count >= RememberedFiles)
        {
            _layouts.Clear();
        }

        _layouts[fileId] = layout;
        return layout;
    }

    /// <summary>Where each of a file's blocks starts. <see cref="Starts"/> has one more item: the file's end.</summary>
    private sealed record Layout(long Size, IReadOnlyList<string> BlockIds, long[] Starts)
    {
        public static Layout Create(FileObject file, long[] sizes)
        {
            long[] starts = new long[sizes.Length + 1];

            for (int i = 0; i < sizes.Length; i++)
            {
                starts[i + 1] = starts[i] + sizes[i];
            }

            if (sizes.Length != file.BlockIds.Count || starts[^1] != file.Size || sizes.Any(size => size <= 0))
            {
                throw new SeafileException(SeafileError.UnexpectedAnswer, "A file's parts do not add up to its size.");
            }

            return new Layout(file.Size, file.BlockIds, starts);
        }

        /// <summary>The block that holds a position inside the file.</summary>
        public int IndexAt(long offset)
        {
            int found = Array.BinarySearch(Starts, offset);
            return found >= 0 ? found : ~found - 1;
        }
    }
}

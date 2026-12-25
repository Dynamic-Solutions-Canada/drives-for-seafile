using SeafileSync.Contents;

namespace SeafileSync.Tests;

internal static class BlockCacheTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("readers that want the same block share one download", SharesDownloads),
        ("the least recently used blocks are dropped first", DropsOldest),
        ("a failed download is tried again by the next reader", RetriesFailures),
        ("a download stops only when nobody is waiting for it", StopsWhenAbandoned),
        ("many readers at once with little room", SurvivesPressure),
    ];

    private static async Task SharesDownloads()
    {
        int downloads = 0;
        TaskCompletionSource<byte[]> arriving = new();
        BlockCache cache = new(100);

        Task<byte[]> Download(string id, CancellationToken cancellation)
        {
            Interlocked.Increment(ref downloads);
            return arriving.Task;
        }

        Task<byte[]>[] readers = [.. Enumerable.Range(0, 5).Select(_ => cache.GetAsync("a", Download, CancellationToken.None))];
        arriving.SetResult(new byte[10]);
        await Task.WhenAll(readers);
        await cache.GetAsync("a", Download, CancellationToken.None);
        Harness.Equal(1, downloads, "downloads");
    }

    private static async Task DropsOldest()
    {
        List<string> downloaded = [];
        BlockCache cache = new(20);

        Task<byte[]> Download(string id, CancellationToken cancellation)
        {
            downloaded.Add(id);
            return Task.FromResult(new byte[10]);
        }

        foreach (string id in new[] { "a", "b", "a", "c", "a", "b" })
        {
            await cache.GetAsync(id, Download, CancellationToken.None);
        }

        Harness.Same(["a", "b", "c", "b"], downloaded, "downloads");
    }

    private static async Task RetriesFailures()
    {
        BlockCache cache = new(100);
        await Harness.FailsAsync<IOException>(() => cache.GetAsync("a", (_, _) => throw new IOException(), CancellationToken.None), "the first download");
        byte[] block = await cache.GetAsync("a", (_, _) => Task.FromResult(new byte[3]), CancellationToken.None);
        Harness.Equal(3, block.Length, "length");
    }

    private static async Task StopsWhenAbandoned()
    {
        TaskCompletionSource stopped = new();
        BlockCache cache = new(100);

        async Task<byte[]> Download(string id, CancellationToken cancellation)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellation);
                return [];
            }
            finally
            {
                stopped.SetResult();
            }
        }

        using CancellationTokenSource first = new();
        using CancellationTokenSource second = new();
        Task<byte[]> one = cache.GetAsync("a", Download, first.Token);
        Task<byte[]> two = cache.GetAsync("a", Download, second.Token);

        await first.CancelAsync();
        await Harness.FailsAsync<OperationCanceledException>(() => one, "the first reader");
        await Task.Delay(50);
        Harness.Check(!stopped.Task.IsCompleted, "the download to go on for the second reader");

        await second.CancelAsync();
        await Harness.FailsAsync<OperationCanceledException>(() => two, "the second reader");
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static async Task SurvivesPressure()
    {
        BlockCache cache = new(25);

        async Task<byte[]> Download(string id, CancellationToken cancellation)
        {
            await Task.Delay(Random.Shared.Next(3), cancellation);
            return new byte[10];
        }

        await Parallel.ForEachAsync(Enumerable.Range(0, 5000), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, cancellation) =>
        {
            byte[] block = await cache.GetAsync($"block {i * 7919 % 6}", Download, cancellation);
            Harness.Equal(10, block.Length, "length");
        });
    }
}

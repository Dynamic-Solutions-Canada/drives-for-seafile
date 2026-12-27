namespace SeafileSync.Contents;

/// <summary>
/// Gives memory back to Windows once the app has become quiet. Moving files needs large pieces of memory for a moment, and
/// .NET keeps them for the next time, which for an app that waits all day in the tray can be hours away.
/// </summary>
/// <remarks>
/// It looks once a minute at how much was asked for since the last look. Only when that was little, and enough can be
/// gained, does it clean up, so it never gets in the way of files that are moving. The clean-up stops the app for a few
/// milliseconds, because little is left in use at such a time.
/// </remarks>
public static class QuietMemory
{
    /// <summary>What an app that only waits asks for in a minute at most.</summary>
    private const long QuietAllocations = 4 * 1024 * 1024;

    /// <summary>The least that .NET must hold for a clean-up to be worth it.</summary>
    private const long WorthIt = 16 * 1024 * 1024;

    /// <summary>
    /// How often to clean up in one quiet time. Once is not enough, because <see cref="BlockCache"/> lets go of its blocks at
    /// about the same moment, and that can be just after the first.
    /// </summary>
    private const int MostCleanUps = 3;

    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(1);

    /// <summary>Looks after the memory until it is stopped.</summary>
    /// <param name="cancellation">Stops it, which raises nothing.</param>
    public static async Task WatchAsync(CancellationToken cancellation)
    {
        long before = GC.GetTotalAllocatedBytes();
        int cleanUps = 0;

        while (!cancellation.IsCancellationRequested)
        {
            await Task.Delay(Pause, cancellation).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            long now = GC.GetTotalAllocatedBytes();
            bool isQuiet = now - before < QuietAllocations;
            before = now;

            if (!isQuiet)
            {
                cleanUps = 0;
            }
            else if (cleanUps < MostCleanUps && !cancellation.IsCancellationRequested)
            {
                // What is still there after the last one is in use.
                cleanUps++;
                GiveBack();
            }
        }
    }

    /// <summary>Cleans up if .NET holds enough memory for that to be worth it.</summary>
    /// <returns>Whether it cleaned up.</returns>
    public static bool GiveBack()
    {
        // All it holds counts, because nobody knows how much of that is still in use without cleaning up.
        if (GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes < WorthIt)
        {
            return false;
        }

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        return true;
    }
}

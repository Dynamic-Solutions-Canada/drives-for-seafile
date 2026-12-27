namespace SeafileSync.Protocol;

/// <summary>Lets one part wake another. Setting it several times before it is waited for counts once.</summary>
internal sealed class Signal
{
    // It is never disposed of, so that a late Set does no harm. Without its wait handle it holds nothing that needs it.
    private readonly SemaphoreSlim _semaphore = new(0, 1);

    public void Set()
    {
        try
        {
            _semaphore.Release();
        }
        catch (SemaphoreFullException)
        {
            // Set already.
        }
    }

    /// <summary>Waits until it is set, which also resets it.</summary>
    /// <returns>False when the time was over first.</returns>
    public Task<bool> WaitAsync(TimeSpan limit, CancellationToken cancellation) => _semaphore.WaitAsync(limit, cancellation);
}

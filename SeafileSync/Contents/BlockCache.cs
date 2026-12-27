namespace SeafileSync.Contents;

/// <summary>
/// Shares downloaded blocks between readers. Windows asks for a file in many small pieces, often several at once,
/// and a block has to be downloaded whole, so without this the same block would be fetched again and again.
/// </summary>
/// <param name="capacity">How many bytes of finished blocks to keep. Blocks still arriving are not counted.</param>
/// <param name="keepFor">
/// How long to keep finished blocks after the last read of any of them. One minute when left out: a program that still
/// reads a file asks far more often, and the app runs all day, so it must not hold on to them until it ends.
/// </param>
public sealed class BlockCache(long capacity = 64 * 1024 * 1024, TimeSpan? keepFor = null)
{
    private readonly TimeSpan _keepFor = keepFor ?? TimeSpan.FromMinutes(1);
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = [];

    /// <summary>Finished blocks, least recently used first.</summary>
    private readonly LinkedList<string> _order = [];

    private long _size;

    /// <summary>When a finished block was last read, as <see cref="Environment.TickCount64"/>.</summary>
    private long _lastUse;

    /// <summary>Whether <see cref="DropWhenIdleAsync"/> is waiting.</summary>
    private bool _isWatched;

    /// <summary>How many bytes of finished blocks are kept now.</summary>
    public long Size
    {
        get
        {
            lock (_lock)
            {
                return _size;
            }
        }
    }

    /// <summary>Returns a block, joining a download that is already under way or starting one.</summary>
    /// <param name="id">The block's ID.</param>
    /// <param name="download">Fetches it. Cancelled only once every reader waiting for the block has gone.</param>
    /// <param name="cancellation">Stops this reader waiting.</param>
    public async Task<byte[]> GetAsync(
        string id,
        Func<string, CancellationToken, Task<byte[]>> download,
        CancellationToken cancellation)
    {
        Entry entry = Join(id, download);

        try
        {
            return await entry.Block.WaitAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            Leave(id, entry);
        }
    }

    private Entry Join(string id, Func<string, CancellationToken, Task<byte[]>> download)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(id, out Entry? existing))
            {
                existing.Readers++;
                return existing;
            }

            CancellationTokenSource stop = new();
            // Started on another thread, because a download may do work before its first wait.
            Entry entry = new(Task.Run(() => download(id, stop.Token)), stop) { Readers = 1 };
            _entries.Add(id, entry);
            return entry;
        }
    }

    /// <summary>
    /// Notes that a reader is done with a block. The last one to leave a finished block hands it to the cache, and
    /// the last one to leave an unfinished or failed one drops it, so that the next reader starts afresh.
    /// </summary>
    private void Leave(string id, Entry entry)
    {
        lock (_lock)
        {
            entry.Readers--;

            // Another reader left first and the block was already dropped to make room.
            if (_entries.GetValueOrDefault(id) != entry)
            {
                return;
            }

            if (entry.Block.IsCompletedSuccessfully)
            {
                Touch(id, entry);
                return;
            }

            if (entry.Readers > 0)
            {
                return;
            }

            _entries.Remove(id);
        }

        // Outside the lock: cancelling can run the download's own clean-up here.
        entry.Stop.Cancel();
        // Nobody is left to see how it ended, so note the failure here or it is reported as unobserved.
        _ = entry.Block.ContinueWith(static block => _ = block.Exception, TaskScheduler.Default);
    }

    /// <summary>Marks a finished block as the most recently used and drops the oldest ones that no longer fit.</summary>
    private void Touch(string id, Entry entry)
    {
        if (entry.Place is null)
        {
            entry.Place = _order.AddLast(id);
            _size += entry.Block.Result.Length;
        }
        else
        {
            _order.Remove(entry.Place);
            _order.AddLast(entry.Place);
        }

        while (_size > capacity && _order.First is { } oldest)
        {
            Entry dropped = _entries[oldest.Value];
            _order.RemoveFirst();
            _entries.Remove(oldest.Value);
            _size -= dropped.Block.Result.Length;
        }

        _lastUse = Environment.TickCount64;

        if (!_isWatched && _size > 0)
        {
            _isWatched = true;
            _ = DropWhenIdleAsync();
        }
    }

    /// <summary>Waits until no block was read for a while, and then drops all finished ones.</summary>
    private async Task DropWhenIdleAsync()
    {
        TimeSpan left = _keepFor;

        while (left > TimeSpan.Zero)
        {
            await Task.Delay(left).ConfigureAwait(false);

            lock (_lock)
            {
                left = _keepFor - TimeSpan.FromMilliseconds(Environment.TickCount64 - _lastUse);

                if (left <= TimeSpan.Zero)
                {
                    DropFinished();
                    _isWatched = false;
                }
            }
        }
    }

    /// <summary>Drops every finished block. A reader that has one at this moment keeps it until it is done.</summary>
    private void DropFinished()
    {
        foreach (string id in _order)
        {
            _entries.Remove(id);
        }

        _order.Clear();
        _size = 0;
    }

    private sealed class Entry(Task<byte[]> block, CancellationTokenSource stop)
    {
        public Task<byte[]> Block { get; } = block;

        public CancellationTokenSource Stop { get; } = stop;

        public int Readers { get; set; }

        /// <summary>Where the block is in the order of use, once it has finished.</summary>
        public LinkedListNode<string>? Place { get; set; }
    }
}

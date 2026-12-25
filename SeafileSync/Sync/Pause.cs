namespace SeafileSync.Sync;

/// <summary>Keeps rounds away from a library's folder for as long as anyone asks for it.</summary>
internal sealed class Pause
{
    private readonly Lock _lock = new();
    private int _count;
    private TaskCompletionSource _over = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsOn
    {
        get
        {
            lock (_lock)
            {
                return _count > 0;
            }
        }
    }

    /// <summary>Starts a pause, or adds to one. It is over once everything this returned is disposed.</summary>
    public IDisposable Begin()
    {
        lock (_lock)
        {
            if (_count++ == 0)
            {
                _over = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        return new Part(this);
    }

    /// <summary>Waits until there is no pause.</summary>
    public Task WaitAsync(CancellationToken cancellation)
    {
        lock (_lock)
        {
            return _count == 0 ? Task.CompletedTask : _over.Task.WaitAsync(cancellation);
        }
    }

    private void End()
    {
        lock (_lock)
        {
            if (--_count == 0)
            {
                _over.SetResult();
            }
        }
    }

    private sealed class Part(Pause pause) : IDisposable
    {
        private int _isOver;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isOver, 1) == 0)
            {
                pause.End();
            }
        }
    }
}

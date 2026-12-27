namespace SeafileSync.Sync;

/// <summary>
/// Keeps track of the folders in which something may have changed here, so that a round looks there and not through the whole
/// library. Every method may be called from any thread, but only one round goes on at a time.
/// </summary>
/// <param name="clock">The clock.</param>
/// <param name="lookAtAllEvery">After how long a round looks everywhere in any case.</param>
internal sealed class NoticedFolders(TimeProvider clock, TimeSpan lookAtAllEvery)
{
    private readonly Lock _lock = new();

    /// <summary>The folders to look at in the next round. Null for all of them, as after a start.</summary>
    private HashSet<string>? _noticed;

    /// <summary>
    /// Where the round that is going on looks. Empty when none is, and null when it looks at every folder. During a round it
    /// only ever grows.
    /// </summary>
    private HashSet<string>? _underWay = [];

    /// <summary>When everything was last looked through.</summary>
    private long _lookedAtAll = clock.GetTimestamp();

    /// <summary>Whether something was noticed since the last round began, or it is time to look everywhere again.</summary>
    public bool IsAny
    {
        get
        {
            lock (_lock)
            {
                return _noticed is not { Count: 0 } || IsTimeForAll;
            }
        }
    }

    /// <summary>Where the round that is going on looks, or null for everywhere.</summary>
    public IReadOnlyCollection<string>? UnderWay
    {
        get
        {
            lock (_lock)
            {
                return _underWay is null ? null : [.. _underWay];
            }
        }
    }

    private bool IsTimeForAll => clock.GetElapsedTime(_lookedAtAll) >= lookAtAllEvery;

    /// <summary>Notes folders for the next round.</summary>
    /// <param name="folders">The folders, or null when it could be any.</param>
    public void Notice(IEnumerable<string>? folders)
    {
        lock (_lock)
        {
            if (folders is null)
            {
                _noticed = null;
            }
            else
            {
                _noticed?.UnionWith(folders);
            }
        }
    }

    /// <summary>Begins a round, which looks at everything that was noticed.</summary>
    /// <param name="held">What it looks at as well.</param>
    public void Begin(IEnumerable<string> held)
    {
        lock (_lock)
        {
            _underWay = IsTimeForAll ? null : _noticed;
            _underWay?.UnionWith(held);
            _noticed = [];
        }
    }

    /// <summary>Ends the round. What it left undone has to be noted again before.</summary>
    public void End()
    {
        lock (_lock)
        {
            _underWay = [];
        }
    }

    /// <summary>Has the round look at these folders as well.</summary>
    public void Add(IEnumerable<string> folders)
    {
        lock (_lock)
        {
            _underWay?.UnionWith(folders);
        }
    }

    /// <summary>Notes that everything is being looked through now.</summary>
    public void LookAtAll()
    {
        lock (_lock)
        {
            _lookedAtAll = clock.GetTimestamp();
        }
    }

    /// <summary>
    /// Has the rest of the round look everywhere, because someone gave a folder another path. What was noticed in it before
    /// has the old one.
    /// </summary>
    public void Widen()
    {
        lock (_lock)
        {
            _underWay = null;
        }
    }

    /// <summary>
    /// The same after the app itself moved a folder. Something can have changed in it just before, and was noticed under the
    /// old path for the next round, so that one looks everywhere as well.
    /// </summary>
    public void ForgetPaths()
    {
        Widen();
        Notice(null);
    }

    /// <summary>The folders in which something may be unsent.</summary>
    /// <param name="held">Those in which something is held back.</param>
    /// <returns>Null for all of them.</returns>
    public HashSet<string>? FindUnsent(IEnumerable<string> held)
    {
        lock (_lock)
        {
            return _noticed is null || _underWay is null ? null : [.. _noticed, .. _underWay, .. held];
        }
    }
}

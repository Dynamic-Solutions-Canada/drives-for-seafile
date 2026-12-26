using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>
/// Decides when deletions made on one side may go on to the other, so that a mistake does not empty a library for
/// everyone.
/// </summary>
/// <param name="clock">Tells the time.</param>
/// <param name="synced">Remembers what someone has to agree to, so that the question outlasts the app.</param>
/// <param name="mark">As what it is remembered there.</param>
/// <param name="asksForMost">
/// Whether someone also has to agree when it is most of what is synced, however few files that are. True for an ordinary
/// folder, in which a mistake or another program can delete years of work that is only a few dozen files.
/// </param>
internal sealed class DeletionGuard(TimeProvider clock, SyncedTree synced, ItemMark mark, bool asksForMost = false)
{
    /// <summary>How long nothing may have been deleted before a deletion counts as over.</summary>
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1.5);

    /// <summary>
    /// The longest to wait for that. A program that deletes something every second would otherwise keep everything
    /// else here from being saved.
    /// </summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How long a saved deletion counts towards the limit. Windows can take long over one large deletion, and then it
    /// arrives in many small parts.
    /// </summary>
    private static readonly TimeSpan CountedFor = TimeSpan.FromMinutes(10);

    private readonly Lock _lock = new();
    private readonly Queue<(long At, int Files)> _saved = [];
    private readonly HashSet<long> _meant = [];
    private long? _first;
    private long _last;

    /// <summary>What someone has to agree to, and what they agreed to, by key.</summary>
    private HashSet<long> _held = [.. synced.MarkedAs(mark)];
    private readonly HashSet<long> _allowed = [];

    /// <summary>
    /// True while things are being deleted. What is gone by then is only part of it, so neither its size nor what
    /// comes in its place can be judged yet.
    /// </summary>
    public bool IsUnderWay
    {
        get
        {
            lock (_lock)
            {
                return _first is { } first && clock.GetElapsedTime(_last) < Quiet && clock.GetElapsedTime(first) < LongestWait;
            }
        }
    }

    /// <summary>
    /// How many files may be deleted now without someone agreeing first, besides those they agreed to. Ask before anything
    /// is written down as deleted, because half is reckoned from what is synced.
    /// </summary>
    public int Allowance
    {
        get
        {
            lock (_lock)
            {
                while (_saved.TryPeek(out (long At, int) oldest) && clock.GetElapsedTime(oldest.At) >= CountedFor)
                {
                    _saved.Dequeue();
                }

                int saved = _saved.Sum(deletion => deletion.Files);
                return Math.Max(0, FindLimit(saved) - saved);
            }
        }
    }

    /// <summary>How many files may be deleted within <see cref="CountedFor"/> altogether.</summary>
    /// <param name="saved">How many of them are deleted already, and so are missing from what is synced now.</param>
    private int FindLimit(int saved)
    {
        if (!asksForMost)
        {
            return LibrarySync.MostDeletions;
        }

        int half = (synced.CountFiles() + saved) / 2;
        return Math.Clamp(half, LibrarySync.FewDeletions, LibrarySync.MostDeletions);
    }

    /// <summary>Notes that something was deleted just now.</summary>
    public void Notice()
    {
        lock (_lock)
        {
            if (_first is null || clock.GetElapsedTime(_last) >= Quiet)
            {
                _first = clock.GetTimestamp();
            }

            _last = clock.GetTimestamp();
        }
    }

    /// <summary>What someone has to agree to.</summary>
    public IReadOnlyList<long> Held
    {
        get
        {
            lock (_lock)
            {
                return [.. _held];
            }
        }
    }

    /// <summary>Notes what cannot be deleted before someone agrees.</summary>
    public void Hold(IEnumerable<long> keys)
    {
        lock (_lock)
        {
            SetHeld([.. keys]);
        }
    }

    private void SetHeld(HashSet<long> keys)
    {
        if (_held.SetEquals(keys))
        {
            return;
        }

        synced.InTransaction(() =>
        {
            foreach (long key in _held.Except(keys))
            {
                synced.Unmark(key, mark);
            }

            foreach (long key in keys.Except(_held))
            {
                synced.Mark(key, mark);
            }
        });
        _held = keys;
    }

    /// <summary>
    /// Notes that someone agreed to what is held. It covers only that, however long it takes to be saved: what is
    /// deleted afterwards is asked about again.
    /// </summary>
    public void Allow()
    {
        lock (_lock)
        {
            _allowed.UnionWith(_held);
            SetHeld([]);
            _saved.Clear();
        }
    }

    /// <summary>Whether someone agreed that an item goes.</summary>
    public bool IsAllowed(long key)
    {
        lock (_lock)
        {
            return _allowed.Contains(key);
        }
    }

    /// <summary>Notes that this many files were deleted without asking.</summary>
    public void Pass(int files)
    {
        lock (_lock)
        {
            if (files > 0)
            {
                _saved.Enqueue((clock.GetTimestamp(), files));
            }
        }
    }

    /// <summary>Notes that a folder is being deleted by someone who knows that it is not empty.</summary>
    public void Mean(long folder)
    {
        lock (_lock)
        {
            _meant.Add(folder);
        }
    }

    /// <summary>Whether <see cref="Mean"/> was called for a folder that is gone.</summary>
    public bool IsMeant(long folder)
    {
        lock (_lock)
        {
            return _meant.Contains(folder);
        }
    }

    /// <summary>Forgets what was meant for a folder that is still there, or everything that was meant or agreed to.</summary>
    public void Keep(long? folder = null)
    {
        lock (_lock)
        {
            if (folder is { } one)
            {
                _meant.Remove(one);
            }
            else
            {
                _meant.Clear();
                _allowed.Clear();
                SetHeld([]);
            }
        }
    }
}

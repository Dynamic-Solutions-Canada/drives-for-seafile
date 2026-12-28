namespace SeafileSync.Sync;

/// <summary>Which way a file goes.</summary>
public enum TransferDirection
{
    Upload,

    Download,
}

/// <summary>How many files are on their way.</summary>
/// <param name="Uploads">Files that are being sent, together with those that have their turn after them.</param>
/// <param name="Downloads">The same for files that are being downloaded.</param>
public readonly record struct TransferCounts(int Uploads, int Downloads)
{
    public bool IsNone => Uploads == 0 && Downloads == 0;

    public static TransferCounts operator +(TransferCounts first, TransferCounts second) => Add(first, second);

    public static TransferCounts Add(TransferCounts first, TransferCounts second) =>
        new(first.Uploads + second.Uploads, first.Downloads + second.Downloads);
}

/// <summary>
/// Counts the files that are being sent and downloaded, for showing it. It is only shown once it took a moment, and for a
/// moment longer, so that small files neither make it flicker nor show at all.
/// </summary>
public sealed class Transfers : IDisposable
{
    /// <summary>How long files have to be on their way before that is shown.</summary>
    public static readonly TimeSpan ShowAfter = TimeSpan.FromSeconds(1);

    /// <summary>How long it stays shown afterwards. Another file that comes meanwhile goes on from there.</summary>
    public static readonly TimeSpan ShowLonger = TimeSpan.FromSeconds(1);

    /// <summary>How often to look whether something else is to be shown.</summary>
    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(500);

    private readonly TimeProvider _clock;
    private readonly Lock _lock = new();
    private readonly Way _uploads = new();
    private readonly Way _downloads = new();

    /// <summary>Only runs while there is something to show, or soon may be.</summary>
    private readonly ITimer _timer;

    private bool _isLooking;
    private bool _isDisposed;
    private TransferCounts _announced;

    /// <param name="clock">Tells the time. The computer's own when null.</param>
    public Transfers(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _timer = _clock.CreateTimer(_ => Look(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Raised, on any thread, when <see cref="Shown"/> changed. A few times a second at most.</summary>
    public event Action? Changed;

    /// <summary>What to show now.</summary>
    public TransferCounts Shown
    {
        get
        {
            lock (_lock)
            {
                return new TransferCounts(ShownOf(_uploads), ShownOf(_downloads));
            }
        }
    }

    /// <summary>Notes that a file's contents are on their way.</summary>
    /// <param name="direction">Which way.</param>
    /// <param name="file">
    /// Tells the file from others, by equality. Several parts of one that are on their way together count as one file.
    /// </param>
    /// <returns>To be disposed of when that is over, however it ended.</returns>
    public IDisposable Begin(TransferDirection direction, object file)
    {
        Way way = WayOf(direction);

        lock (_lock)
        {
            if (way.Moving.Count == 0 && !IsLingering(way))
            {
                way.Began = _clock.GetTimestamp();
            }

            way.Moving[file] = way.Moving.GetValueOrDefault(file) + 1;
            StartLooking();
        }

        return new Ending(() => End(way, file));
    }

    /// <summary>
    /// Notes how many files are to be sent or downloaded one after another. That alone shows nothing: it is what is counted
    /// while any file is on its way.
    /// </summary>
    /// <returns>To be disposed of when nothing more comes of it.</returns>
    public TransferQueue Queue(TransferDirection direction, int files = 0)
    {
        TransferQueue queue = new(this, direction);
        queue.Add(files);
        return queue;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _isDisposed = true;
        }

        _timer.Dispose();
    }

    /// <summary>Changes how many files are waiting for their turn or on their way.</summary>
    internal void Expect(TransferDirection direction, int files)
    {
        lock (_lock)
        {
            WayOf(direction).Expected += files;
        }
    }

    private Way WayOf(TransferDirection direction) => direction == TransferDirection.Upload ? _uploads : _downloads;

    private void End(Way way, object file)
    {
        lock (_lock)
        {
            if (--way.Moving[file] == 0)
            {
                way.Moving.Remove(file);
            }

            way.Ended = _clock.GetTimestamp();
        }
    }

    /// <summary>
    /// The files on their way and those after them. Some are on their way without having been waited for, such as one that a
    /// program opens, so either number can be the larger one.
    /// </summary>
    private static int CountOf(Way way) => Math.Max(way.Moving.Count, way.Expected);

    private int ShownOf(Way way)
    {
        if (way.Moving.Count > 0)
        {
            return _clock.GetElapsedTime(way.Began) >= ShowAfter ? CountOf(way) : 0;
        }

        // One that was over before it was shown is not shown now either.
        return IsLingering(way) && _clock.GetElapsedTime(way.Began, way.Ended!.Value) >= ShowAfter ? Math.Max(1, way.Expected) : 0;
    }

    /// <summary>Whether nothing is on its way, but was a moment ago.</summary>
    private bool IsLingering(Way way) => way.Moving.Count == 0 && way.Ended is { } ended && _clock.GetElapsedTime(ended) < ShowLonger;

    /// <summary>Only while the lock is held.</summary>
    private void StartLooking()
    {
        if (!_isLooking && !_isDisposed)
        {
            _isLooking = true;
            _timer.Change(LookEvery, LookEvery);
        }
    }

    private void Look()
    {
        lock (_lock)
        {
            if (_isDisposed)
            {
                return;
            }

            if (_uploads.Moving.Count == 0 && _downloads.Moving.Count == 0 && !IsLingering(_uploads) && !IsLingering(_downloads))
            {
                _isLooking = false;
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }

            TransferCounts shown = new(ShownOf(_uploads), ShownOf(_downloads));

            if (shown == _announced)
            {
                return;
            }

            _announced = shown;
        }

        Changed?.Invoke();
    }

    /// <summary>What is known about one direction.</summary>
    private sealed class Way
    {
        /// <summary>The files on their way, and in how many parts.</summary>
        public Dictionary<object, int> Moving { get; } = [];

        public int Expected { get; set; }

        /// <summary>When the first of those on their way began, as a timestamp of the clock.</summary>
        public long Began { get; set; }

        /// <summary>When the last one ended. Null when there never was one.</summary>
        public long? Ended { get; set; }
    }

    /// <summary>Does something once when it is disposed of.</summary>
    private sealed class Ending(Action end) : IDisposable
    {
        private Action? _end = end;

        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}

/// <summary>Files that are sent or downloaded one after another, for <see cref="Transfers"/>.</summary>
public sealed class TransferQueue : IDisposable
{
    private readonly Transfers _transfers;
    private readonly TransferDirection _direction;
    private readonly Lock _lock = new();
    private int _files;
    private bool _isOver;

    internal TransferQueue(Transfers transfers, TransferDirection direction) => (_transfers, _direction) = (transfers, direction);

    /// <summary>Notes that more files are to come.</summary>
    public void Add(int files) => Change(files);

    /// <summary>Notes that a file is done with, whether or not it got across.</summary>
    public void Done() => Change(-1);

    /// <summary>Notes that none of the rest will come. Files that are added later do not count.</summary>
    public void Dispose()
    {
        lock (_lock)
        {
            Change(-_files);
            _isOver = true;
        }
    }

    private void Change(int files)
    {
        lock (_lock)
        {
            // Whoever looks for files may not have heard yet that it is over, and nobody would take off what is added now.
            if (_isOver)
            {
                return;
            }

            int change = Math.Max(files, -_files);
            _files += change;
            _transfers.Expect(_direction, change);
        }
    }
}

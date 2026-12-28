using System.Security.Cryptography;
using SeafileSync.Contents;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Sync;

namespace SeafileSync.Folders;

/// <summary>A download that is complete and waits beside its place.</summary>
/// <param name="Path">Where it is, as a full path.</param>
/// <param name="Item">What it is.</param>
/// <param name="Checksum">The checksum of its contents.</param>
internal sealed record ArrivedFile(string Path, DiskItem Item, string Checksum);

/// <summary>
/// Downloads the files that an ordinary folder is to get. This goes on beside the rounds, so that one large file holds up
/// nothing else, and a round puts in place what has arrived.
/// </summary>
/// <param name="reader">Reads files on the server.</param>
/// <param name="disk">The disk.</param>
/// <param name="folder">The folder's full path.</param>
/// <param name="clock">Tells the time.</param>
/// <param name="transfers">Counts what is being downloaded.</param>
public sealed class FileDownloads(FileReader reader, IDisk disk, string folder, TimeProvider clock, Transfers transfers) : IArrivingContents, IAsyncDisposable
{
    /// <summary>
    /// How much room downloads leave on the disk, in bytes. Windows itself gets into trouble when nothing at all is left.
    /// </summary>
    public const long RoomKept = 1_000_000_000;

    /// <summary>How many files to download side by side. For small ones most of the time goes into waiting for answers.</summary>
    private const int SideBySide = 4;

    /// <summary>Files from this length on, in bytes, are downloaded one after another. Each of them uses several connections.</summary>
    private const long LargeFile = 8 * 1024 * 1024;

    /// <summary>How much is downloaded before the disk is asked again for room. Other programs use it too.</summary>
    private const long AskEvery = 8 * 1024 * 1024;

    /// <summary>
    /// How often at most to say that files arrived while more are on their way. Each time a round looks through the folder.
    /// </summary>
    private static readonly TimeSpan TellEvery = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How often in a row a file fails before it is left alone. Once is nothing: its folder may have been renamed just then,
    /// or a program may have looked at the download.
    /// </summary>
    private const int FailuresInRow = 2;

    /// <summary>How long a file is left alone that failed that often although the server could be reached.</summary>
    private static readonly TimeSpan TryAgainAfter = TimeSpan.FromMinutes(10);

    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _largeFiles = new(1, 1);

    /// <summary>What is wanted, by contents, and one of the places it is wanted in.</summary>
    private Dictionary<string, (string Path, FolderEntry File)> _wanted = [];

    private readonly Dictionary<string, ArrivedFile> _arrived = [];
    private readonly Dictionary<string, Partial> _partials = [];

    /// <summary>When a file failed last, by contents, and how many times in a row.</summary>
    private readonly Dictionary<string, (long At, int Times)> _failed = [];

    private Task _work = Task.CompletedTask;

    /// <summary>The task itself ends a moment after this does.</summary>
    private bool _isWorking;

    /// <summary>
    /// Whether another round is due although nothing arrived. One ended meanwhile, which can want other files than those that
    /// are on their way, or a file failed for the first time.
    /// </summary>
    private bool _needsRound;

    /// <summary>Stops the downloads that are going on, but none after them.</summary>
    private CancellationTokenSource? _workStop;

    private long _lastTold;
    private volatile bool _isShortOfRoom;

    /// <summary>
    /// Raised, on any thread, when another round is due: files arrived that it can put in place, or the last one wanted
    /// others than those that were on their way, or a file failed that is to be tried again at once.
    /// </summary>
    public event Action? Arrived;

    /// <summary>Raised, on any thread, with a file that could not be downloaded although the server could be reached, and why.</summary>
    public event Action<string, Exception>? Refused;

    /// <summary>Whether the last attempt ended because the disk is almost full.</summary>
    public bool IsShortOfRoom => _isShortOfRoom;

    /// <summary>Whether anything is being downloaded.</summary>
    public bool IsWorking
    {
        get
        {
            lock (_lock)
            {
                return _isWorking;
            }
        }
    }

    /// <summary>How many files the server could not give lately, although it could be reached.</summary>
    public int Failed
    {
        get
        {
            lock (_lock)
            {
                return _failed.Count(file => file.Value.Times >= FailuresInRow && _wanted.ContainsKey(file.Key));
            }
        }
    }

    public void BeginLook()
    {
        lock (_lock)
        {
            _wanted = [];
        }
    }

    public bool IsHere(string path, FolderEntry file)
    {
        lock (_lock)
        {
            _wanted.TryAdd(file.Id, (path, file));

            if (_arrived.TryGetValue(file.Id, out ArrivedFile? arrived))
            {
                if (IsStillThere(arrived))
                {
                    return true;
                }

                _arrived.Remove(file.Id);
            }

            return false;
        }
    }

    /// <summary>A download that is complete, or null. It stays one until <see cref="Placed"/>.</summary>
    internal ArrivedFile? Find(string contentsId)
    {
        lock (_lock)
        {
            return _arrived.GetValueOrDefault(contentsId);
        }
    }

    /// <summary>Notes that a download was put in its place. Another place with the same contents has to ask for them again.</summary>
    internal void Placed(string contentsId)
    {
        lock (_lock)
        {
            _wanted.Remove(contentsId);
            _arrived.Remove(contentsId);
        }
    }

    /// <summary>Whether a file with a download's name is one that is still needed.</summary>
    /// <param name="path">The file's full path.</param>
    internal bool IsNeeded(string path)
    {
        lock (_lock)
        {
            return _arrived.Values.Any(file => file.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
                || _partials.Values.Any(file => file.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Downloads what the last look at the server's changes wanted, unless that is going on already, and clears away what it
    /// did not want any more.
    /// </summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            if (_isWorking)
            {
                _needsRound = true;
                return;
            }

            ClearUnwanted();
            (string Path, FolderEntry File)[] missing = [.. _wanted.Values.Where(wanted => !_arrived.ContainsKey(wanted.File.Id) && !IsLeftAlone(wanted.File.Id))];

            if (missing.Length > 0)
            {
                _lastTold = clock.GetTimestamp();
                CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                (_isWorking, _needsRound) = (true, false);
                (_workStop, _work) = (stop, Task.Run(() => DownloadAsync(missing, stop)));
            }
        }
    }

    /// <summary>Stops downloading until the next <see cref="Start"/>, which goes on where this left off.</summary>
    public void Pause()
    {
        lock (_lock)
        {
            _workStop?.Cancel();
        }
    }

    /// <summary>Waits until nothing is being downloaded.</summary>
    public Task WhenIdleAsync()
    {
        lock (_lock)
        {
            return _work;
        }
    }

    /// <summary>Has files that failed tried again at once, for when the person asks for it.</summary>
    public void Refresh()
    {
        lock (_lock)
        {
            _failed.Clear();
        }
    }

    /// <summary>Stops everything and clears away what is not finished.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        lock (_lock)
        {
            _wanted = [];
            ClearUnwanted();
        }

        _largeFiles.Dispose();
        _stop.Dispose();
    }

    private bool IsLeftAlone(string contentsId)
    {
        if (!_failed.TryGetValue(contentsId, out (long At, int Times) failed) || failed.Times < FailuresInRow)
        {
            return false;
        }

        if (clock.GetElapsedTime(failed.At) < TryAgainAfter)
        {
            return true;
        }

        _failed.Remove(contentsId);
        return false;
    }

    /// <summary>Downloads these files. Never fails: what did not arrive is wanted again the next time.</summary>
    /// <param name="files">The files, and where they go.</param>
    /// <param name="stop">Stops it. Disposed at the end.</param>
    private async Task DownloadAsync((string Path, FolderEntry File)[] files, CancellationTokenSource stop)
    {
        _isShortOfRoom = false;
        using TransferQueue queue = transfers.Queue(TransferDirection.Download, files.Length);

        try
        {
            await Parallel.ForEachAsync(
                files,
                new ParallelOptions { MaxDegreeOfParallelism = SideBySide, CancellationToken = stop.Token },
                async (wanted, token) =>
                {
                    await TryDownloadAsync(wanted.Path, wanted.File, token).ConfigureAwait(false);
                    queue.Done();
                }).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or SeafileException or NoRoomException)
        {
            // The next round starts it again, and what arrived until now is put in place meanwhile.
            _isShortOfRoom = e is NoRoomException;
        }
        finally
        {
            lock (_lock)
            {
                _isWorking = false;
                _workStop = null;
                stop.Dispose();
            }
        }

        Tell(isLast: true);
    }

    private async Task TryDownloadAsync(string path, FolderEntry file, CancellationToken cancellation)
    {
        bool isLarge = file.Size >= LargeFile;

        if (isLarge)
        {
            await _largeFiles.WaitAsync(cancellation).ConfigureAwait(false);
        }

        try
        {
            ArrivedFile arrived = await DownloadAsync(path, file, cancellation).ConfigureAwait(false);

            lock (_lock)
            {
                _partials.Remove(file.Id, out Partial? done);
                done?.Dispose();
                _arrived[file.Id] = arrived;
                _failed.Remove(file.Id);
            }

            Tell(isLast: false);
        }
        catch (Exception e) when (e is not (OperationCanceledException or NoRoomException) && e is not SeafileException { IsTemporary: true } and not SeafileException { Error: SeafileError.SignInRejected })
        {
            // It is only this one, because the server cannot give it or the disk refuses it. The others go on.
            lock (_lock)
            {
                // Someone may have taken away the folder it was to go into, and then nothing is wrong with the file.
                if (HasFolder(path))
                {
                    int times = _failed.GetValueOrDefault(file.Id).Times + 1;
                    _failed[file.Id] = (clock.GetTimestamp(), times);

                    // Each failure asks for one round. If it were due for as long as there are such files, rounds would follow
                    // each other without a pause while the server is in trouble.
                    _needsRound |= times < FailuresInRow;
                }

                if (_partials.Remove(file.Id, out Partial? partial))
                {
                    Discard(partial.Path);
                    partial.Dispose();
                }
            }

            Refused?.Invoke(path, e);
        }
        finally
        {
            if (isLarge)
            {
                _largeFiles.Release();
            }
        }
    }

    /// <summary>Downloads one file, going on where an earlier attempt was interrupted.</summary>
    private async Task<ArrivedFile> DownloadAsync(string path, FolderEntry file, CancellationToken cancellation)
    {
        Partial partial = PartialFor(path, file.Id);
        RequireRoom(partial.Path, file.Size - partial.Length);

        using (transfers.Begin(TransferDirection.Download, partial))
        using (Stream contents = disk.OpenDownload(partial.Path))
        {
            if (contents.Position != partial.Length)
            {
                throw new IOException("A download is not as it was left.");
            }

            // To the end of what the server has, whatever length the folder says.
            await reader.ReadAsync(file.Id, partial.Length, long.MaxValue - partial.Length, WriteAsync, cancellation).ConfigureAwait(false);
            disk.Secure(contents);

            async ValueTask WriteAsync(long position, ReadOnlyMemory<byte> piece, CancellationToken stop)
            {
                if (position / AskEvery != (position + piece.Length) / AskEvery)
                {
                    RequireRoom(partial.Path, file.Size - position);
                }

                await contents.WriteAsync(piece, stop).ConfigureAwait(false);
                partial.Note(piece.Span);
            }
        }

        DiskItem item = disk.Find(partial.Path) ?? throw new IOException("A download disappeared.");

        if (item.Size != partial.Length)
        {
            throw new IOException("A download is not as long as what was written.");
        }

        item = disk.SetDate(partial.Path, item, DiskItem.Possible(file.Modified)) ?? throw new IOException("A download changed.");
        return new ArrivedFile(partial.Path, item, partial.Finish());
    }

    private Partial PartialFor(string path, string contentsId)
    {
        lock (_lock)
        {
            if (_partials.TryGetValue(contentsId, out Partial? known))
            {
                if (disk.Find(known.Path)?.Size == known.Length)
                {
                    return known;
                }

                // It went away with its folder, or the connection broke in the middle of writing.
                Discard(known.Path);
                known.Dispose();
            }

            return _partials[contentsId] = new Partial(Path.Combine(FolderOf(path), DownloadNames.Create()));
        }
    }

    /// <summary>The full path of the folder that a file goes into.</summary>
    private string FolderOf(string path) => Path.GetDirectoryName(Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar)))!;

    private bool HasFolder(string path)
    {
        try
        {
            return disk.IdentityOf(FolderOf(path)) is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void RequireRoom(string path, long length)
    {
        if (disk.FreeSpace(Path.GetDirectoryName(path)!) - length < RoomKept)
        {
            throw new NoRoomException();
        }
    }

    private bool IsStillThere(ArrivedFile arrived)
    {
        try
        {
            return disk.Find(arrived.Path)?.Stamp == arrived.Item.Stamp;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes what is here and nobody wants any more. Only while nothing is being downloaded.</summary>
    private void ClearUnwanted()
    {
        foreach (string id in _arrived.Keys.Where(id => !_wanted.ContainsKey(id)).ToArray())
        {
            _arrived.Remove(id, out ArrivedFile? file);
            Discard(file!.Path);
        }

        foreach (string id in _partials.Keys.Where(id => !_wanted.ContainsKey(id)).ToArray())
        {
            _partials.Remove(id, out Partial? partial);
            Discard(partial!.Path);
            partial.Dispose();
        }
    }

    /// <summary>Deletes a download. If that is not possible now, the next look through the folder does it.</summary>
    private void Discard(string path)
    {
        try
        {
            if (disk.Find(path) is { } item)
            {
                disk.Delete(path, item);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is hidden, never sent, and recognised by its name later.
        }
    }

    /// <summary>Says that another round is due, but not for each of a thousand small files.</summary>
    private void Tell(bool isLast)
    {
        lock (_lock)
        {
            bool isDue = isLast
                ? _arrived.Count > 0 || _needsRound
                : clock.GetElapsedTime(_lastTold) >= TellEvery;

            if (!isDue)
            {
                return;
            }

            _lastTold = clock.GetTimestamp();
        }

        Arrived?.Invoke();
    }

    /// <summary>The disk would be almost full.</summary>
    private sealed class NoRoomException() : Exception("There is too little space left on the disk.");

    /// <summary>A file of which some has arrived.</summary>
    /// <param name="path">Where it is, as a full path.</param>
    private sealed class Partial(string path) : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public string Path => path;

        public long Length { get; private set; }

        public void Note(ReadOnlySpan<byte> piece)
        {
            _hash.AppendData(piece);
            Length += piece.Length;
        }

        public string Finish() => Convert.ToHexStringLower(_hash.GetHashAndReset());

        public void Dispose() => _hash.Dispose();
    }
}

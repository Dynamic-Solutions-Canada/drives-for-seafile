namespace CloudDrives;

/// <summary>
/// Tells when something in a drive or a synced folder was changed on this computer. Copying a folder or saving a document makes many
/// changes in a row, so it reports once things have been quiet for a moment.
/// </summary>
internal sealed class ChangeWatcher : IDisposable
{
    /// <summary>
    /// How many changes Windows may queue up for us, as memory. Copying many small files makes thousands in a moment, and
    /// once this is full, every folder has to be looked through instead.
    /// </summary>
    private const int WatchBuffer = 1024 * 1024;

    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    /// <summary>The longest to wait for quiet, for a program that never stops writing.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(10);

    private readonly string _folder;
    private readonly Func<string?, bool, bool> _noticed;
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private readonly Lock _lock = new();
    private DateTime? _since;

    /// <param name="folder">The folder.</param>
    /// <param name="noticed">
    /// Told at once about each change, with the path of what changed relative to the folder, or null when it could be
    /// anywhere, and whether it is gone from there. Answers whether it matters.
    /// </param>
    /// <param name="settled">Called once things are quiet after changes.</param>
    public ChangeWatcher(string folder, Func<string?, bool, bool> noticed, Action settled)
    {
        (_folder, _noticed) = (folder, noticed);
        _timer = new Timer(_ =>
        {
            lock (_lock)
            {
                _since = null;
            }

            settled();
        });
        _watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = WatchBuffer,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        _watcher.Created += (_, change) => Notice(change.FullPath);
        _watcher.Changed += (_, change) => Notice(change.FullPath);
        _watcher.Deleted += (_, change) => Notice(change.FullPath, isGone: true);
        _watcher.Renamed += (_, change) =>
        {
            Notice(change.OldFullPath);
            Notice(change.FullPath);
        };

        // Windows had more to report than fits, so it could be anything.
        _watcher.Error += (_, _) => Notice(null);
    }

    /// <summary>False once Windows stopped telling, because the folder went away.</summary>
    public bool IsWatching => _watcher.EnableRaisingEvents;

    public void Start() => _watcher.EnableRaisingEvents = true;

    public void Dispose()
    {
        _watcher.Dispose();
        _timer.Dispose();
    }

    /// <summary>
    /// Where something is in the drive, or null when that cannot be told. An old program can use short names, such as
    /// "PROGRA~1", and then Windows reports those.
    /// </summary>
    private string? InDrive(string fullPath)
    {
        string path = Path.GetRelativePath(_folder, fullPath);

        if (!path.Contains('~', StringComparison.Ordinal))
        {
            return path;
        }

        // The item itself may be gone, but only the folder it is or was in matters.
        string parent = Path.GetDirectoryName(fullPath)!;
        return Placeholders.WithLongNames(parent) is { } full ? Path.GetRelativePath(_folder, Path.Combine(full, Path.GetFileName(fullPath))) : null;
    }

    private void Notice(string? fullPath, bool isGone = false)
    {
        if (!_noticed(fullPath is null ? null : InDrive(fullPath), isGone))
        {
            return;
        }

        lock (_lock)
        {
            _since ??= DateTime.UtcNow;
            TimeSpan left = _since.Value + Longest - DateTime.UtcNow;

            try
            {
                _timer.Change(left < TimeSpan.Zero ? TimeSpan.Zero : left < Quiet ? left : Quiet, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // The drive is being taken away.
            }
        }
    }
}

using System.Collections.Concurrent;
using System.Threading.Channels;
using NLog;
using SeafileSync.Http;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>
/// Carries out Explorer's "Always keep on this device" and "Free up space". Explorer only marks the files and folders;
/// downloading them, or dropping what was downloaded, is up to this program.
/// </summary>
internal sealed class KeptFiles : IDisposable
{
    /// <summary>How many files to download side by side.</summary>
    private const int ParallelDownloads = 3;

    /// <summary>
    /// How many changes Windows may queue up for us, as memory: 64 KB is the most it allows. When a large folder is
    /// marked and more arrive, the whole drive is looked through instead.
    /// </summary>
    private const int WatchBuffer = 1024 * 1024;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly string _folder;
    private readonly Action<string> _list;
    private readonly FileSystemWatcher _watcher;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<string> _marked = Channel.CreateUnbounded<string>();

    /// <summary>Files that could not be downloaded or freed yet.</summary>
    private readonly ConcurrentDictionary<string, bool> _waiting = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Paths already queued, because Windows reports one change several times.</summary>
    private readonly ConcurrentDictionary<string, bool> _queued = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Queued files that are known to need downloading. They are only counted, for showing it.</summary>
    private readonly ConcurrentDictionary<string, bool> _missing = new(StringComparer.OrdinalIgnoreCase);

    private readonly TransferQueue _downloads;

    /// <param name="folder">The drive's folder.</param>
    /// <param name="list">Lists a folder that was never opened, given its full path, and waits until it is.</param>
    /// <param name="transfers">Counts what is being downloaded.</param>
    public KeptFiles(string folder, Action<string> list, Transfers transfers)
    {
        _folder = folder;
        _downloads = transfers.Queue(TransferDirection.Download);
        _list = list;
        _watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = WatchBuffer,
            NotifyFilter = NotifyFilters.Attributes,
        };
        _watcher.Changed += (_, change) => Download(change.FullPath);
        _watcher.Error += (_, _) => Download(_folder);
    }

    /// <summary>
    /// Whether to let downloads wait. Those that are going on finish. Setting it to false does not start them: see
    /// <see cref="Retry"/>.
    /// </summary>
    public bool IsPaused { get; set; }

    /// <summary>Starts watching, and looks for anything marked while the app was not running.</summary>
    public void Start()
    {
        for (int i = 0; i < ParallelDownloads; i++)
        {
            _ = Task.Run(WorkAsync);
        }

        _watcher.EnableRaisingEvents = true;
        Download(_folder);
    }

    /// <summary>Looks at a file or folder, and downloads or frees what is marked in it.</summary>
    public void Download(string path)
    {
        if (_queued.TryAdd(path, true))
        {
            _marked.Writer.TryWrite(path);
        }
    }

    /// <summary>Tries again what could not be done before, for when the server is back or files were sent.</summary>
    public void Retry()
    {
        foreach (string path in _waiting.Keys)
        {
            _waiting.TryRemove(path, out _);
            Download(path);
        }
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _marked.Writer.TryComplete();
        _stop.Cancel();
        _downloads.Dispose();
    }

    private async Task WorkAsync()
    {
        try
        {
            await foreach (string path in _marked.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                // From here on a new change counts again, because this look may already be past it.
                _queued.TryRemove(path, out _);
                Handle(path);

                if (_missing.TryRemove(path, out _))
                {
                    _downloads.Done();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }

    private void Handle(string path)
    {
        try
        {
            if (PlaceholderFolder.AttributesOf(path) is not { } attributes)
            {
                return;
            }

            Logger.Debug("Looking at {0}, marked {1:X}", path, (uint)attributes);

            // For a folder this means it was listed, for a file that all of it was downloaded.
            bool here = !attributes.HasFlag(Placeholders.NotFullyHere);

            if (IsPaused && !here && attributes.HasFlag(Placeholders.AlwaysKeep))
            {
                _waiting[path] = true;
                return;
            }

            if (attributes.HasFlag(FileAttributes.Directory))
            {
                HandleFolder(path, keep: attributes.HasFlag(Placeholders.AlwaysKeep), here);
            }
            else if (attributes.HasFlag(Placeholders.AlwaysKeep) && !here)
            {
                using OpenedItem? file = OpenedItem.Open(path, Others.MayWrite);
                file?.Download();
            }
            else if (attributes.HasFlag(Placeholders.OnlineOnly) && here)
            {
                // Windows refuses for a file that is not on the server yet. It then waits until it was sent.
                using OpenedItem? file = OpenedItem.Open(path, Others.StayOut);

                if (file is { IsUnchanged: false })
                {
                    _waiting[path] = true;
                    return;
                }

                file?.FreeUpSpace();
            }
        }
        catch (Exception e) when (e is SeafileException || PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("A marked file has to wait: {0}", e.Message);
            _waiting[path] = true;
        }
    }

    /// <summary>
    /// Queues what is in a folder. One that is to be kept but was never opened is listed first, and what is in it is
    /// then marked like the folder.
    /// </summary>
    private void HandleFolder(string path, bool keep, bool listed)
    {
        if (!listed)
        {
            if (!keep)
            {
                return;
            }

            _list(path);
        }

        foreach (ListedItem item in ListedItem.In(path).Where(item => item.Kind != LocalKind.Link))
        {
            bool marked = (item.Attributes & (Placeholders.AlwaysKeep | Placeholders.OnlineOnly)) != 0;

            if (!item.IsFolder && !marked)
            {
                continue;
            }

            string child = Path.Combine(path, item.Name);
            bool isMissing = !item.IsFolder && item.Attributes.HasFlag(Placeholders.AlwaysKeep) && item.Attributes.HasFlag(Placeholders.NotFullyHere);

            // Before it is queued, or it could be over already.
            if (isMissing && !IsPaused && _missing.TryAdd(child, true))
            {
                _downloads.Add(1);
            }

            Download(child);
        }
    }
}

using SeafileSync.Folders;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>An ordinary folder on this machine's disk, and the person who uses it.</summary>
public sealed class RealFolder : ITestFolder, IPrograms, IDisposable
{
    private readonly string _around = Directory.CreateTempSubdirectory("seafile-sync-folder-").FullName;
    private readonly IMachineDisk _disk;
    private long _clock = 1_700_000_000;

    public RealFolder()
    {
        FullPath = Path.Combine(_around, "Documents");
        Directory.CreateDirectory(FullPath);
        _disk = Machine.DiskFor(FullPath);
        Disk = new WatchedDisk(_disk, this);
    }

    public string FullPath { get; }

    /// <summary>The disk as the app sees it.</summary>
    public IDisk Disk { get; }

    public Lock AtOnce { get; } = new();

    /// <summary>Finds the key an item is known by.</summary>
    public Func<string, long>? FindKey { get; set; }

    public HashSet<string> InUse { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> KeepsName { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Unlistable { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsIntact { get; set; } = true;

    public bool IsStillUsual { get; set; } = true;

    public Dictionary<string, ItemAccess> Access { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int? StopAfterChanges { get; set; }

    public bool ChangesAnytime { get; set; }

    public Action? BeforeChange { get; set; }

    public Action? WhileReading { get; set; }

    public int? StopListingAfter { get; set; }

    public Func<bool> IsBusy { get; set; } = () => false;

    public long? FreeSpace { get; set; } = long.MaxValue;

    /// <summary>Downloads that were not put in place. There are none once everything is done.</summary>
    public IReadOnlyList<string> Downloads => [.. Walk().Where(found => IsDownload(found.Path)).Select(found => found.Path)];

    public IReadOnlyList<string> Shown => [.. Seen()
        .Select(found => $"{found.Path} = {(found.Item.Kind == LocalKind.File ? File.ReadAllText(Real(found.Path)) : found.Item.Kind == LocalKind.Folder ? "folder" : "online")}")
        .Order(StringComparer.Ordinal)];

    public IReadOnlyDictionary<string, (string? Contents, string? Id)> Files => Seen()
        .Where(found => found.Item.Kind == LocalKind.File)
        .ToDictionary(found => found.Path, found => ((string?)File.ReadAllText(Real(found.Path)), (string?)null));

    public IReadOnlyDictionary<string, string> Unopened { get; } = new Dictionary<string, string>();

    public IReadOnlyList<string> Folders => [.. Seen().Where(found => found.Item.Kind == LocalKind.Folder).Select(found => found.Path)];

    public void Dispose()
    {
        // Windows deletes no protected files.
        foreach (string file in Directory.EnumerateFiles(FullPath, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            SetWritable(file, isWritable: true);
        }

        Directory.Delete(_around, recursive: true);
    }

    // What the person does.

    public bool IsListed(string path) => Directory.Exists(Real(path));

    /// <summary>Brings here what the server has, the first time that somebody opens the folder.</summary>
    public Func<Task>? BringAll { get; set; }

    public Task OpenAsync(LibrarySync sync, string path)
    {
        Func<Task>? bring = BringAll;
        BringAll = null;
        return bring?.Invoke() ?? Task.CompletedTask;
    }

    public Task OpenAllAsync(LibrarySync sync, string path = "") => OpenAsync(sync, path);

    public void Write(string path, string contents)
    {
        string real = Real(path);

        if (File.Exists(real))
        {
            // Whoever really wants to can write to a protected file too.
            SetWritable(real, isWritable: true);
        }

        File.WriteAllText(real, contents);
        SetDate(path, ++_clock);
    }

    public void Replace(string path, string contents)
    {
        string real = Real(path);
        string next = real + ".saving";
        File.WriteAllText(next, contents);
        File.SetLastWriteTimeUtc(next, DateTimeOffset.FromUnixTimeSeconds(++_clock).UtcDateTime);
        File.Move(next, real, overwrite: true);
    }

    public void SetDate(string path, long modified) => File.SetLastWriteTimeUtc(Real(path), DateTimeOffset.FromUnixTimeSeconds(modified).UtcDateTime);

    public void Download(string path, PretendServerContents server)
    {
    }

    public long DateOf(string path) => _disk.Look(Real(path))!.Modified;

    public void MakeFolder(string path)
    {
        Harness.Check(Directory.Exists(Path.GetDirectoryName(Real(path))), $"a folder for '{path}'");
        Directory.CreateDirectory(Real(path));
    }

    /// <summary>Makes a link to a folder that has something in it, which must never be reached through it.</summary>
    public void MakeLink(string path)
    {
        string elsewhere = Path.Combine(_around, "Elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "private.txt"), "private");
        Directory.CreateSymbolicLink(Real(path), elsewhere);
    }

    public void Delete(string path)
    {
        string real = Real(path);
        Harness.Check(_disk.Look(real) is not null, $"'{path}' to be there to delete");

        if (_disk.Look(real)!.Kind == LocalKind.Folder)
        {
            DeleteFolder(real);
        }
        else
        {
            File.Delete(real);
        }
    }

    /// <summary>Deletes a folder, trying again when the app put a download into it at that very moment.</summary>
    private static void DeleteFolder(string real)
    {
        const int attempts = 5;

        for (int attempt = 1; Directory.Exists(real); attempt++)
        {
            try
            {
                Directory.Delete(real, recursive: true);
            }
            catch (IOException) when (attempt < attempts)
            {
                // Explorer would say that the folder is not empty, and offer to try again.
            }
        }
    }

    public void MoveTo(string from, string to)
    {
        string source = Real(from);
        string there = Real(to);
        bool isSame = there.Equals(source, StringComparison.OrdinalIgnoreCase);
        string target = isSame ? Path.Combine(Path.GetDirectoryName(there)!, Path.GetFileName(to)) : there;
        Harness.Check(isSame || _disk.Look(target) is null, $"nothing at '{to}'");

        if (source == target)
        {
            return;
        }

        bool isFolder = _disk.Look(source)!.Kind == LocalKind.Folder;
        TryAFewTimes(() =>
        {
            if (isFolder)
            {
                Directory.Move(source, target);
            }
            else
            {
                File.Move(source, target);
            }
        });
    }

    /// <summary>
    /// Does what a person does when Windows refuses something because a program has a file open for a moment. A program that
    /// keeps it open still makes the test fail.
    /// </summary>
    private static void TryAFewTimes(Action action)
    {
        const int most = 20;

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception e) when (attempt < most && e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    public bool Exists(string path) => _disk.Look(Real(path)) is not null;

    public long KeyOf(string path) => FindKey!(path);

    /// <summary>The path something has on the disk.</summary>
    public string Real(string path) => _disk.Resolve(path.Length == 0 ? FullPath : Path.Combine(FullPath, path));

    /// <summary>Gives a file another name beside the one it has.</summary>
    public void LinkAnother(string path, string name) => _disk.LinkAnother(Real(path), Path.Combine(FullPath, name));

    public bool IsReadOnly(string path) => File.GetAttributes(Real(path)).HasFlag(FileAttributes.ReadOnly);

    /// <summary>Lets programs write to a file, or not.</summary>
    internal static void SetWritable(string real, bool isWritable)
    {
        FileAttributes attributes = File.GetAttributes(real);
        File.SetAttributes(real, isWritable ? attributes & ~FileAttributes.ReadOnly : attributes | FileAttributes.ReadOnly);
    }

    // What programs do.

    bool IPrograms.IsInUse(string path) => InUse.Contains(Relative(path)) || (!IsDownload(path) && IsBusy());

    bool IPrograms.KeepsName(string path) => KeepsName.Contains(Relative(path));

    bool IPrograms.Refuses(string path) => Refused.Contains(Path.GetFileName(path));

    void IPrograms.OnList(string path)
    {
        if (Unlistable.Contains(Relative(path)))
        {
            throw new UnauthorizedAccessException($"Access to the path '{path}' is denied.");
        }
    }

    void IPrograms.OnChange(string path)
    {
        BeforeChange?.Invoke();

        if (StopAfterChanges is { } left)
        {
            StopAfterChanges = left > 0 ? left - 1 : null;

            if (left == 0)
            {
                throw new StoppedException();
            }
        }
    }

    Stream IPrograms.OnOpen(string path, Stream contents)
    {
        if (Unreadable.Contains(Relative(path)))
        {
            contents.Dispose();
            throw new IOException("Another process has locked a portion of the file.");
        }

        return new WatchedStream(this, contents);
    }

    void IPrograms.OnAccess(string path, bool isReadOnly)
    {
        Access.Remove(Relative(path));

        if (isReadOnly)
        {
            Access.Add(Relative(path), ItemAccess.ReadOnly);
        }
    }

    string IPrograms.IdentityOf(string folder, string real) => folder != FullPath || IsIntact ? real : "another";

    private static bool IsDownload(string path) => Path.GetFileName(path).StartsWith("~seafile-", StringComparison.Ordinal);

    private string Relative(string path) => path.Length <= FullPath.Length ? string.Empty : path[(FullPath.Length + 1)..].Replace('\\', '/');

    private IEnumerable<(string Path, DiskItem Item)> Seen() => Walk().Where(found => !IsDownload(found.Path));

    private IEnumerable<(string Path, DiskItem Item)> Walk(string folder = "")
    {
        foreach (string real in Directory.GetFileSystemEntries(Real(folder)))
        {
            // Another thread can take a download away meanwhile.
            if (_disk.Look(real) is not { } item)
            {
                continue;
            }

            string path = folder.Length == 0 ? item.Name : $"{folder}/{item.Name}";
            yield return (path, item);

            if (item.Kind == LocalKind.Folder)
            {
                foreach ((string, DiskItem) inside in Walk(path))
                {
                    yield return inside;
                }
            }
        }
    }

    /// <summary>Gives half of a file at first, and lets the test do something before the rest is read from the disk.</summary>
    private sealed class WatchedStream(RealFolder folder, Stream contents) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => contents.Length;

        public override long Position
        {
            get => contents.Position;
            set => contents.Position = value;
        }

        public override int Read(Span<byte> buffer)
        {
            Action? now = contents.Position == 0 ? folder.WhileReading : null;

            if (now is null)
            {
                return contents.Read(buffer);
            }

            folder.WhileReading = null;
            int read = contents.Read(buffer[..(int)Math.Min(buffer.Length, contents.Length / 2)]);
            now();
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

        public override long Seek(long offset, SeekOrigin origin) => contents.Seek(offset, origin);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                contents.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

using System.Collections.Concurrent;
using NLog;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Sync;
using SeafileSync.Web;
using Windows.Win32.Foundation;

namespace CloudDrives;

/// <summary>The libraries that one drive shows, each in a folder of its own directly in the drive.</summary>
/// <param name="options">The drive.</param>
/// <param name="folder">The drive's folder.</param>
/// <param name="services">What all libraries share.</param>
/// <param name="download">Told about files that are to be kept on this computer and are not here.</param>
/// <param name="moved">Knows what was moved between the drive's libraries.</param>
internal sealed class LibrarySet(DriveOptions options, string folder, LibraryServices services, Action<string> download, MovedItems moved)
{
    /// <summary>How long a new folder has to keep its name before it becomes a library.</summary>
    private static readonly TimeSpan NameSettles = TimeSpan.FromSeconds(30);

    /// <summary>The same for an empty folder, which someone may still be thinking up a name for.</summary>
    private static readonly TimeSpan EmptyNameSettles = TimeSpan.FromMinutes(2);

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>The libraries by folder name. Replaced as a whole, so that readers need no lock.</summary>
    private volatile IReadOnlyDictionary<string, LibraryFolder> _libraries = new Dictionary<string, LibraryFolder>();

    /// <summary>
    /// Spaces out attempts to rename or protect the folder of a library while a program has something in it open. Each attempt
    /// interrupts what the library is sending.
    /// </summary>
    private readonly ConcurrentDictionary<string, RetryDelay> _reopening = [];

    /// <summary>Folders that are no library yet, and since when.</summary>
    private Dictionary<string, DateTime> _looseSince = [];

    /// <summary>
    /// Folders that are no library, and of which it is not known yet whether they came out of one without ever having been
    /// opened. They are looked at again, and are not made into libraries before that.
    /// </summary>
    private readonly HashSet<string> _unclear = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised on any thread when a library's state may have changed. The argument tells whether a round ended.</summary>
    public event Action<LibraryFolder, bool>? Changed;

    /// <summary>Raised on any thread when someone else turned out to have locked something the server had not said yet.</summary>
    public event Action? RulesOutdated;

    public IReadOnlyCollection<LibraryFolder> All => [.. _libraries.Values];

    /// <summary>What is left here of libraries that were taken away. See <see cref="LibraryTrouble.LeftBehind"/>.</summary>
    public IReadOnlyList<LibraryState> Leftovers { get; private set; } = [];

    /// <summary>The library whose folder has this name, or null.</summary>
    public LibraryFolder? At(string folderName) => _libraries.GetValueOrDefault(folderName);

    public LibraryFolder? Find(string libraryId) => _libraries.Values.FirstOrDefault(library => library.LibraryId == libraryId);

    /// <summary>Opens the libraries that were shown when the app last ran, without asking the server.</summary>
    public void OpenKnown()
    {
        Dictionary<string, LibraryFolder> libraries = new(StringComparer.OrdinalIgnoreCase);

        foreach (MirrorState shown in services.State.GetMirrors(options.Key))
        {
            // A library whose folder Windows does not let anyone look at now is opened once it does. The others are not held up.
            if (IsRefused(shown.FolderName, out string? libraryId))
            {
                continue;
            }

            // A folder that took the place of the one this app made, such as one from a backup, is not what is remembered.
            // It is then compared with the server from the start, once that answers.
            if (libraryId == shown.LibraryId)
            {
                // The server says later whether the account may still change it.
                libraries[shown.FolderName] = Open(shown, canWrite: !FolderProtection.RefusesChanges(Path.Combine(folder, shown.FolderName)));
            }
        }

        _libraries = libraries;

        foreach (string loose in FindLoose())
        {
            moved.Expect(loose);
            _unclear.Add(loose);
        }

        ClearUnopened();
    }

    /// <summary>
    /// Takes away folders that came out of one of the libraries and were not opened by then, so that they are shown there again.
    /// One that is in use, or that Windows refuses to open, holds nothing else up. It is tried again later.
    /// </summary>
    private void ClearUnopened()
    {
        foreach (string name in _unclear.ToArray())
        {
            try
            {
                LeftBehind.ClearUnopened(Path.Combine(folder, name));
                _unclear.Remove(name);
            }
            catch (Exception e) when (PlaceholderFolder.IsExpected(e))
            {
                Logger.Info("A folder that is no library could not be looked at: {0}", e.Message);
            }
        }
    }

    /// <summary>
    /// Shows exactly these libraries: adds a folder for each new one, renames folders of renamed ones, and takes away
    /// the others.
    /// </summary>
    /// <param name="wanted">The libraries to show.</param>
    /// <param name="uncertain">Libraries that are not wanted but must stay, because it is not sure that they are gone.</param>
    public async Task SetAsync(IReadOnlyCollection<Library> wanted, IReadOnlySet<string> uncertain)
    {
        Library[] supported = [.. wanted.Where(library => library.IsSupported)];
        HashSet<string> supportedIds = [.. supported.Select(library => library.Id)];
        Dictionary<string, LibraryFolder> current = _libraries.Values.ToDictionary(library => library.LibraryId);
        Dictionary<string, LibraryFolder> next = new(StringComparer.OrdinalIgnoreCase);

        foreach (LibraryFolder unlisted in current.Values.Where(library => !supportedIds.Contains(library.LibraryId)))
        {
            if (uncertain.Contains(unlisted.LibraryId))
            {
                next[unlisted.Name] = unlisted;
            }
            else
            {
                await RemoveAsync(unlisted).ConfigureAwait(false);
            }
        }

        // Only now, because what was just taken away can have left files behind, whose folder is not for another library.
        Dictionary<string, string> names = FindFolders();

        foreach (LibraryFolder library in current.Values.Where(library => supportedIds.Contains(library.LibraryId)).Concat(next.Values))
        {
            names[library.LibraryId] = library.Name;
        }

        IReadOnlyDictionary<string, string> assigned = FolderNames.Assign(supported, names);

        // Those that are shown come first. One that was renamed leaves its old name to a new one, but not before its folder did.
        foreach (Library library in supported.OrderBy(library => !current.ContainsKey(library.Id)))
        {
            string name = assigned[library.Id];

            if (current.GetValueOrDefault(library.Id) is { } shown)
            {
                bool isAsWanted = shown.Name == name && shown.CanWrite == library.CanWrite;
                LibraryFolder now = isAsWanted || _reopening.GetValueOrDefault(library.Id) is { IsOver: false }
                    ? shown
                    : await ReopenAsync(shown, name, library.CanWrite).ConfigureAwait(false);
                next[now.Name] = now;
            }
            else if (!next.ContainsKey(name) && TryAdd(library, name) is { } added)
            {
                next[added.Name] = added;
            }
        }

        _libraries = next;
        Leftovers = FindLeftovers([.. wanted.Select(library => library.Id)]);
    }

    /// <summary>
    /// Folders that belong to a library which is neither shown nor wanted. They are never taken away from here: if the
    /// server's list was short by mistake, their library simply comes back.
    /// </summary>
    private LibraryState[] FindLeftovers(HashSet<string> wanted) =>
    [
        .. FindFolders()
            .Where(found => !wanted.Contains(found.Key) && !_libraries.ContainsKey(found.Value))
            .Select(found => new LibraryState(options.Key, found.Key, found.Value) { Trouble = LibraryTrouble.LeftBehind }),
    ];

    /// <summary>
    /// Folders that someone made directly in the drive, and that have had their name for long enough to become a
    /// library of that name.
    /// </summary>
    public IReadOnlyList<string> FindNewFolders()
    {
        Dictionary<string, DateTime> loose = [];
        List<string> settled = [];
        DateTime now = DateTime.UtcNow;
        ClearUnopened();

        foreach (string name in FindLoose())
        {
            DateTime since = _looseSince.GetValueOrDefault(name, now);
            loose[name] = since;

            if (!_unclear.Contains(name) && IsEmpty(name) is { } isEmpty && now - since >= (isEmpty ? EmptyNameSettles : NameSettles))
            {
                settled.Add(name);
            }
        }

        _looseSince = loose;
        return settled;
    }

    /// <summary>Whether a folder has nothing in it. Null when nobody may look now, which must not hold up anything else.</summary>
    private bool? IsEmpty(string name)
    {
        try
        {
            return !Directory.EnumerateFileSystemEntries(Path.Combine(folder, name)).Any();
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("A new folder could not be looked into: {0}", e.Message);
            return null;
        }
    }

    /// <summary>Makes a folder that someone made here the folder of a library, together with what is in it.</summary>
    public void Adopt(string folderName, string libraryId)
    {
        using OpenedItem? item = OpenedItem.Open(Path.Combine(folder, folderName), Others.MayWrite);
        item?.Become(PlaceholderIdentity.ForFolder(libraryId, SyncedTree.Top), isSame: true);
    }

    /// <summary>Has the next <see cref="SetAsync"/> try at once what a program was in the way of.</summary>
    public void Refresh() => _reopening.Clear();

    public async Task StopAsync()
    {
        foreach (LibraryFolder library in _libraries.Values)
        {
            await library.StopAsync().ConfigureAwait(false);
            library.Dispose();
        }
    }

    /// <summary>
    /// Finds the folders in the drive that belong to no library: those made here, and those moved here out of a library.
    /// What is left of a library that was taken away is not among them, nor is a folder of which that is not certain.
    /// </summary>
    public IEnumerable<string> FindLoose() => ListedItem.In(folder)
        .Where(item => item.Kind == LocalKind.Folder
            && (item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0
            && !_libraries.ContainsKey(item.Name)
            && (!item.IsPlaceholder || (!IsRefused(item.Name, out string? libraryId) && libraryId is null)))
        .Select(item => item.Name);

    /// <summary>Whether Windows refuses to say which library a folder belongs to.</summary>
    /// <param name="name">The folder's name.</param>
    /// <param name="libraryId">Otherwise the library, or null for a folder of none.</param>
    private bool IsRefused(string name, out string? libraryId)
    {
        libraryId = null;

        try
        {
            libraryId = LibraryOf(Path.Combine(folder, name));
            return false;
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Warn("A library's folder could not be looked at: {0}", e.Message);
            return true;
        }
    }

    /// <summary>The library that a folder belongs to as this app made it. Null for any other folder, or for none.</summary>
    private static string? LibraryOf(string path)
    {
        using OpenedItem? item = OpenedItem.Open(path, Others.MayWrite);
        return item?.Identity is { Key: SyncedTree.Top } identity ? identity.LibraryId : null;
    }

    /// <summary>The folders that belong to a library, by the library's ID, whether or not it is shown now.</summary>
    private Dictionary<string, string> FindFolders()
    {
        Dictionary<string, string> found = [];

        foreach (ListedItem item in ListedItem.In(folder).Where(item => item is { Kind: LocalKind.Folder, IsPlaceholder: true }))
        {
            if (!IsRefused(item.Name, out string? libraryId) && libraryId is not null)
            {
                found[libraryId] = item.Name;
            }
        }

        return found;
    }

    private LibraryFolder Open(MirrorState shown, bool canWrite)
    {
        LibraryFolder library = LibraryFolder.Open(options.Key, folder, shown, canWrite, services, download, moved);
        library.Changed += (_, isOver) => Changed?.Invoke(library, isOver);
        library.RulesOutdated += () => RulesOutdated?.Invoke();
        return library;
    }

    private LibraryFolder? TryAdd(Library library, string name)
    {
        try
        {
            string path = Path.Combine(folder, name);

            if (Directory.Exists(path))
            {
                if (LibraryOf(path) is { } owner && owner != library.Id)
                {
                    // Taking it would send the files of one library to another. That one is about to leave, or a program
                    // has something in it open, so this one is shown later.
                    Logger.Info("A library's folder still belongs to another library");
                    return null;
                }

                Adopt(name, library.Id);
            }
            else
            {
                Create(library.Id, name);
            }

            Protect(path, library.CanWrite);

            // What is in the folder already, from before or from someone who made it, has to be compared.
            MirrorState shown = new(library.Id, name, PlaceholderFolder.IsListedFolder(path) ? SyncedTree.Incomplete : null);

            // Whatever is remembered of it was about a folder that is gone. Everything missing would look deleted.
            services.State.RemoveMirror(options.Key, library.Id);
            services.State.SaveMirror(options.Key, shown);
            return Open(shown, library.CanWrite);
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Warn(e, "A library's folder could not be made yet");
            return null;
        }
    }

    private void Create(string libraryId, string name)
    {
        FolderEntry entry = new(name, ObjectId.Empty, true, 0, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), string.Empty);

        foreach ((_, HRESULT reason) in Placeholders.Create(folder, libraryId, [new SyncedItem(SyncedTree.Top, SyncedTree.Top, entry)]))
        {
            reason.ThrowOnFailure();
        }
    }

    private static void Protect(string path, bool canWrite)
    {
        if (canWrite)
        {
            FolderProtection.Clear(path);
        }
        else
        {
            FolderProtection.RefuseChanges(path);
        }
    }

    /// <summary>
    /// Opens a library anew, under another name or with other rights. It keeps its old name while a program has
    /// something in it open.
    /// </summary>
    private async Task<LibraryFolder> ReopenAsync(LibraryFolder shown, string name, bool canWrite)
    {
        await shown.StopAsync().ConfigureAwait(false);
        shown.Dispose();
        string folderName = shown.Name;

        try
        {
            if (name != folderName)
            {
                Rename(shown, name);
                folderName = name;
            }

            if (shown.CanWrite != canWrite)
            {
                Protect(Path.Combine(folder, folderName), canWrite);
            }

            _reopening.TryRemove(shown.LibraryId, out _);
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            _reopening.GetOrAdd(shown.LibraryId, _ => new RetryDelay()).Fail();
            Logger.Warn(e, "A library's folder could not be renamed or protected yet");
        }

        return Open(new MirrorState(shown.LibraryId, folderName, null), canWrite);
    }

    private void Rename(LibraryFolder library, string name)
    {
        // The rule that keeps loose items out of the drive also stops this app moving a folder within it.
        FolderProtection.Clear(folder);

        try
        {
            Directory.Move(library.Path, Path.Combine(folder, name));
        }
        finally
        {
            FolderProtection.RefuseNewItems(folder, foldersToo: !options.TakesNewLibraries);
        }

        services.State.RenameMirror(options.Key, library.LibraryId, name);
        Adopt(name, library.LibraryId);
    }

    private async Task RemoveAsync(LibraryFolder library)
    {
        await library.StopAsync().ConfigureAwait(false);
        library.Dispose();
        services.State.RemoveMirror(options.Key, library.LibraryId);
        DriveRemoval.RemoveLibrary(library.Path);
    }
}

using System.Collections.Concurrent;
using NLog;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Sync;
using SeafileSync.Web;

namespace CloudDrives;

/// <summary>
/// The libraries that one drive shows, each in a folder of its own. Most are directly in the drive, and shared ones in
/// <see cref="HolderFolders"/>.
/// </summary>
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

    /// <summary>The libraries by place. Replaced as a whole, so that readers need no lock.</summary>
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

    /// <summary>Finds which library something is in, and where in it.</summary>
    /// <param name="path">Where it is in the drive, with backslashes.</param>
    /// <returns>The library, and the path in it, which is empty for its own folder. Null for anything in no library.</returns>
    public (LibraryFolder Library, string Below)? Locate(string path)
    {
        IReadOnlyDictionary<string, LibraryFolder> libraries = _libraries;

        // No library is in another one, so the first that fits is the only one.
        for (int end = path.IndexOf(LibraryPlaces.Separator, StringComparison.Ordinal); end >= 0; end = path.IndexOf(LibraryPlaces.Separator, end + 1))
        {
            if (libraries.TryGetValue(path[..end], out LibraryFolder? around))
            {
                return (around, path[(end + 1)..]);
            }
        }

        return libraries.TryGetValue(path, out LibraryFolder? library) ? (library, string.Empty) : null;
    }

    /// <summary>Whether a place in the drive is a folder that libraries are in, and no library itself.</summary>
    public bool IsHolder(string path) =>
        path.Length > 0 && _libraries.Keys.Any(place => place.StartsWith(path + LibraryPlaces.Separator, StringComparison.OrdinalIgnoreCase));

    public LibraryFolder? Find(string libraryId) => _libraries.Values.FirstOrDefault(library => library.LibraryId == libraryId);

    /// <summary>Opens the libraries that were shown when the app last ran, without asking the server.</summary>
    public void OpenKnown()
    {
        Dictionary<string, LibraryFolder> libraries = new(StringComparer.OrdinalIgnoreCase);

        foreach (MirrorState shown in services.State.GetMirrors(options.Key))
        {
            Mend(shown.FolderName);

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

    /// <summary>Puts right what an interrupted change may have left undone in the folder around a library.</summary>
    private void Mend(string place)
    {
        try
        {
            string around = LibraryPlaces.FolderOf(place);

            if (around.Length > 0 && Directory.Exists(Path.Combine(folder, around)))
            {
                HolderFolders.Ensure(folder, around);
            }
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("The folder around a library could not be looked after: {0}", e.Message);
        }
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
    /// <param name="names">What the folders around shared libraries are called.</param>
    public async Task SetAsync(IReadOnlyCollection<Library> wanted, IReadOnlySet<string> uncertain, SharedFolderNames names)
    {
        Library[] supported = [.. wanted.Where(library => library.IsSupported)];
        HashSet<string> supportedIds = [.. supported.Select(library => library.Id)];
        Dictionary<string, LibraryFolder> current = _libraries.Values.ToDictionary(library => library.LibraryId);
        Dictionary<string, LibraryFolder> next = new(StringComparer.OrdinalIgnoreCase);

        foreach (LibraryFolder unlisted in current.Values.Where(library => !supportedIds.Contains(library.LibraryId)))
        {
            if (uncertain.Contains(unlisted.LibraryId))
            {
                next[unlisted.Place] = unlisted;
            }
            else
            {
                await RemoveAsync(unlisted).ConfigureAwait(false);
            }
        }

        // Only now, because what was just taken away can have left files behind, whose folder is not for another library.
        Dictionary<string, string> places = FindFolders();

        foreach (LibraryFolder library in current.Values.Where(library => supportedIds.Contains(library.LibraryId)).Concat(next.Values))
        {
            places[library.LibraryId] = library.Place;
        }

        IReadOnlyDictionary<string, string> assigned = LibraryPlaces.Assign(supported, places, FindLoose(), names);

        // Those that are shown come first. One that was renamed leaves its old name to a new one, but not before its folder did.
        foreach (Library library in supported.Where(library => current.ContainsKey(library.Id)))
        {
            LibraryFolder shown = current[library.Id];
            string place = assigned[library.Id];
            bool isAsWanted = shown.Place == place && shown.CanWrite == library.CanWrite;
            LibraryFolder now = isAsWanted || _reopening.GetValueOrDefault(library.Id) is { IsOver: false }
                ? shown
                : await ReopenAsync(shown, place, library.CanWrite).ConfigureAwait(false);
            next[now.Place] = now;
        }

        HolderFolders.ClearEmpty(folder);

        foreach (Library library in supported.Where(library => !current.ContainsKey(library.Id)))
        {
            if (!next.ContainsKey(assigned[library.Id]) && TryAdd(library, assigned[library.Id]) is { } added)
            {
                next[added.Place] = added;
            }
        }

        _libraries = next;
        Leftovers = FindLeftovers([.. wanted.Select(library => library.Id)]);
    }

    /// <summary>
    /// Folders that belong to a library which is neither shown nor wanted. They are never taken away from here: if the
    /// server's list was short by mistake, their library simply comes back.
    /// </summary>
    private LibraryState[] FindLeftovers(HashSet<string> wanted)
    {
        List<LibraryState> left = [];

        foreach ((string place, _, string? libraryId) in Look())
        {
            // In the drive itself, a folder of no library is one that is to become a new one. Elsewhere it is what was left when
            // the drive was taken away, and nobody shares it any more.
            bool isLeft = libraryId is null ? LibraryPlaces.FolderOf(place).Length > 0 : !wanted.Contains(libraryId);

            if (isLeft && !_libraries.ContainsKey(place))
            {
                left.Add(new LibraryState(options.Key, libraryId ?? string.Empty, place.Replace(LibraryPlaces.Separator, '/')) { Trouble = LibraryTrouble.LeftBehind });
            }
        }

        return [.. left];
    }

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
            && IsLoose(item))
        .Select(item => item.Name);

    /// <summary>Whether it is certain that a folder directly in the drive belongs to no library and holds none.</summary>
    private bool IsLoose(ListedItem item)
    {
        try
        {
            string path = Path.Combine(folder, item.Name);
            return (!item.IsPlaceholder || LibraryOf(path) is null) && !HolderFolders.IsHolder(path, item);
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            Logger.Warn("A folder could not be looked at: {0}", e.Message);
            return false;
        }
    }

    /// <summary>Whether Windows refuses to say which library a folder belongs to.</summary>
    /// <param name="place">Where the folder is in the drive.</param>
    /// <param name="libraryId">Otherwise the library, or null for a folder of none.</param>
    private bool IsRefused(string place, out string? libraryId)
    {
        libraryId = null;

        try
        {
            libraryId = LibraryOf(Path.Combine(folder, place));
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

    /// <summary>
    /// Looks at every folder that a library could be in, and says which one it belongs to. Leaves out those that Windows lets
    /// nobody look at.
    /// </summary>
    private IEnumerable<(string Place, ListedItem Item, string? LibraryId)> Look()
    {
        foreach ((string place, ListedItem item) in HolderFolders.LibraryFoldersIn(folder))
        {
            if (!item.IsPlaceholder)
            {
                yield return (place, item, null);
            }
            else if (!IsRefused(place, out string? libraryId))
            {
                yield return (place, item, libraryId);
            }
        }
    }

    /// <summary>The places of the folders that belong to a library, by the library's ID, whether or not it is shown now.</summary>
    private Dictionary<string, string> FindFolders()
    {
        Dictionary<string, string> found = [];

        foreach ((string place, _, string? libraryId) in Look())
        {
            if (libraryId is not null)
            {
                found[libraryId] = place;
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

    private LibraryFolder? TryAdd(Library library, string place)
    {
        try
        {
            string path = Path.Combine(folder, place);

            if (!HolderFolders.Ensure(folder, LibraryPlaces.FolderOf(place)))
            {
                return null;
            }

            if (Directory.Exists(path))
            {
                if (HolderFolders.IsHolder(path))
                {
                    // It is about to be called something else, once nothing in it is in use.
                    Logger.Info("A folder for shared libraries still has a library's name");
                    return null;
                }

                if (LibraryOf(path) is { } owner && owner != library.Id)
                {
                    // Taking it would send the files of one library to another. That one is about to leave, or a program
                    // has something in it open, so this one is shown later.
                    Logger.Info("A library's folder still belongs to another library");
                    return null;
                }

                Adopt(place, library.Id);
            }
            else
            {
                Placeholders.CreateFolder(
                    Path.Combine(folder, LibraryPlaces.FolderOf(place)),
                    LibraryPlaces.NameOf(place),
                    PlaceholderIdentity.ForFolder(library.Id, SyncedTree.Top));
            }

            Protect(path, library.CanWrite);

            // What is in the folder already, from before or from someone who made it, has to be compared.
            MirrorState shown = new(library.Id, place, PlaceholderFolder.IsListedFolder(path) ? SyncedTree.Incomplete : null);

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
    /// Opens a library anew, in another place or with other rights. It keeps its old place while a program has
    /// something in it open.
    /// </summary>
    private async Task<LibraryFolder> ReopenAsync(LibraryFolder shown, string wanted, bool canWrite)
    {
        await shown.StopAsync().ConfigureAwait(false);
        shown.Dispose();
        string place = shown.Place;

        try
        {
            if (wanted != place)
            {
                Move(shown, wanted);
                place = wanted;
            }

            if (shown.CanWrite != canWrite)
            {
                Protect(Path.Combine(folder, place), canWrite);
            }

            _reopening.TryRemove(shown.LibraryId, out _);
        }
        catch (Exception e) when (PlaceholderFolder.IsExpected(e))
        {
            _reopening.GetOrAdd(shown.LibraryId, _ => new RetryDelay()).Fail();
            Logger.Warn(e, "A library's folder could not be renamed or protected yet");
        }

        return Open(new MirrorState(shown.LibraryId, place, null), canWrite);
    }

    /// <summary>Gives a library's folder another name, or puts it into another folder of the drive.</summary>
    private void Move(LibraryFolder library, string place)
    {
        string from = LibraryPlaces.FolderOf(library.Place);
        string to = LibraryPlaces.FolderOf(place);

        if (!HolderFolders.Ensure(folder, to))
        {
            throw new IOException("Something else is in the place of the folder that a library goes into.");
        }

        // The rule that keeps loose items out also stops this app moving a folder.
        FolderProtection.Clear(Path.Combine(folder, from));
        FolderProtection.Clear(Path.Combine(folder, to));

        try
        {
            Directory.Move(library.Path, Path.Combine(folder, place));
        }
        finally
        {
            KeepLooseItemsOut(from);
            KeepLooseItemsOut(to);
        }

        services.State.RenameMirror(options.Key, library.LibraryId, place);
        Adopt(place, library.LibraryId);
    }

    /// <summary>Has nobody put anything next to libraries.</summary>
    /// <param name="around">The place of the folder that the libraries are in. Empty for the drive.</param>
    private void KeepLooseItemsOut(string around) =>
        FolderProtection.RefuseNewItems(Path.Combine(folder, around), foldersToo: around.Length > 0 || !options.TakesNewLibraries);

    private async Task RemoveAsync(LibraryFolder library)
    {
        await library.StopAsync().ConfigureAwait(false);
        library.Dispose();
        services.State.RemoveMirror(options.Key, library.LibraryId);
        DriveRemoval.RemoveLibrary(library.Path);
    }
}

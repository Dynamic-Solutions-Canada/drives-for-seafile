using System.ComponentModel;
using System.Runtime.InteropServices;
using NLog;
using SeafileSync.Local;
using SeafileSync.Sync;
using Windows.Win32.Foundation;

namespace CloudDrives;

/// <summary>One library's folder inside a drive, where files that are only on the server are shown as placeholders.</summary>
/// <param name="path">The library's folder.</param>
/// <param name="libraryId">The library.</param>
/// <param name="download">
/// Told about what is to be kept on this computer and is not: something new in a folder that is, or a file whose
/// contents were just dropped for being out of date.
/// </param>
internal sealed partial class PlaceholderFolder(string path, string libraryId, Action<string> download) : ILocalFolder
{
    /// <summary>How many placeholders to make in one call, so that a huge folder is not one long call.</summary>
    private const int LargestBatch = 1000;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly FilesInUse _inUse = new();

    /// <summary>The full path of something in the library.</summary>
    public string FullPath(string relative) =>
        relative.Length == 0 ? path : Path.Combine(path, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Marks files that were sent while a program had them open and that are closed by now.</summary>
    public void MarkClosed() => _inUse.MarkClosed();

    /// <inheritdoc/>
    /// <remarks>Windows itself remembers which folders it still has to ask about, so nothing else has to.</remarks>
    public bool IsListed(string relative) => IsListedFolder(FullPath(relative));

    public IReadOnlyList<LocalItem> Read(string relative, IReadOnlyDictionary<string, SyncedItem> known)
    {
        string folder = FullPath(relative);
        IReadOnlyList<ListedItem> items = ListedItem.In(folder);

        if (items.Any(item => OwnerFiles.IsOwnerFile(item.Name)))
        {
            OwnerFilesSeen?.Invoke(relative);
        }

        return [.. items.Select(item => Recognise(folder, item, known.GetValueOrDefault(item.Name))).OfType<LocalItem>()];
    }

    public bool IsIntact
    {
        get
        {
            try
            {
                using OpenedItem? folder = OpenedItem.Open(path, Others.MayWrite);
                return folder?.Is(libraryId, SyncedTree.Top) == true && SyncRoots.IsInDrive(path);
            }
            catch (Exception e) when (IsExpected(e))
            {
                return Failed("look at", path, e);
            }
        }
    }

    public LocalFile? Open(string relative)
    {
        string target = FullPath(relative);

        try
        {
            using OpenedItem? item = OpenToSend(target);

            if (item is null)
            {
                return null;
            }

            // Opened while nobody can write, so the stamp belongs to these contents. From here on others may write
            // again: sending can take hours, and Settle finds out whether they did.
            return new LocalFile(new BriefFile(target), item.Size, item.Modified, item.Stamp);
        }
        catch (IOException e) when (FileHandles.IsInUse(e))
        {
            return OpenInUse(target);
        }
        catch (Exception e) when (IsExpected(e))
        {
            Failed("read", target, e);
            return null;
        }
    }

    public bool IsStill(string relative, string stamp)
    {
        string target = FullPath(relative);

        try
        {
            // Nobody can be writing to it now, so whatever was written until now shows in the stamp.
            using OpenedItem? item = OpenedItem.Open(target, Others.MayRead);
            return item?.Stamp == stamp;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("check", target, e);
        }
    }

    public bool Settle(string relative, SyncedItem item, string? stamp, long? carried)
    {
        string target = FullPath(relative);
        PlaceholderIdentity wanted = PlaceholderIdentity.For(libraryId, item);

        try
        {
            using OpenedItem? there = OpenedItem.Open(target, item.IsFolder ? Others.MayWrite : Others.MayRead);

            if (there is null || !IsSameItem(there, item, stamp, carried))
            {
                return false;
            }

            if (!item.IsFolder)
            {
                return Settle(there, wanted, stamp);
            }

            there.Become(wanted, isSame: true);
            return true;
        }
        catch (IOException e) when (FileHandles.IsInUse(e))
        {
            return SettleInUse(target, item, stamp, carried);
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("mark", target, e);
        }
    }

    public bool Add(string folder, SyncedItem item) => ShowAll(FullPath(folder), [item], null).Count == 0;

    /// <summary>Shows several new items in one folder.</summary>
    /// <param name="parent">The folder's full path.</param>
    /// <param name="items">The items.</param>
    /// <param name="question">Windows' question about the folder, which this then answers. Null when nobody is opening it.</param>
    /// <returns>Those that could not be shown.</returns>
    public IReadOnlyCollection<SyncedItem> ShowAll(string parent, IReadOnlyList<SyncedItem> items, Question? question)
    {
        IEnumerable<(SyncedItem Item, HRESULT Reason)> notMade = question is { } asked
            ? asked.CompleteFolder(libraryId, items)
            : items.Chunk(LargestBatch).SelectMany(batch => Placeholders.Create(parent, libraryId, batch));
        SyncedItem[] refused = [.. notMade.Where(item => !IsShown(parent, item.Item, item.Reason)).Select(item => item.Item)];

        // Windows gives new items the folder's own mark, but does not report that as a change to anyone watching.
        if (AttributesOf(parent)?.HasFlag(Placeholders.AlwaysKeep) == true)
        {
            foreach (SyncedItem item in items.Except(refused))
            {
                download(Path.Combine(parent, item.Name));
            }
        }

        return refused;
    }

    /// <summary>
    /// Whether an item that Windows did not make is there all the same, unchanged, from an earlier attempt that was
    /// interrupted. It then becomes this one.
    /// </summary>
    /// <param name="folder">The full path of the folder it was to be made in.</param>
    /// <param name="item">The item.</param>
    /// <param name="reason">Why Windows did not make it.</param>
    public bool IsShown(string folder, SyncedItem item, HRESULT reason)
    {
        string target = Path.Combine(folder, item.Name);

        if (!Placeholders.IsAlreadyThere(reason))
        {
            return Failed("show", target, new Win32Exception(reason.Value));
        }

        try
        {
            PlaceholderIdentity wanted = PlaceholderIdentity.For(libraryId, item);
            using OpenedItem? there = OpenedItem.Open(target, item.IsFolder ? Others.MayWrite : Others.MayRead);

            if (there?.Identity is not { } identity || identity.LibraryId != libraryId)
            {
                return false;
            }

            if (item.IsFolder ? IsListedFolder(target) || !there.Attributes.HasFlag(FileAttributes.Directory) : !there.IsUnchanged || identity.FileId != wanted.FileId)
            {
                return false;
            }

            there.Become(wanted, isSame: true);
            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("show", target, e);
        }
    }

    public bool Remove(string relative, SyncedItem item)
    {
        string target = FullPath(relative);

        try
        {
            using OpenedItem? there = OpenedItem.Open(target, item.IsFolder ? Others.MayWrite : Others.MayRead, toDelete: true);

            if (there is null)
            {
                return true;
            }

            if (!there.Is(libraryId, item.Key) || !(item.IsFolder ? DeleteLeftovers(target) : there.IsUnchanged))
            {
                return false;
            }

            there.Delete();
            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("remove", target, e);
        }
    }

    public bool RemoveUnopened(string relative)
    {
        string target = FullPath(relative);

        try
        {
            return LeftBehind.ClearUnopened(target);
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("remove", target, e);
        }
    }

    public bool Change(string relative, SyncedItem before, SyncedItem after)
    {
        string target = FullPath(relative);
        PlaceholderIdentity wanted = PlaceholderIdentity.For(libraryId, after);
        bool isNewContents = !after.IsFolder && before.Entry.Id != after.Entry.Id;

        try
        {
            using OpenedItem? item = OpenedItem.Open(target, after.IsFolder ? Others.MayWrite : isNewContents ? Others.StayOut : Others.MayRead);

            if (item is null || !item.Is(libraryId, before.Key) || (!after.IsFolder && !item.IsUnchanged))
            {
                return false;
            }

            if (after.IsFolder || item.Identity!.FileId == wanted.FileId)
            {
                item.Become(wanted, isSame: true);
            }
            else if (item.Replace(wanted, after.Entry))
            {
                download(target);
            }

            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("update", target, e);
        }
    }

    /// <summary>Raised just before something gets another name or place here. Windows says nothing about what this app does.</summary>
    public event Action? Moving;

    public bool Move(string from, string to, SyncedItem after)
    {
        string source = FullPath(from);
        string target = FullPath(to);

        long? carried;

        try
        {
            using (OpenedItem? item = OpenedItem.Open(source, Others.MayWrite))
            {
                carried = item is null ? null : KeyOf(item);

                if (item is null || (carried is not null && carried != after.Key))
                {
                    return false;
                }
            }

            Moving?.Invoke();
            MoveItem(source, target, after.IsFolder);
        }
        catch (Exception e) when (e is UnauthorizedAccessException || (e is IOException refusal && IsRefusedByRights(refusal, target)))
        {
            // In a read-only library Windows lets nobody move anything in, not even this app. Showing it anew
            // works, at the cost of downloading it again.
            return LeftBehind.Clear(source, libraryId) && Add(to.LastIndexOf('/') is >= 0 and int slash ? to[..slash] : string.Empty, after);
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("move", source, e);
        }

        // Moving marks an item as changed here, which it is not. If that cannot be put right now, Read does it later.
        Settle(to, after, null, carried);
        return true;
    }

    public bool Rename(string relative, string name)
    {
        string source = FullPath(relative);

        try
        {
            Moving?.Invoke();
            MoveItem(source, Path.Combine(Path.GetDirectoryName(source)!, name), Directory.Exists(source));
            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("rename", source, e);
        }
    }

    public void Finish(IReadOnlyCollection<string> folders)
    {
        foreach (string folder in folders)
        {
            Placeholders.RefreshExplorer(FullPath(folder));
        }
    }

    /// <summary>Returns a file's or folder's attributes, or null when there is nothing there.</summary>
    public static FileAttributes? AttributesOf(string fullPath)
    {
        try
        {
            return File.GetAttributes(fullPath);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static bool IsListedFolder(string fullPath) =>
        AttributesOf(fullPath) is { } attributes
        && attributes.HasFlag(FileAttributes.Directory)
        && !attributes.HasFlag(Placeholders.NotFullyHere);

    /// <summary>True for the ways a file operation fails when a program has the file open or Windows refuses it.</summary>
    public static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or Win32Exception or COMException;

    /// <summary>
    /// Whether something could not be moved because the folder it goes to may only be read. For a folder Windows says the same
    /// when a program has something in it open, and then it only has to wait.
    /// </summary>
    private static bool IsRefusedByRights(IOException e, string target) =>
        FileHandles.Code(e) == (int)WIN32_ERROR.ERROR_ACCESS_DENIED && FolderProtection.RefusesNewIn(Path.GetDirectoryName(target)!);

    private static void MoveItem(string from, string to, bool isFolder)
    {
        if (isFolder)
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to);
        }
    }

    /// <summary>Opens a file so that nobody can write to it, and downloads what is missing of it.</summary>
    private static OpenedItem? OpenToSend(string target)
    {
        OpenedItem? item = OpenedItem.Open(target, Others.MayRead);

        if (item?.Attributes.HasFlag(Placeholders.NotFullyHere) != true)
        {
            return item;
        }

        using (item)
        {
            item.Download();
        }

        return OpenedItem.Open(target, Others.MayRead);
    }

    private static bool Failed(string what, string target, Exception reason)
    {
        // File names are private, so they go to the debug log only, which is off unless someone turns it on.
        Logger.Info("Could not {0} an item yet: {1}", what, reason.Message);
        Logger.Debug("The item is {0}", target);
        return false;
    }

    /// <summary>
    /// Deletes what may go with a folder: the files that programs and Windows keep for themselves.
    /// </summary>
    /// <returns>False when the folder holds anything else.</returns>
    private static bool DeleteLeftovers(string folder)
    {
        if (!IsListedFolder(folder))
        {
            return true;
        }

        IReadOnlyList<ListedItem> left = ListedItem.In(folder);

        if (left.Any(item => item.Kind != LocalKind.File || !LocalNames.IsLeftover(item.Name)))
        {
            return false;
        }

        foreach (ListedItem item in left)
        {
            using OpenedItem? file = OpenedItem.Open(Path.Combine(folder, item.Name), Others.MayRead, toDelete: true);
            file?.Delete();
        }

        return true;
    }

    /// <summary>Works out which item of the library this is, if any, and whether it is unchanged.</summary>
    /// <param name="folder">The full path of the folder it is in.</param>
    /// <param name="item">The item.</param>
    /// <param name="known">What was last there under its name.</param>
    /// <returns>The item, or null when it was gone before it could be looked at.</returns>
    private LocalItem? Recognise(string folder, ListedItem item, SyncedItem? known)
    {
        LocalItem found = new(item.Name, item.Kind)
        {
            IsListed = item.Kind != LocalKind.Folder || item.IsFullyHere,
            IsOnline = item is { Kind: LocalKind.File, IsPlaceholder: true, IsFullyHere: false },
            Size = item.Size,
            Modified = item.Modified,
        };

        if (item.Kind == LocalKind.Link || !item.IsPlaceholder)
        {
            return found;
        }

        // Nearly every file is this one: Windows vouches for it, and it is where it was. Folders are always looked at,
        // because Windows' mark says nothing about their names.
        if (item is { Kind: LocalKind.File, IsInSync: true }
            && known is { IsFolder: false }
            && known.Name == item.Name
            && known.Entry.Size == item.Size
            && FileDates.Shown(known.Entry.Modified) == item.Modified)
        {
            return found with { Key = known.Key, ContentsId = known.Entry.Id };
        }

        string target = Path.Combine(folder, item.Name);
        using OpenedItem? opened = OpenedItem.Open(target, Others.MayWrite);

        if (opened is null)
        {
            return null;
        }

        // Something from another library is new here, wherever its contents are.
        if (KeyOf(opened) is null || opened.Identity is not { } identity)
        {
            return found;
        }

        if (item.Kind == LocalKind.Folder)
        {
            return found with { Key = identity.Key };
        }

        if (opened.HasOnlyNewDate)
        {
            return found with { Key = identity.Key, ContentsId = identity.FileId, Size = opened.Size, Modified = opened.Modified, NewDateStamp = opened.Stamp };
        }

        string? contentsId = opened.IsUnchanged ? identity.FileId : _inUse.ContentsOf(target, opened);

        if (opened is { IsUnchanged: true, IsInSync: false } && known?.Key == identity.Key && known.Name == item.Name && known.Entry.Id == contentsId)
        {
            // It is what the server has, but an earlier attempt to say so failed. Without this, Explorer would show
            // it as waiting for ever.
            Settle(target, identity);
        }

        return found with { Key = identity.Key, ContentsId = contentsId, Size = opened.Size, Modified = opened.Modified };
    }

    /// <summary>The key an item carries, or null when it is new to this library.</summary>
    private long? KeyOf(OpenedItem item) =>
        item.Identity is { } identity && identity.LibraryId == libraryId && identity.Key != SyncedTree.Top ? identity.Key : null;

    /// <summary>
    /// Whether what is in an item's place is still what was seen there. Without this, something that was moved there in
    /// the meantime would be taken for it, and what it was before for deleted.
    /// </summary>
    /// <param name="there">What is in the place now.</param>
    /// <param name="item">What it is to become.</param>
    /// <param name="stamp">What tells its contents apart, which is certain on its own. Null when only its place counts.</param>
    /// <param name="carried">The key it carried when it was seen.</param>
    private bool IsSameItem(OpenedItem there, SyncedItem item, string? stamp, long? carried)
    {
        if (there.Attributes.HasFlag(FileAttributes.Directory) != item.IsFolder)
        {
            return false;
        }

        return stamp is not null ? there.Stamp == stamp : KeyOf(there) is var key && (key == carried || key == item.Key);
    }

    private void Settle(string target, PlaceholderIdentity identity)
    {
        try
        {
            using OpenedItem? file = OpenedItem.Open(target, Others.MayRead);

            if (file is not null && file.Is(libraryId, identity.Key))
            {
                Settle(file, identity, null);
            }
        }
        catch (Exception e) when (IsExpected(e))
        {
            Failed("mark", target, e);
        }
    }

    /// <summary>Records what a file is that nobody can write to at the moment.</summary>
    private bool Settle(OpenedItem file, PlaceholderIdentity wanted, string? stamp)
    {
        if (stamp is null && (!file.IsUnchanged || file.Identity!.FileId != wanted.FileId))
        {
            return SettlePlace(file, wanted.Key);
        }

        file.Become(wanted, isSame: true);
        return true;
    }

    /// <summary>
    /// Records which item a changed file is, when only its place or name was saved. What it holds is still to be sent.
    /// </summary>
    private bool SettlePlace(OpenedItem file, long key)
    {
        if (file.Identity is not { } identity)
        {
            return false;
        }

        file.Become(identity with { LibraryId = libraryId, Key = key }, isSame: false);
        return true;
    }

    /// <summary>
    /// Records what a file is that a program has open. Windows would take a mark for true even if the program goes on
    /// writing, so the file gets none until it is closed.
    /// </summary>
    private bool SettleInUse(string target, SyncedItem item, string? stamp, long? carried)
    {
        try
        {
            using OpenedItem? file = OpenedItem.Open(target, Others.MayWrite);

            if (file is null || !IsSameItem(file, item, stamp, carried))
            {
                return false;
            }

            if (stamp is null)
            {
                return SettlePlace(file, item.Key);
            }

            PlaceholderIdentity wanted = PlaceholderIdentity.For(libraryId, item);

            file.Become(wanted, isSame: false);
            _inUse.Remember(target, wanted, file.Stamp);
            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return Failed("mark", target, e);
        }
    }

    private LocalFile? OpenInUse(string target)
    {
        try
        {
            return _inUse.Open(target);
        }
        catch (Exception e) when (IsExpected(e))
        {
            Failed("read", target, e);
            return null;
        }
    }
}

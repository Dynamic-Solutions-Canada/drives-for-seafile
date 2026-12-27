using System.Collections.Concurrent;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace SeafileSync.Folders;

/// <summary>
/// An ordinary folder of this computer that is synced, such as Documents. All of its files are really there, and belong to
/// the person: nothing is added to them, and nothing in them is ever changed before it is certain what it replaces.
/// </summary>
/// <param name="disk">The disk.</param>
/// <param name="pair">The folder, and what was known about it when the person chose it.</param>
/// <param name="records">What is known about its files.</param>
/// <param name="synced">What both sides last agreed on.</param>
/// <param name="downloads">Brings the contents of files here.</param>
/// <param name="clock">Tells the time.</param>
internal sealed class OrdinaryFolder(IDisk disk, FolderPair pair, LocalRecords records, SyncedTree synced, FileDownloads downloads, TimeProvider clock) : ILocalFolder, IDocumentFolder
{
    private readonly string _folder = pair.Folder;

    private readonly SettledContents _settled = new(clock);

    /// <summary>The files that were opened to be sent, by path, and where their checksums come from.</summary>
    private readonly ConcurrentDictionary<string, (string Stamp, Func<string?> Checksum)> _opened = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether this is the desktop, on which programs put shortcuts to themselves.</summary>
    private readonly bool _isDesktop = pair.UsualFolder == nameof(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>What was found out about shortcuts, by stamp, so that each is read only once.</summary>
    private readonly ConcurrentDictionary<string, bool> _shortcuts = [];

    /// <summary>The names in each folder of which the disk said that they changed, until the folder is read again.</summary>
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> _noticed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Raised with a folder in which there are files that say who has a document open.</summary>
    public event Action<string>? OwnerFilesSeen;

    /// <summary>The full path of something in the folder.</summary>
    public string FullPath(string relative) =>
        relative.Length == 0 ? _folder : Path.Combine(_folder, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <inheritdoc/>
    /// <remarks>
    /// The folder itself always counts as listed. If it could not be found, that would otherwise pass for one that shows
    /// nothing yet.
    /// </remarks>
    public bool IsListed(string path)
    {
        try
        {
            return path.Length == 0 || disk.Find(FullPath(path))?.Kind == LocalKind.Folder;
        }
        catch (Exception e) when (IsExpected(e))
        {
            // What cannot be looked at cannot be changed either, so it waits.
            return false;
        }
    }

    public IReadOnlyList<LocalItem> Read(string path, IReadOnlyDictionary<string, SyncedItem> known)
    {
        string parent = FullPath(path);
        List<LocalItem> items = [];
        bool hasOwnerFiles = false;

        // Before the folder is listed, so that what is noticed from here on counts next time.
        _noticed.TryRemove(path, out ConcurrentDictionary<string, bool>? noticed);

        foreach (DiskItem item in ListOrKeep(path, noticed))
        {
            if (DownloadNames.IsDownload(item.Name))
            {
                ClearLeftDownload(Path.Combine(parent, item.Name), item);
                continue;
            }

            hasOwnerFiles |= OwnerFiles.IsOwnerFile(item.Name);

            if (Recognise(Path.Combine(parent, item.Name), item, known.GetValueOrDefault(item.Name), noticed?.ContainsKey(item.Name) == true) is { } found)
            {
                items.Add(found);
            }
        }

        if (hasOwnerFiles)
        {
            OwnerFilesSeen?.Invoke(path);
        }

        return items;
    }

    /// <summary>Notes that the disk said of an item that it changed.</summary>
    /// <param name="parent">The folder it is in, with forward slashes.</param>
    /// <param name="name">Its name.</param>
    public void Notice(string parent, string name) => _noticed.GetOrAdd(parent, _ => new(StringComparer.OrdinalIgnoreCase))[name] = true;

    /// <summary>Forgets what was noticed in a folder that is gone.</summary>
    public void ForgetNoticed(string path) => _noticed.TryRemove(path, out _);

    /// <inheritdoc/>
    /// <remarks>Everything is listed from the start.</remarks>
    public IReadOnlyList<FilledFolder> FindFilled() => [];

    public bool IsIntact
    {
        get
        {
            try
            {
                return disk.IdentityOf(_folder) == pair.Identity && disk.IsStillUsual(pair.UsualFolder, _folder);
            }
            catch (Exception e) when (IsExpected(e))
            {
                return false;
            }
        }
    }

    public bool IsProgramShortcut(string path)
    {
        if (!_isDesktop)
        {
            return false;
        }

        string target = FullPath(path);

        try
        {
            if (disk.Find(target) is not { Size: <= ProgramShortcut.LongestFile } item)
            {
                return false;
            }

            if (_shortcuts.TryGetValue(item.Stamp, out bool known))
            {
                return known;
            }

            using DiskFile? file = disk.Open(target, whileQuiet: true);

            if (file is not { Item.Size: <= ProgramShortcut.LongestFile })
            {
                return false;
            }

            byte[] contents = new byte[file.Item.Size];
            file.Contents.ReadExactly(contents);
            return _shortcuts[file.Item.Stamp] = ProgramShortcut.Is(item.Name, contents);
        }
        catch (Exception e) when (IsExpected(e))
        {
            // While nobody can read it, it cannot be sent either, and is asked about again by then.
            return false;
        }
    }

    public LocalFile? Open(string path)
    {
        string target = FullPath(path);

        try
        {
            DiskFile? file = disk.Open(target, whileQuiet: true);

            if (file is null)
            {
                return null;
            }

            WaitForNextTime(file.Item);
            CheckedStream contents = new(file.Contents);
            _opened[path] = (file.Item.Stamp, () => contents.Checksum);
            return new LocalFile(contents, file.Item.Size, file.Item.Modified, file.Item.Stamp);
        }
        catch (FileInUseException)
        {
            return OpenInUse(path, target);
        }
    }

    public bool IsStill(string path, string stamp)
    {
        try
        {
            return disk.Find(FullPath(path), whileQuiet: true)?.Stamp == stamp;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    public bool Settle(string path, SyncedItem item, string? stamp, long? carried)
    {
        string target = FullPath(path);

        try
        {
            if (disk.Find(target) is not { } there || there.Kind != (item.IsFolder ? LocalKind.Folder : LocalKind.File))
            {
                return false;
            }

            LocalRecord? record = records.Find(there, item.Key);

            if (stamp is null ? record?.Key != carried && record?.Key != item.Key : there.Stamp != stamp)
            {
                return false;
            }

            string? contents = stamp is not null ? item.Entry.Id : IsUnchanged(record, there) ? record!.ContentsId : null;
            string? checksum = stamp is not null ? ChecksumOf(path, stamp) : contents is null ? null : record!.Checksum;

            // One file can be here under two names, and then the other one goes on being known by its own key.
            if (record is not null && record.Key != item.Key && record.Key == carried && synced.Find(record.Key) is null)
            {
                records.Remove(record.Key);
            }

            if (contents == item.Entry.Id)
            {
                there = WithDate(target, there, item.Entry.Modified);
            }

            records.Save(new LocalRecord(item.Key, there, item.IsFolder ? null : contents, checksum));
            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    public bool Add(string parent, SyncedItem item)
    {
        string target = Path.Combine(FullPath(parent), item.Name);

        try
        {
            if (!item.IsFolder)
            {
                return Put(target, item, replaced: null);
            }

            if (disk.MakeFolder(target) is not { } made)
            {
                return false;
            }

            records.Save(new LocalRecord(item.Key, made, null, null));
            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    public bool Remove(string path, SyncedItem item)
    {
        string target = FullPath(path);

        try
        {
            if (disk.Find(target) is not { } there)
            {
                return true;
            }

            LocalRecord? record = records.Find(there, item.Key);

            if (record?.Key != item.Key || !(item.IsFolder ? DeleteLeftovers(target) : IsUnchanged(record, there)) || !disk.Delete(target, there))
            {
                return false;
            }

            records.Remove(item.Key);
            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>There is no such folder here: every one was made with what is in it.</remarks>
    public bool RemoveUnopened(string path) => false;

    public bool Change(string path, SyncedItem before, SyncedItem after)
    {
        string target = FullPath(path);

        try
        {
            if (disk.Find(target) is not { } there || records.Find(there, before.Key) is not { } record || record.Key != before.Key)
            {
                return false;
            }

            if (after.IsFolder)
            {
                return true;
            }

            if (!IsUnchanged(record, there))
            {
                return false;
            }

            if (record.ContentsId != after.Entry.Id)
            {
                return Put(target, after, there);
            }

            if (there.Modified != DiskItem.Possible(after.Entry.Modified))
            {
                if (disk.SetDate(target, there, DiskItem.Possible(after.Entry.Modified)) is not { } dated)
                {
                    return false;
                }

                records.Save(record with { Item = dated });
            }

            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    public bool Move(string from, string to, SyncedItem after)
    {
        string source = FullPath(from);
        string target = FullPath(to);

        try
        {
            if (disk.Find(source) is not { } there)
            {
                return false;
            }

            LocalRecord? record = records.Find(there, after.Key);

            if (record is not null && record.Key != after.Key)
            {
                return false;
            }

            bool isUnchanged = IsUnchanged(record, there);
            DiskItem moved = disk.Move(source, target);

            if (isUnchanged && IsSameContents(there, moved))
            {
                moved = record!.ContentsId == after.Entry.Id ? WithDate(target, moved, after.Entry.Modified) : moved;
                records.Save(record with { Item = moved });
            }
            else
            {
                records.Save(new LocalRecord(after.Key, moved, null, null));
            }

            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    public bool Rename(string path, string name)
    {
        string source = FullPath(path);

        try
        {
            if (disk.Find(source) is not { } there)
            {
                return false;
            }

            LocalRecord? record = records.Find(there);
            DiskItem moved = disk.Move(source, Path.Combine(Path.GetDirectoryName(source)!, name));

            // A new name counts as a change to the disk, but not to what the file holds.
            if (record is not null && IsUnchanged(record, there) && IsSameContents(there, moved))
            {
                records.Save(record with { Item = moved });
            }

            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    public void Finish(IReadOnlyCollection<string> folders)
    {
    }

    public IReadOnlyList<string> FilesIn(string path)
    {
        try
        {
            return [.. disk.List(FullPath(path)).Where(item => item.Kind == LocalKind.File).Select(item => item.Name)];
        }
        catch (Exception e) when (IsExpected(e))
        {
            return [];
        }
    }

    public bool IsInUse(string path)
    {
        try
        {
            disk.Find(FullPath(path), whileQuiet: true);
            return false;
        }
        catch (FileInUseException)
        {
            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    public bool IsSent(string path, SyncedItem item)
    {
        try
        {
            return disk.Find(FullPath(path), whileQuiet: true) is { } there
                && records.Find(there, item.Key) is { } record
                && record.Key == item.Key
                && record.ContentsId == item.Entry.Id
                && IsUnchanged(record, there);
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Files only, by the same mark that a person can set in a file's properties. Changing who may do what in a folder would
    /// stay behind if this app were taken away, and a change that is made there waits anyway.
    /// </remarks>
    public bool SetAccess(string path, SyncedItem item, ItemAccess access)
    {
        if (item.IsFolder)
        {
            return true;
        }

        string target = FullPath(path);

        try
        {
            if (disk.Find(target) is not { } there || records.Find(there, item.Key) is not { } record || record.Key != item.Key)
            {
                return false;
            }

            if (disk.SetReadOnly(target, there, access == ItemAccess.ReadOnly) is not { } after)
            {
                return false;
            }

            if (IsUnchanged(record, there))
            {
                records.Save(record with { Item = after });
            }

            return true;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return false;
        }
    }

    /// <summary>Which item something in the folder is known as. Null for anything new.</summary>
    /// <param name="path">Where it is, with forward slashes.</param>
    public SyncedItem? Known(string path)
    {
        try
        {
            return disk.Find(FullPath(path)) is { } there && records.Find(there, synced.FindAt(path)?.Key) is { } record ? synced.Find(record.Key) : null;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return null;
        }
    }

    /// <summary>True for the ways a file operation fails when a program has the file open or the disk refuses it.</summary>
    private static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException;

    /// <summary>Whether a file is exactly as it was when it was written down with what it holds.</summary>
    private static bool IsUnchanged(LocalRecord? record, DiskItem there) => record?.ContentsId is not null && record.Item.Stamp == there.Stamp;

    /// <summary>Whether a file still holds the same after it got another name, which the disk counts as a change.</summary>
    private static bool IsSameContents(DiskItem before, DiskItem after) =>
        before.Id == after.Id && before.Size == after.Size && before.Written == after.Written;

    /// <summary>Works out which item this is, if any, and whether it is unchanged.</summary>
    /// <param name="target">Its full path.</param>
    /// <param name="item">What the disk said about it when the folder was listed.</param>
    /// <param name="known">What was last there under its name.</param>
    /// <param name="isNoticed">Whether the disk said that it changed.</param>
    /// <returns>The item, or null when it was gone before it could be looked at.</returns>
    private LocalItem? Recognise(string target, DiskItem item, SyncedItem? known, bool isNoticed)
    {
        if (item.Kind == LocalKind.Link)
        {
            return new LocalItem(item.Name, LocalKind.Link);
        }

        LocalRecord? record = records.Find(item, known?.Key);

        // A list of a folder can be out of date: Windows brings it up to date for a file that a program has open only once that
        // is closed, and for one with several names only under the one that was used. So the file itself is asked before it
        // counts as changed, and also before it counts as unchanged when there is reason to doubt that.
        if (item.Kind == LocalKind.File && record?.ContentsId is not null && (isNoticed || !IsUnchanged(record, item) || records.HasSeveralNames(item)))
        {
            if (LookAgain(target) is not { } now)
            {
                return null;
            }

            item = now with { Name = item.Name };
            record = records.Find(item, known?.Key);

            if (record is not null && !IsUnchanged(record, item))
            {
                record = Compare(target, item, record);
            }
        }

        return new LocalItem(item.Name, item.Kind)
        {
            Key = record?.Key,
            ContentsId = IsUnchanged(record, item) ? record!.ContentsId : null,
            Size = item.Size,
            Modified = item.Modified,
        };
    }

    /// <summary>Lists a folder. When that fails, what was noticed in it is kept for the next time.</summary>
    private IReadOnlyList<DiskItem> ListOrKeep(string path, ConcurrentDictionary<string, bool>? noticed)
    {
        try
        {
            return disk.List(FullPath(path));
        }
        catch
        {
            foreach (string name in noticed?.Keys ?? [])
            {
                Notice(path, name);
            }

            throw;
        }
    }

    private DiskItem? LookAgain(string target)
    {
        try
        {
            return disk.Find(target) is { Kind: LocalKind.File } item ? item : null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException)
        {
            // It is there, and must not pass for gone.
            throw new IOException(e.Message, e);
        }
    }

    /// <summary>
    /// Finds out about a file that has its old length and date, but in which the disk noted some change, whether it is only
    /// another name or mark. Reading it is the only certain way, because some programs put the old date back.
    /// </summary>
    /// <returns>What is known about it from then on.</returns>
    private LocalRecord Compare(string target, DiskItem item, LocalRecord record)
    {
        if (record.Checksum is null || record.ContentsId is null || !IsSameContents(record.Item, item))
        {
            return record;
        }

        try
        {
            using DiskFile? file = disk.Open(target, whileQuiet: true);

            if (file is null || file.Item.Stamp != item.Stamp || CheckedStream.Of(file.Contents) != record.Checksum || disk.Find(target, whileQuiet: true)?.Stamp != item.Stamp)
            {
                return record;
            }

            LocalRecord same = record with { Item = item };
            records.Save(same);
            return same;
        }
        catch (Exception e) when (IsExpected(e))
        {
            // Until it can be read it counts as changed, which loses nothing.
            return record;
        }
    }

    /// <summary>Puts a download in its place and writes down what it is.</summary>
    /// <param name="target">Its place.</param>
    /// <param name="item">What it is from then on.</param>
    /// <param name="replaced">What it takes the place of, or null when nothing may be there.</param>
    private bool Put(string target, SyncedItem item, DiskItem? replaced)
    {
        if (downloads.Find(item.Entry.Id) is not { } arrived)
        {
            return false;
        }

        DiskItem download = arrived.Item;

        if (download.Modified != DiskItem.Possible(item.Entry.Modified))
        {
            // The same contents were wanted in another place too, with another date.
            if (disk.SetDate(arrived.Path, download, DiskItem.Possible(item.Entry.Modified)) is not { } dated)
            {
                return false;
            }

            download = dated;
        }

        if (!disk.Put(arrived.Path, target, replaced))
        {
            return false;
        }

        downloads.Placed(item.Entry.Id);

        // From the moment it was in place, someone may have changed it. Then it counts as changed, and is sent.
        DiskItem there = disk.Find(target) ?? throw new IOException("A file is gone again.");
        bool isSame = IsSameContents(download, there);
        records.Save(new LocalRecord(item.Key, there, isSame ? item.Entry.Id : null, isSame ? arrived.Checksum : null));
        return true;
    }

    /// <summary>
    /// Gives a file whose contents are the server's the server's date too. If that is not possible now, it keeps its own:
    /// what was done to the file before this still has to be written down.
    /// </summary>
    private DiskItem WithDate(string target, DiskItem there, long modified)
    {
        if (there.Kind != LocalKind.File || there.Modified == DiskItem.Possible(modified))
        {
            return there;
        }

        try
        {
            return disk.SetDate(target, there, DiskItem.Possible(modified)) ?? there;
        }
        catch (Exception e) when (IsExpected(e))
        {
            return there;
        }
    }

    private LocalFile? OpenInUse(string path, string target)
    {
        if (disk.Find(target) is not { } item)
        {
            return null;
        }

        byte[]? contents = _settled.Read(target, item.Size, () => disk.Open(target, whileQuiet: false)?.Contents ?? throw new FileNotFoundException());

        if (contents is null)
        {
            return null;
        }

        _opened[path] = (item.Stamp, () => CheckedStream.Of(contents));
        return new LocalFile(new MemoryStream(contents), contents.Length, item.Modified, item.Stamp) { IsCopy = true };
    }

    /// <summary>
    /// Waits, for a file that was written this very moment, until the disk's clock has moved on. A change after that shows in
    /// the file's times.
    /// </summary>
    private void WaitForNextTime(DiskItem item)
    {
        TimeSpan since = DateTime.UtcNow - new DateTime(item.Changed, DateTimeKind.Utc);

        if (since >= TimeSpan.Zero && since < disk.ClockStep)
        {
            Thread.Sleep(disk.ClockStep - since);
        }
    }

    private string? ChecksumOf(string path, string stamp) =>
        _opened.TryRemove(path, out (string Stamp, Func<string?> Checksum) opened) && opened.Stamp == stamp ? opened.Checksum() : null;

    /// <summary>
    /// Deletes what may go with a folder: the files that programs and Windows keep for themselves.
    /// </summary>
    /// <returns>False when the folder holds anything else.</returns>
    private bool DeleteLeftovers(string parent)
    {
        IReadOnlyList<DiskItem> left = disk.List(parent);

        if (left.Any(item => item.Kind != LocalKind.File || !LocalNames.IsLeftover(item.Name)))
        {
            return false;
        }

        return left.All(item => disk.Delete(Path.Combine(parent, item.Name), item));
    }

    /// <summary>Deletes a download that was left when the app or the computer stopped in the middle of it.</summary>
    private void ClearLeftDownload(string target, DiskItem item)
    {
        if (item.Kind != LocalKind.File || downloads.IsNeeded(target))
        {
            return;
        }

        try
        {
            disk.Delete(target, item);
        }
        catch (Exception e) when (IsExpected(e))
        {
            // The next look tries again.
        }
    }
}

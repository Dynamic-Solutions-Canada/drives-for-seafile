using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SeafileSync.Objects;
using SeafileSync.Trees;

namespace SeafileSync.Local;

/// <summary>One item of a library as it was when this computer and the server last had it the same.</summary>
/// <param name="Key">Identifies the item on this computer for good, whatever it is renamed to or moved into.</param>
/// <param name="Parent">The key of the folder it was in, or <see cref="SyncedTree.Top"/>.</param>
/// <param name="Entry">
/// Its name, contents and date. A folder's ID is <see cref="SyncedTree.Incomplete"/> while something below it still
/// differs.
/// </param>
public sealed record SyncedItem(long Key, long Parent, FolderEntry Entry)
{
    public string Name => Entry.Name;

    public bool IsFolder => Entry.IsFolder;
}

/// <summary>What has to be known about an item after a restart, apart from what both sides agreed on.</summary>
public enum ItemMark
{
    /// <summary>It locked the file on the server, because the document is open here.</summary>
    LockedHere = 1,

    /// <summary>It keeps programs here from changing the item, because the server would refuse the change.</summary>
    Protected = 2,

    /// <summary>It was deleted here, and someone has to agree before it is deleted on the server.</summary>
    DeletionHeld = 3,

    /// <summary>It was deleted on the server, and someone has to agree before it is deleted here.</summary>
    RemovalHeld = 4,

    /// <summary>For the top folder: the server was put back to an earlier state, and not everything was compared with that yet.</summary>
    PutBack = 5,

    /// <summary>
    /// For a folder: it is being listed for the first time. What is in it is known already, but whoever looks into it may
    /// not see all of it yet.
    /// </summary>
    BeingListed = 6,

    /// <summary>
    /// It was deleted on the server while it had another name or place here, so it stayed. It is a file of its own from then
    /// on, and never an old version of another one that has its name.
    /// </summary>
    Outlived = 7,
}

/// <summary>
/// What one library's folder and the server last agreed on. Comparing each side with this, and not with each other,
/// is what tells a file that was added on one side from one that was deleted on the other.
/// </summary>
/// <remarks>
/// Only folders that were listed on this computer have their contents here. An item is written down only after it is
/// really there, and struck off only after it is really gone, so stopping at any moment never makes something look
/// deleted that was not.
/// </remarks>
public sealed class SyncedTree
{
    /// <summary>Stands for the library's own folder, which has no record.</summary>
    public const long Top = 0;

    /// <summary>In place of a folder's ID: something in it is not the same on both sides yet.</summary>
    public const string Incomplete = "";

    private const string Columns = "key, parent, name, id, is_folder, size, modified, modified_by, mode";

    private readonly SqliteFile _file;
    private readonly string _driveKey;
    private readonly string _libraryId;

    internal SyncedTree(SqliteFile file, string driveKey, string libraryId)
    {
        (_file, _driveKey, _libraryId) = (file, driveKey, libraryId);
    }

    /// <summary>
    /// The library's top folder in the state that is shown. Null until one is shown, and <see cref="Incomplete"/>
    /// while one is shown only in part.
    /// </summary>
    public string? RootId
    {
        get => _file.ReadOne("SELECT root_id FROM mirrors WHERE drive_key = $drive AND library_id = $library", ("$drive", _driveKey), ("$library", _libraryId)) as string;
        set => _file.Execute(
            "UPDATE mirrors SET root_id = $root WHERE drive_key = $drive AND library_id = $library",
            ("$root", value),
            ("$drive", _driveKey),
            ("$library", _libraryId));
    }

    /// <summary>A save that was started and is not written down yet, or null.</summary>
    internal string? PendingSave
    {
        get => _file.ReadOne("SELECT pending_save FROM mirrors WHERE drive_key = $drive AND library_id = $library", ("$drive", _driveKey), ("$library", _libraryId)) as string;
        set => _file.Execute(
            "UPDATE mirrors SET pending_save = $save WHERE drive_key = $drive AND library_id = $library",
            ("$save", value),
            ("$drive", _driveKey),
            ("$library", _libraryId));
    }

    /// <summary>The newest state of the library that was seen on the server, and when it was made. Null before the first.</summary>
    internal (string Id, long Created)? LastState
    {
        get => _file.Read(
            "SELECT last_state, last_state_created FROM mirrors WHERE drive_key = $drive AND library_id = $library AND last_state IS NOT NULL",
            row => ((string, long)?)(row.GetString(0), row.GetInt64(1)),
            ("$drive", _driveKey),
            ("$library", _libraryId)).SingleOrDefault();
        set => _file.Execute(
            "UPDATE mirrors SET last_state = $id, last_state_created = $created WHERE drive_key = $drive AND library_id = $library",
            ("$id", value?.Id),
            ("$created", value?.Created),
            ("$drive", _driveKey),
            ("$library", _libraryId));
    }

    /// <summary>
    /// Whether the server was put back to an earlier state, and not everything was compared with that yet. What it has can then
    /// be older than what is here, also where nobody changed anything here since.
    /// </summary>
    internal bool WasPutBack
    {
        get => MarkedAs(ItemMark.PutBack).Count > 0;
        set
        {
            if (value)
            {
                Mark(Top, ItemMark.PutBack);
            }
            else if (WasPutBack)
            {
                Unmark(Top, ItemMark.PutBack);
            }
        }
    }

    /// <summary>
    /// Forgets everything both sides agreed on. The next round then compares them afresh: nothing is deleted on either,
    /// and where they differ, both are kept.
    /// </summary>
    internal void ForgetAll() => InTransaction(() =>
    {
        ReplaceChildren(Top, []);
        RootId = Incomplete;
        PendingSave = null;
    });

    /// <summary>
    /// Makes up a key. They are random rather than counted, so that a file left over from before the state was lost
    /// is never taken for another one.
    /// </summary>
    public static long NewKey() => (BitConverter.ToInt64(RandomNumberGenerator.GetBytes(sizeof(long))) & long.MaxValue) | 1;

    public SyncedItem? Find(long key) => _file.Read(
        $"SELECT {Columns} FROM synced_items WHERE key = $key AND drive_key = $drive AND library_id = $library",
        ReadItem,
        ("$key", key),
        ("$drive", _driveKey),
        ("$library", _libraryId)).SingleOrDefault();

    public IReadOnlyList<SyncedItem> ChildrenOf(long parent) => _file.Read(
        $"SELECT {Columns} FROM synced_items WHERE drive_key = $drive AND library_id = $library AND parent = $parent ORDER BY name",
        ReadItem,
        ("$drive", _driveKey),
        ("$library", _libraryId),
        ("$parent", parent));

    /// <summary>How many files there are in the whole library, as far as it is known here.</summary>
    public int CountFiles() => (int)(long)_file.ReadOne(
        "SELECT COUNT(*) FROM synced_items WHERE drive_key = $drive AND library_id = $library AND is_folder = 0",
        ("$drive", _driveKey),
        ("$library", _libraryId))!;

    /// <summary>What is at a place in the library, or null when that is not known here.</summary>
    /// <param name="path">The place, with forward slashes.</param>
    public SyncedItem? FindAt(string path)
    {
        SyncedItem? item = null;

        foreach (string name in path.Split('/'))
        {
            item = FindIn(item?.Key ?? Top, name);

            if (item is null)
            {
                return null;
            }
        }

        return item;
    }

    /// <summary>The items with a mark.</summary>
    public IReadOnlyList<long> MarkedAs(ItemMark mark) => _file.Read(
        "SELECT key FROM item_marks WHERE drive_key = $drive AND library_id = $library AND mark = $mark",
        row => row.GetInt64(0),
        ("$drive", _driveKey),
        ("$library", _libraryId),
        ("$mark", (int)mark));

    /// <summary>Marks an item. The mark stays when the item itself is forgotten.</summary>
    public void Mark(long key, ItemMark mark) => _file.Execute(
        "INSERT OR IGNORE INTO item_marks (drive_key, library_id, key, mark) VALUES ($drive, $library, $key, $mark)",
        ("$drive", _driveKey),
        ("$library", _libraryId),
        ("$key", key),
        ("$mark", (int)mark));

    public void Unmark(long key, ItemMark mark) => _file.Execute(
        "DELETE FROM item_marks WHERE drive_key = $drive AND library_id = $library AND key = $key AND mark = $mark",
        ("$drive", _driveKey),
        ("$library", _libraryId),
        ("$key", key),
        ("$mark", (int)mark));

    /// <summary>The ID of a folder's record, or null when there is no such folder.</summary>
    public string? FolderIdOf(long key) => key == Top ? RootId : Find(key)?.Entry.Id;

    /// <summary>Where an item is in the library, with forward slashes. Empty for the library itself, null when it is not known.</summary>
    public string? PathOf(long key) => key == Top
        ? string.Empty
        : Find(key) is { } item && PathOf(item.Parent) is { } folder ? LibraryTree.Join(folder, item.Name) : null;

    /// <summary>Writes an item down, in place of what was known about it.</summary>
    public void Save(SyncedItem item) => _file.Execute(
        $"""
        INSERT OR REPLACE INTO synced_items (drive_key, library_id, {Columns})
        VALUES ($drive, $library, $key, $parent, $name, $id, $isFolder, $size, $modified, $modifiedBy, $mode)
        """,
        ("$drive", _driveKey),
        ("$library", _libraryId),
        ("$key", item.Key),
        ("$parent", item.Parent),
        ("$name", item.Entry.Name),
        ("$id", item.Entry.Id),
        ("$isFolder", item.Entry.IsFolder ? 1 : 0),
        ("$size", item.Entry.Size),
        ("$modified", item.Entry.Modified),
        ("$modifiedBy", item.Entry.ModifiedBy),
        ("$mode", item.Entry.Mode));

    /// <summary>Strikes an item off, with everything that was in it.</summary>
    public void Remove(long key) => InTransaction(() =>
    {
        foreach (SyncedItem child in ChildrenOf(key))
        {
            Remove(child.Key);
        }

        _file.Execute("DELETE FROM synced_items WHERE key = $key", ("$key", key));
    });

    /// <summary>
    /// Forgets everything else that is known under the names of these items. A folder on the server has one item of a name, so
    /// two that stand for it are the same one, which was not recognised here. Were the other kept, it would count as deleted
    /// here, and be deleted on the server together with what is known by the new key.
    /// </summary>
    /// <param name="items">What the server is known to have.</param>
    public void RemoveNamesakes(IReadOnlyCollection<SyncedItem> items) => InTransaction(() =>
    {
        foreach (IGrouping<long, SyncedItem> folder in items.GroupBy(item => item.Parent))
        {
            Dictionary<string, long> keys = [];

            foreach (SyncedItem item in folder)
            {
                keys[item.Name] = item.Key;
            }

            foreach (SyncedItem other in ChildrenOf(folder.Key).Where(child => keys.TryGetValue(child.Name, out long key) && key != child.Key))
            {
                Remove(other.Key);
            }
        }
    });

    /// <summary>Puts these in place of everything known about a folder's contents.</summary>
    public void ReplaceChildren(long parent, IEnumerable<SyncedItem> items) => InTransaction(() =>
    {
        foreach (SyncedItem old in ChildrenOf(parent))
        {
            Remove(old.Key);
        }

        foreach (SyncedItem item in items)
        {
            Save(item);
        }
    });

    /// <summary>Records which stored folder a folder's contents match, or <see cref="Incomplete"/>.</summary>
    public void SetFolderId(long key, string id)
    {
        if (key == Top)
        {
            RootId = id;
        }
        else
        {
            _file.Execute("UPDATE synced_items SET id = $id WHERE key = $key", ("$id", id), ("$key", key));
        }
    }

    /// <summary>Records that a folder, and so every folder around it, has something that is not the same on both sides.</summary>
    public void MarkIncomplete(long key) => InTransaction(() =>
    {
        long current = key;

        while (current != Top && Find(current) is { } folder)
        {
            SetFolderId(current, Incomplete);
            current = folder.Parent;
        }

        RootId = Incomplete;
    });

    /// <summary>Makes several changes as one: all of them last, or none.</summary>
    public void InTransaction(Action change) => _file.InTransaction(change);

    /// <summary>Whether an item is a folder or something in it, however deep.</summary>
    public bool IsAtOrIn(long key, long folder)
    {
        for (long? current = key; current is { } one; current = one == Top ? null : Find(one)?.Parent)
        {
            if (one == folder)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Something in a folder by its name. Windows ignores capital letters, so one that differs only in those will do.</summary>
    private SyncedItem? FindIn(long folder, string name) => _file.Read(
        $"""
        SELECT {Columns} FROM synced_items
        WHERE drive_key = $drive AND library_id = $library AND parent = $parent AND name = $name COLLATE NOCASE
        ORDER BY name <> $name
        """,
        ReadItem,
        ("$drive", _driveKey),
        ("$library", _libraryId),
        ("$parent", folder),
        ("$name", name)).FirstOrDefault();

    private static SyncedItem ReadItem(SqliteDataReader row) => new(
        row.GetInt64(0),
        row.GetInt64(1),
        new FolderEntry(row.GetString(2), row.GetString(3), row.GetInt64(4) != 0, row.GetInt64(5), row.GetInt64(6), row.GetString(7)) { Mode = row.GetInt32(8) });
}

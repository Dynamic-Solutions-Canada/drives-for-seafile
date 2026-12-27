using SeafileSync.Local;

namespace SeafileSync.Folders;

/// <summary>What the app knows about one item of an ordinary folder. The item itself carries nothing of this.</summary>
/// <param name="Key">The <see cref="SyncedItem"/> it stands for.</param>
/// <param name="Item">The item as it was when this was written down. Its name is not kept.</param>
/// <param name="ContentsId">The server's ID of what the file held then. Null for a file with changes, and for folders.</param>
/// <param name="Checksum">A checksum of what it held, to find out about a file that only looks as if it changed. Null when unknown.</param>
internal sealed record LocalRecord(long Key, DiskItem Item, string? ContentsId, string? Checksum);

/// <summary>
/// Remembers which item is which in one ordinary folder, by the disk's own numbers, so that nothing has to be added to the
/// person's files. Losing this loses nothing: everything is compared with the server again.
/// </summary>
internal sealed class LocalRecords
{
    private readonly SqliteFile _file;
    private readonly string _driveKey;
    private readonly string _libraryId;

    // Looked up for every item of every look through the folder, so all of it is kept in memory.
    private readonly Lock _lock = new();
    private readonly Dictionary<long, LocalRecord> _byKey;
    private readonly Dictionary<string, List<long>> _byDiskId = [];

    internal LocalRecords(SqliteFile file, string driveKey, string libraryId)
    {
        (_file, _driveKey, _libraryId) = (file, driveKey, libraryId);

        // What was deleted since goes now rather than at once, because a record can be written before its item is. But not while
        // a save is unfinished: that names what is here by the keys it had before, which the synced items may not have any more.
        _file.Execute(
            """
            DELETE FROM local_items WHERE drive_key = $drive AND library_id = $library
            AND key NOT IN (SELECT key FROM synced_items WHERE drive_key = $drive AND library_id = $library)
            AND NOT EXISTS (SELECT 1 FROM mirrors WHERE drive_key = $drive AND library_id = $library AND pending_save IS NOT NULL)
            """,
            ("$drive", driveKey),
            ("$library", libraryId));
        _byKey = _file.Read(
            "SELECT key, is_folder, disk_id, size, written, changed, contents_id, checksum FROM local_items WHERE drive_key = $drive AND library_id = $library",
            row => new LocalRecord(
                row.GetInt64(0),
                new DiskItem(string.Empty, row.GetInt64(1) != 0 ? Sync.LocalKind.Folder : Sync.LocalKind.File, row.GetString(2), row.GetInt64(3), row.GetInt64(4), row.GetInt64(5)),
                row.IsDBNull(6) ? null : row.GetString(6),
                row.IsDBNull(7) ? null : row.GetString(7)),
            ("$drive", driveKey),
            ("$library", libraryId)).ToDictionary(record => record.Key);

        foreach (LocalRecord record in _byKey.Values)
        {
            Index(record);
        }
    }

    /// <summary>Finds what is known about something on the disk.</summary>
    /// <param name="item">What is there.</param>
    /// <param name="likely">
    /// The key of what was last in its place. One file can be in a folder under two names, and is then known as two items.
    /// </param>
    public LocalRecord? Find(DiskItem item, long? likely = null)
    {
        lock (_lock)
        {
            if (!_byDiskId.TryGetValue(item.Id, out List<long>? keys))
            {
                return null;
            }

            long key = likely is { } expected && keys.Contains(expected) ? expected : keys[0];
            LocalRecord found = _byKey[key];
            return found.Item.Kind == item.Kind ? found : null;
        }
    }

    /// <summary>Whether something on the disk is in the folder under several names.</summary>
    public bool HasSeveralNames(DiskItem item)
    {
        lock (_lock)
        {
            return _byDiskId.TryGetValue(item.Id, out List<long>? keys) && keys.Count > 1;
        }
    }

    /// <summary>Writes down what an item is, in place of what was known by its key.</summary>
    public void Save(LocalRecord record)
    {
        lock (_lock)
        {
            _file.Execute(
                """
                INSERT OR REPLACE INTO local_items (drive_key, library_id, key, is_folder, disk_id, size, written, changed, contents_id, checksum)
                VALUES ($drive, $library, $key, $isFolder, $id, $size, $written, $changed, $contents, $checksum)
                """,
                ("$drive", _driveKey),
                ("$library", _libraryId),
                ("$key", record.Key),
                ("$isFolder", record.Item.Kind == Sync.LocalKind.Folder ? 1 : 0),
                ("$id", record.Item.Id),
                ("$size", record.Item.Size),
                ("$written", record.Item.Written),
                ("$changed", record.Item.Changed),
                ("$contents", record.ContentsId),
                ("$checksum", record.Checksum));
            Drop(record.Key);
            _byKey.Add(record.Key, record);
            Index(record);
        }
    }

    /// <summary>Forgets an item.</summary>
    public void Remove(long key)
    {
        lock (_lock)
        {
            _file.Execute(
                "DELETE FROM local_items WHERE drive_key = $drive AND library_id = $library AND key = $key",
                ("$drive", _driveKey),
                ("$library", _libraryId),
                ("$key", key));
            Drop(key);
        }
    }

    private void Index(LocalRecord record)
    {
        if (!_byDiskId.TryGetValue(record.Item.Id, out List<long>? keys))
        {
            _byDiskId.Add(record.Item.Id, keys = []);
        }

        keys.Add(record.Key);
    }

    private void Drop(long key)
    {
        if (_byKey.Remove(key, out LocalRecord? old) && _byDiskId.TryGetValue(old.Item.Id, out List<long>? keys))
        {
            keys.Remove(key);

            if (keys.Count == 0)
            {
                _byDiskId.Remove(old.Item.Id);
            }
        }
    }
}

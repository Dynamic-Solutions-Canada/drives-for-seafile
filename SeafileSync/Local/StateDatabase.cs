using Microsoft.Data.Sqlite;
using SeafileSync.Folders;
using SeafileSync.Objects;
using SeafileSync.Trees;

namespace SeafileSync.Local;

/// <summary>What one drive shows of one library.</summary>
/// <param name="LibraryId">The library.</param>
/// <param name="FolderName">Where its folder is in the drive. See <see cref="LibraryPlaces"/>.</param>
/// <param name="RootId">
/// The library's top folder in the state the drive shows. Null until it first shows one, and empty while it shows a
/// state only in part.
/// </param>
public sealed record MirrorState(string LibraryId, string FolderName, string? RootId);

/// <summary>
/// What the app has to remember about one account between runs: what each drive shows, what was last the same on both
/// sides, folder records already fetched, and library tokens. Safe to use from several threads.
/// </summary>
/// <remarks>
/// Losing the file loses no files: everything is then compared with the server again. What was deleted on one side only
/// comes back in that case, because nothing says any more that it was there before.
/// </remarks>
public sealed class StateDatabase : IFolderStore, IDisposable
{
    /// <summary>Raised with every change to the tables. A file from another version is started afresh.</summary>
    private const int SchemaVersion = 6;

    private const string Schema = """
        CREATE TABLE folder_records (id TEXT PRIMARY KEY, contents BLOB NOT NULL) WITHOUT ROWID;
        CREATE TABLE mirrors (
            drive_key TEXT NOT NULL,
            library_id TEXT NOT NULL,
            folder_name TEXT NOT NULL,
            root_id TEXT,
            pending_save TEXT,
            last_state TEXT,
            last_state_created INTEGER,
            PRIMARY KEY (drive_key, library_id)) WITHOUT ROWID;
        CREATE TABLE synced_items (
            key INTEGER PRIMARY KEY,
            drive_key TEXT NOT NULL,
            library_id TEXT NOT NULL,
            parent INTEGER NOT NULL,
            name TEXT NOT NULL,
            id TEXT NOT NULL,
            is_folder INTEGER NOT NULL,
            size INTEGER NOT NULL,
            modified INTEGER NOT NULL,
            modified_by TEXT NOT NULL,
            mode INTEGER NOT NULL);
        CREATE INDEX synced_items_by_parent ON synced_items (drive_key, library_id, parent);
        CREATE TABLE item_marks (
            drive_key TEXT NOT NULL,
            library_id TEXT NOT NULL,
            key INTEGER NOT NULL,
            mark INTEGER NOT NULL,
            PRIMARY KEY (drive_key, library_id, mark, key)) WITHOUT ROWID;
        CREATE TABLE local_items (
            drive_key TEXT NOT NULL,
            library_id TEXT NOT NULL,
            key INTEGER NOT NULL,
            is_folder INTEGER NOT NULL,
            disk_id TEXT NOT NULL,
            size INTEGER NOT NULL,
            written INTEGER NOT NULL,
            changed INTEGER NOT NULL,
            contents_id TEXT,
            checksum TEXT,
            PRIMARY KEY (drive_key, library_id, key)) WITHOUT ROWID;
        CREATE TABLE drive_folders (drive_key TEXT PRIMARY KEY, folder TEXT NOT NULL, disk_id TEXT) WITHOUT ROWID;
        CREATE TABLE library_tokens (library_id TEXT PRIMARY KEY, sealed_token BLOB NOT NULL) WITHOUT ROWID;
        """;

    private readonly SqliteFile _file;

    private StateDatabase(SqliteFile file)
    {
        _file = file;
    }

    /// <summary>Opens the file, making it when it is not there. One from another version or that is damaged is replaced.</summary>
    public static StateDatabase Open(string path)
    {
        if (SqliteFile.WasFoundDamaged(path))
        {
            Delete(path);
        }

        try
        {
            return OpenOnce(path);
        }
        catch (SqliteException e) when (SqliteFile.IsDamage(e))
        {
            Delete(path);
            return OpenOnce(path);
        }
    }

    /// <summary>
    /// Whether the file turned out to be damaged while it was used. It works no longer, and the next
    /// <see cref="Open"/> starts afresh.
    /// </summary>
    public bool IsDamaged => _file.IsDamaged;

    /// <inheritdoc cref="SqliteFile.BeforeWrite"/>
    internal Action? BeforeWrite
    {
        get => _file.BeforeWrite;
        set => _file.BeforeWrite = value;
    }

    public void Dispose() => _file.Dispose();

    /// <summary>Opens what is remembered about one library in one drive.</summary>
    public SyncedTree OpenTree(string driveKey, string libraryId) => new(_file, driveKey, libraryId);

    /// <summary>Opens what is remembered about the files of an ordinary folder.</summary>
    internal LocalRecords OpenRecords(string driveKey, string libraryId) => new(_file, driveKey, libraryId);

    public byte[]? Find(string id) => _file.ReadOne("SELECT contents FROM folder_records WHERE id = $id", ("$id", id)) as byte[];

    public void Add(IReadOnlyCollection<KeyValuePair<string, byte[]>> records) => _file.InTransaction(() =>
    {
        foreach ((string id, byte[] contents) in records)
        {
            _file.Execute("INSERT OR IGNORE INTO folder_records (id, contents) VALUES ($id, $contents)", ("$id", id), ("$contents", contents));
        }
    });

    /// <summary>
    /// Drops folder records that no drive shows any more. Follows the kept records down from what each drive shows,
    /// so it never needs the server.
    /// </summary>
    /// <returns>How many were dropped.</returns>
    public int Prune()
    {
        int dropped = 0;

        _file.InTransaction(() =>
        {
            HashSet<string> needed = [];
            Stack<string> unread = new(_file.Read(
                "SELECT root_id FROM mirrors WHERE root_id <> '' UNION SELECT id FROM synced_items WHERE is_folder = 1 AND id <> ''",
                row => row.GetString(0)));

            while (unread.TryPop(out string? id))
            {
                if (!needed.Add(id) || Find(id) is not { } contents)
                {
                    continue;
                }

                foreach (FolderEntry entry in FolderObject.Parse(contents).Entries.Where(entry => entry.IsFolder))
                {
                    unread.Push(entry.Id);
                }
            }

            foreach (string id in _file.Read("SELECT id FROM folder_records", row => row.GetString(0)).Where(id => !needed.Contains(id)))
            {
                _file.Execute("DELETE FROM folder_records WHERE id = $id", ("$id", id));
                dropped++;
            }
        });

        return dropped;
    }

    /// <summary>Lists what a drive showed when the app last ran.</summary>
    public IReadOnlyList<MirrorState> GetMirrors(string driveKey) => _file.Read(
        "SELECT library_id, folder_name, root_id FROM mirrors WHERE drive_key = $drive ORDER BY library_id",
        row => new MirrorState(row.GetString(0), row.GetString(1), row.IsDBNull(2) ? null : row.GetString(2)),
        ("$drive", driveKey));

    /// <summary>Everything by which something is remembered as shown: the keys of drives, and those of synced folders.</summary>
    public IReadOnlyList<string> GetMirrorKeys() => _file.Read("SELECT DISTINCT drive_key FROM mirrors ORDER BY drive_key", row => row.GetString(0));

    /// <summary>Remembers what a drive shows of a library.</summary>
    public void SaveMirror(string driveKey, MirrorState mirror) => _file.Execute(
        """
        INSERT INTO mirrors (drive_key, library_id, folder_name, root_id) VALUES ($drive, $library, $folder, $root)
        ON CONFLICT (drive_key, library_id) DO UPDATE SET folder_name = excluded.folder_name, root_id = excluded.root_id
        """,
        ("$drive", driveKey),
        ("$library", mirror.LibraryId),
        ("$folder", mirror.FolderName),
        ("$root", mirror.RootId));

    /// <summary>Remembers that a library's folder has another name. What is known about its contents stays.</summary>
    public void RenameMirror(string driveKey, string libraryId, string folderName) => _file.Execute(
        "UPDATE mirrors SET folder_name = $folder WHERE drive_key = $drive AND library_id = $library",
        ("$folder", folderName),
        ("$drive", driveKey),
        ("$library", libraryId));

    public void RemoveMirror(string driveKey, string libraryId) => _file.InTransaction(() =>
    {
        _file.Execute("DELETE FROM mirrors WHERE drive_key = $drive AND library_id = $library", ("$drive", driveKey), ("$library", libraryId));
        _file.Execute("DELETE FROM synced_items WHERE drive_key = $drive AND library_id = $library", ("$drive", driveKey), ("$library", libraryId));
        _file.Execute("DELETE FROM item_marks WHERE drive_key = $drive AND library_id = $library", ("$drive", driveKey), ("$library", libraryId));
        _file.Execute("DELETE FROM local_items WHERE drive_key = $drive AND library_id = $library", ("$drive", driveKey), ("$library", libraryId));
    });

    /// <summary>Forgets everything a drive showed, for when its folder is made afresh.</summary>
    public void RemoveMirrors(string driveKey) => _file.InTransaction(() =>
    {
        _file.Execute("DELETE FROM mirrors WHERE drive_key = $drive", ("$drive", driveKey));
        _file.Execute("DELETE FROM synced_items WHERE drive_key = $drive", ("$drive", driveKey));
        _file.Execute("DELETE FROM item_marks WHERE drive_key = $drive", ("$drive", driveKey));
        _file.Execute("DELETE FROM local_items WHERE drive_key = $drive", ("$drive", driveKey));
        _file.Execute("DELETE FROM drive_folders WHERE drive_key = $drive", ("$drive", driveKey));
    });

    /// <summary>
    /// The folder a drive was last shown in. Null when it was taken away since, unless files that were never sent are left
    /// in it.
    /// </summary>
    public string? GetDriveFolder(string driveKey) =>
        _file.ReadOne("SELECT folder FROM drive_folders WHERE drive_key = $drive", ("$drive", driveKey)) as string;

    /// <summary>The folders of all drives, as <see cref="GetDriveFolder"/> has them.</summary>
    public IReadOnlyList<string> GetDriveFolders() => _file.Read("SELECT folder FROM drive_folders ORDER BY folder", row => row.GetString(0));

    /// <summary>
    /// The disk's own number for a drive's folder, by which it is found again if someone renames it. Null when the drive was
    /// taken away and the folder only has files left in it, because then it is the person's to rename.
    /// </summary>
    public string? GetDriveFolderIdentity(string driveKey) =>
        _file.ReadOne("SELECT disk_id FROM drive_folders WHERE drive_key = $drive", ("$drive", driveKey)) as string;

    /// <summary>Remembers the folder a drive is shown in.</summary>
    /// <param name="driveKey">The drive.</param>
    /// <param name="folder">The folder's full path.</param>
    /// <param name="identity">See <see cref="GetDriveFolderIdentity"/>.</param>
    public void SaveDriveFolder(string driveKey, string folder, string? identity = null) => _file.Execute(
        "INSERT OR REPLACE INTO drive_folders (drive_key, folder, disk_id) VALUES ($drive, $folder, $identity)",
        ("$drive", driveKey),
        ("$folder", folder),
        ("$identity", identity));

    /// <summary>Returns a library's token as it was handed in, sealed by the caller, or null.</summary>
    public byte[]? GetSealedToken(string libraryId) =>
        _file.ReadOne("SELECT sealed_token FROM library_tokens WHERE library_id = $library", ("$library", libraryId)) as byte[];

    /// <summary>
    /// Keeps a library's token. It opens the library to whoever holds it, so the caller seals it first, with a key
    /// only this person's Windows account has.
    /// </summary>
    public void SaveSealedToken(string libraryId, byte[] sealedToken) => _file.Execute(
        "INSERT OR REPLACE INTO library_tokens (library_id, sealed_token) VALUES ($library, $token)",
        ("$library", libraryId),
        ("$token", sealedToken));

    private static StateDatabase OpenOnce(string path)
    {
        SqliteFile file = new(path);

        try
        {
            long version = (long)file.ReadOne("PRAGMA user_version")!;

            if (version is not (0 or SchemaVersion))
            {
                file.Dispose();
                Delete(path);
                file = new SqliteFile(path);
                version = 0;
            }

            if (version == 0)
            {
                file.InTransaction(() =>
                {
                    file.Execute(Schema);
                    file.Execute($"PRAGMA user_version = {SchemaVersion}");
                });
            }

            return new StateDatabase(file);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Deletes the file and the two that SQLite keeps beside it.</summary>
    private static void Delete(string path)
    {
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", SqliteFile.DamageMark })
        {
            File.Delete(path + suffix);
        }
    }
}

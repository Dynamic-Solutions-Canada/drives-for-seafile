using System.Text;
using SeafileSync.Local;
using SeafileSync.Objects;

namespace SeafileSync.Tests;

internal static class StateTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("what a drive showed is remembered between runs", Harness.Sync(Remembers)),
        ("folder records no drive needs are dropped, the others kept", Harness.Sync(Prunes)),
        ("a damaged state file is replaced", Harness.Sync(ReplacesDamaged)),
        ("a state file that turns out to be damaged while it is used is replaced at the next start", Harness.Sync(ReplacesFoundDamaged)),
        ("a drive's folder is remembered until the drive is taken away", Harness.Sync(RemembersDriveFolder)),
        ("a state file from another version is replaced", Harness.Sync(ReplacesOtherVersion)),
    ];

    private static void Remembers() => InTemporaryFolder(path =>
    {
        using (StateDatabase first = StateDatabase.Open(path))
        {
            first.SaveMirror("main", new MirrorState("b", "Photos", null));
            first.SaveMirror("main", new MirrorState("b", "Photos", "root 2"));
            first.SaveMirror("main", new MirrorState("a", "Documents", "root 1"));
            first.SaveMirror("group-2", new MirrorState("a", "Documents", "root 3"));
            first.SaveMirror("main", new MirrorState("c", "Gone", "root 4"));
            first.RemoveMirror("main", "c");
            first.SaveSealedToken("a", [1, 2, 3]);
            SyncedTree tree = first.OpenTree("main", "a");
            tree.Save(new SyncedItem(1, SyncedTree.Top, Folder("Trips")));
            tree.Save(new SyncedItem(2, 1, Folder("Italy")));
            tree.Save(new SyncedItem(3, 2, Trees.File("map.pdf")));
            tree.Save(new SyncedItem(4, SyncedTree.Top, Folder("Taxes")));
            first.OpenTree("group-2", "a").Save(new SyncedItem(5, SyncedTree.Top, Folder("Elsewhere")));
        }

        using StateDatabase second = StateDatabase.Open(path);
        Harness.Same([new MirrorState("a", "Documents", "root 1"), new MirrorState("b", "Photos", "root 2")], second.GetMirrors("main"), "the main drive");
        Harness.Same<byte>([1, 2, 3], second.GetSealedToken("a")!, "token");
        SyncedTree remembered = second.OpenTree("main", "a");
        Harness.Same(["Taxes", "Trips"], remembered.ChildrenOf(SyncedTree.Top).Select(item => item.Name), "what both sides had");
        Harness.Equal(Trees.File("map.pdf"), remembered.Find(3)!.Entry, "a file two folders down");
        remembered.MarkIncomplete(2);
        Harness.Same(["", "", "", "taxes"], new[] { remembered.RootId!, remembered.FolderIdOf(1)!, remembered.FolderIdOf(2)!, remembered.FolderIdOf(4)! }, "folders once something in one differs");
        remembered.Remove(1);
        Harness.Check(remembered.Find(3) is null && remembered.Find(4) is not null, "only what was in the folder to be struck off with it");
        Harness.Check(second.GetSealedToken("b") is null, "no token for the other library");
        second.RemoveMirrors("main");
        Harness.Equal(0, second.GetMirrors("main").Count, "after the drive is made afresh");
        Harness.Equal(1, second.GetMirrors("group-2").Count, "in the other drive");
        Harness.Equal(0, remembered.ChildrenOf(SyncedTree.Top).Count, "what both sides had, after the drive is made afresh");
        Harness.Equal(1, second.OpenTree("group-2", "a").ChildrenOf(SyncedTree.Top).Count, "the same in the other drive");
    });

    private static FolderEntry Folder(string name) => new(name, name.ToLowerInvariant(), true, 0, 1, string.Empty);

    private static void Prunes() => InTemporaryFolder(path =>
    {
        (string inner, byte[] innerRecord) = Record("""{"dirents": [], "type": 3, "version": 1}""");
        (string root, byte[] rootRecord) = Record($$"""{"dirents": [{"id": "{{inner}}", "mode": 16384, "mtime": 1, "name": "Inner"}, {"id": "{{new string('a', 40)}}", "mode": 16384, "mtime": 1, "name": "Never opened"}], "type": 3, "version": 1}""");
        (string old, byte[] oldRecord) = Record("""{"dirents": [], "type": 3, "version": 1, "x": 1}""");

        using StateDatabase database = StateDatabase.Open(path);
        database.Add(new Dictionary<string, byte[]> { [inner] = innerRecord, [root] = rootRecord, [old] = oldRecord });
        database.SaveMirror("main", new MirrorState("a", "Documents", root));
        Harness.Equal(1, database.Prune(), "records dropped");
        Harness.Check(database.Find(root) is not null && database.Find(inner) is not null, "the needed records to be there");
        Harness.Check(database.Find(old) is null, "the old record to be gone");
    });

    private static void ReplacesDamaged() => InTemporaryFolder(path =>
    {
        File.WriteAllText(path, string.Concat(Enumerable.Repeat("this is not a database ", 500)));
        using StateDatabase database = StateDatabase.Open(path);
        Harness.Equal(0, database.GetMirrors("main").Count, "remembered folders");
    });

    private static void ReplacesFoundDamaged() => InTemporaryFolder(path =>
    {
        using (StateDatabase first = StateDatabase.Open(path))
        {
            first.SaveMirror("main", new MirrorState("a", "Documents", "root 1"));
            SyncedTree tree = first.OpenTree("main", "a");

            for (int key = 1; key <= 2000; key++)
            {
                tree.Save(new SyncedItem(key, SyncedTree.Top, Trees.File($"file {key}.txt")));
            }
        }

        // The first page stays whole, so that opening it notices nothing.
        byte[] contents = File.ReadAllBytes(path);
        contents.AsSpan(8192).Fill(0xEE);
        File.WriteAllBytes(path, contents);

        using (StateDatabase second = StateDatabase.Open(path))
        {
            Harness.Check(!second.IsDamaged, "nothing to be noticed at first");
            bool isRefused = false;

            try
            {
                _ = second.OpenTree("main", "a").ChildrenOf(SyncedTree.Top).Count;
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                isRefused = true;
            }

            Harness.Check(isRefused && second.IsDamaged, "the damage to be noticed");
        }

        using (StateDatabase third = StateDatabase.Open(path))
        {
            Harness.Equal(0, third.GetMirrors("main").Count, "remembered folders");
            third.SaveMirror("main", new MirrorState("a", "Documents", "root 2"));
        }

        using StateDatabase fourth = StateDatabase.Open(path);
        Harness.Equal(1, fourth.GetMirrors("main").Count, "remembered folders after another start");
    });

    private static void RemembersDriveFolder() => InTemporaryFolder(path =>
    {
        using (StateDatabase first = StateDatabase.Open(path))
        {
            first.SaveDriveFolder("main", "/drives/Seafile");
            first.SaveDriveFolder("main", "/drives/Seafile 2");
        }

        using StateDatabase second = StateDatabase.Open(path);
        Harness.Equal("/drives/Seafile 2", second.GetDriveFolder("main"), "the folder after a start");
        second.RemoveMirrors("main");
        Harness.Equal(null, second.GetDriveFolder("main"), "the folder once the drive is taken away");
    });

    private static void ReplacesOtherVersion() => InTemporaryFolder(path =>
    {
        using (Microsoft.Data.Sqlite.SqliteConnection connection = new($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE mirrors (something TEXT); PRAGMA user_version = 99";
            command.ExecuteNonQuery();
        }

        using StateDatabase database = StateDatabase.Open(path);
        Harness.Equal(0, database.GetMirrors("main").Count, "remembered folders");
    });

    private static (string Id, byte[] Contents) Record(string json)
    {
        byte[] contents = Encoding.UTF8.GetBytes(json);
        return (ObjectId.For(contents), contents);
    }

    private static void InTemporaryFolder(Action<string> body)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("seafile-sync-state-");

        try
        {
            body(Path.Combine(folder.FullName, "state.db"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

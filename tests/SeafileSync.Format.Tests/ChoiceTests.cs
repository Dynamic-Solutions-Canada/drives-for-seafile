using Microsoft.Data.Sqlite;
using SeafileSync.Folders;
using SeafileSync.Local;

namespace SeafileSync.Tests;

/// <summary>Which folders of a computer can be synced.</summary>
internal static class ChoiceTests
{
    private const string Profile = @"C:\Users\Me";

    public static readonly (string, Func<Task>)[] All =
    [
        ("folders of a person's own can be synced, and those of Windows cannot", Harness.Sync(RefusesUnfitFolders)),
        ("folders that other programs sync are recognised by what is in them", Harness.Sync(RecognisesOtherPrograms)),
        ("the folders that the official program syncs are found", Harness.Sync(FindsOfficialFolders)),
        ("what is remembered of folders and of drives can be told apart", Harness.Sync(TellsFoldersFromDrives)),
    ];

    private static void RefusesUnfitFolders()
    {
        FolderChoice choice = new()
        {
            Synced = [Profile + @"\Documents", @"D:\Work\Plans"],
            Drives = [Profile + @"\Seafile Drives\Seafile"],
            OfficialProgram = ["C:/Users/Me/Seafile/Family"],
            Forbidden = [@"C:\Windows", Profile + @"\AppData"],
            TooWide = [Profile],
        };

        foreach ((string folder, FolderProblem expected) in new[]
        {
            (Profile + @"\Pictures", FolderProblem.None),
            (Profile + @"\Documents 2", FolderProblem.None),
            (@"D:\Anything\at all", FolderProblem.None),
            (Profile + @"\Seafile", FolderProblem.InOfficialProgram),
            (Profile + @"\Seafile\Family\Deep", FolderProblem.InOfficialProgram),
            (Profile + @"\Seafile\Other", FolderProblem.None),
            (Profile + @"\Documents", FolderProblem.AlreadySynced),
            (ProfileInCapitals(@"\DOCUMENTS\letters\"), FolderProblem.AlreadySynced),
            (@"D:\Work", FolderProblem.AlreadySynced),
            (Profile + @"\Seafile Drives", FolderProblem.HoldsDrives),
            (Profile + @"\Seafile Drives\Seafile\Family", FolderProblem.InCloud),
            (Profile, FolderProblem.NotPersonal),
            (@"C:\Users", FolderProblem.NotPersonal),
            (@"C:\Windows\Temp", FolderProblem.NotPersonal),
            (Profile + @"\AppData\Roaming\Some program", FolderProblem.NotPersonal),
            (@"D:\", FolderProblem.NotPersonal),
            ("D:", FolderProblem.NotPersonal),
        })
        {
            Harness.Equal(expected, choice.FindProblem(folder), folder);
        }

        static string ProfileInCapitals(string rest) => Profile.ToUpperInvariant() + rest;
    }

    private static void RecognisesOtherPrograms()
    {
        foreach ((string? expected, string[] names) in new (string?, string[])[]
        {
            ("Syncthing", ["a.txt", ".stfolder"]),
            ("Nextcloud/ownCloud", [".sync_1a2b3c4d5e6f.db", "a.txt"]),
            ("Nextcloud/ownCloud", ["._sync_1a2b3c4d5e6f.db-wal"]),
            ("Dropbox", ["desktop.ini", ".dropbox.cache"]),
            ("Dropbox", [".DROPBOX"]),
            (null, ["Dropbox", "stfolder", ".git", ".sync", "sync_1.db", ".stignore notes.txt"]),
            (null, []),
        })
        {
            Harness.Equal(expected, OtherSyncProgram.Find(names), $"the program that syncs a folder with {string.Join(", ", names)}");
        }

        string[] own = [".stfolder", ".stversions", ".dropbox", ".sync_1a2b.db-shm", ".nextcloudsync.log", ".syncthing.Plan.docx.tmp", "~syncthing~Plan.docx.tmp", ".Plan.docx.~1a2B3c"];
        string[] others = ["Plan.docx", ".gitignore", ".sync", "Dropbox.txt", ".Plan.~old", "Plan.~1a2b", ".~1a", ".syncthing.txt", "syncthing.tmp"];
        Harness.Same(own, own.Concat(others).Where(OtherSyncProgram.IsItsOwn), "what is kept from the server");
    }

    private static void FindsOfficialFolders()
    {
        DirectoryInfo profile = Directory.CreateTempSubdirectory("seafile-sync-profile-");

        try
        {
            Harness.Same([], OfficialProgram.FindFolders(profile.FullName), "folders without that program");
            string data = profile.CreateSubdirectory("Seafile/seafile-data").FullName;
            profile.CreateSubdirectory("ccnet");
            File.WriteAllText(Path.Combine(profile.FullName, "ccnet", "seafile.ini"), data + "\n");
            Harness.Same([], OfficialProgram.FindFolders(profile.FullName), "folders without a list");

            using (SqliteConnection list = new($"Data Source={Path.Combine(data, "repo.db")};Pooling=False"))
            {
                list.Open();
                using SqliteCommand command = list.CreateCommand();
                command.CommandText = """
                    CREATE TABLE RepoProperty (repo_id TEXT, key TEXT, value TEXT);
                    INSERT INTO RepoProperty VALUES ('1', 'worktree', 'C:/Users/Me/Seafile/Family'), ('1', 'token', 'x'), ('2', 'worktree', 'D:/Work'), ('3', 'worktree', NULL);
                    """;
                command.ExecuteNonQuery();
            }

            Harness.Same(["C:/Users/Me/Seafile/Family", "D:/Work"], OfficialProgram.FindFolders(profile.FullName), "its folders");
            File.WriteAllText(Path.Combine(data, "repo.db"), "not a database, and long enough to be looked at");
            Harness.Same([], OfficialProgram.FindFolders(profile.FullName), "folders from a list nobody can read");
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }

    private static void TellsFoldersFromDrives()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory("seafile-sync-state-");

        try
        {
            using StateDatabase state = StateDatabase.Open(Path.Combine(folder.FullName, "state.db"));
            FolderPair pair = new("1", Profile + @"\Documents", "id", "library", string.Empty);
            state.SaveMirror(pair.StateKey, new MirrorState("library", "Documents", null));
            state.SaveMirror("group-1", new MirrorState("library", "Family", null));
            Harness.Same([pair.StateKey], state.GetMirrorKeys().Where(FolderPair.IsKey), "the keys of folders");
            state.RemoveMirrors(pair.StateKey);
            Harness.Same(["group-1"], state.GetMirrorKeys(), "what is left once a folder is not synced any more");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

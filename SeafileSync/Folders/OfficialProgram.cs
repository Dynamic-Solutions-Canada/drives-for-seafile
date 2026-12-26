using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace SeafileSync.Folders;

/// <summary>
/// Finds the folders that the official Seafile program syncs on this computer. Two programs that sync the same folder would
/// undo each other's changes. Its files are only ever read.
/// </summary>
public static class OfficialProgram
{
    /// <summary>Lists the folders, as that program wrote them down.</summary>
    /// <param name="profile">The person's own folder.</param>
    /// <returns>Nothing when the program is not there, or when its list cannot be read.</returns>
    public static IReadOnlyList<string> FindFolders(string profile)
    {
        try
        {
            string pointer = Path.Combine(profile, "ccnet", "seafile.ini");

            if (!File.Exists(pointer))
            {
                return [];
            }

            string list = Path.Combine(File.ReadAllText(pointer).Trim(), "repo.db");
            return File.Exists(list) ? Read(list) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DbException or ArgumentException)
        {
            return [];
        }
    }

    private static List<string> Read(string path)
    {
        SqliteConnectionStringBuilder address = new() { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using SqliteConnection list = new(address.ToString());
        list.Open();
        using SqliteCommand question = list.CreateCommand();
        question.CommandText = "SELECT value FROM RepoProperty WHERE key = 'worktree'";
        using SqliteDataReader answer = question.ExecuteReader();
        List<string> folders = [];

        while (answer.Read())
        {
            if (!answer.IsDBNull(0) && answer.GetString(0) is { Length: > 0 } folder)
            {
                folders.Add(folder);
            }
        }

        return folders;
    }
}

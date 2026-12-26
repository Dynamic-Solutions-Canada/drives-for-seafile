namespace SeafileSync.Folders;

/// <summary>
/// Recognises folders that another program syncs, and what such a program keeps in them for itself. Two programs can sync
/// the same folder, but each takes the other's changes for the person's, so the person is warned.
/// </summary>
/// <remarks>
/// Programs that show their files the way this app's drives do, such as OneDrive, are found in another way, and their folders
/// cannot be chosen at all.
/// </remarks>
public static class OtherSyncProgram
{
    private const string Syncthing = "Syncthing";
    private const string Nextcloud = "Nextcloud/ownCloud";
    private const string Dropbox = "Dropbox";

    /// <summary>What Nextcloud and ownCloud call the list of what they synced, before a part that differs for each folder.</summary>
    private static readonly string[] NextcloudListStarts = [".sync_", "._sync_"];

    /// <summary>
    /// What those programs keep for themselves, whole names. None of it means anything on another computer, and some of it
    /// would do harm there.
    /// </summary>
    private static readonly HashSet<string> OwnNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".stfolder",
        ".stversions",
        ".stignore",
        ".dropbox",
        ".dropbox.cache",
        ".dropbox.attr",
        ".nextcloudsync.log",
        ".owncloudsync.log",
    };

    /// <summary>What Syncthing calls a file until all of it arrived.</summary>
    private static readonly string[] SyncthingDownloadStarts = [".syncthing.", "~syncthing~"];

    /// <summary>Which program syncs a folder, by the names of what is directly in it.</summary>
    /// <returns>The program's own name, or null when there is no sign of any.</returns>
    public static string? Find(IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            if (name.Equals(".stfolder", StringComparison.OrdinalIgnoreCase))
            {
                return Syncthing;
            }

            if (IsNextcloudList(name))
            {
                return Nextcloud;
            }

            if (name.Equals(".dropbox", StringComparison.OrdinalIgnoreCase) || name.Equals(".dropbox.cache", StringComparison.OrdinalIgnoreCase))
            {
                return Dropbox;
            }
        }

        return null;
    }

    /// <summary>Whether a file or folder is one that such a program keeps for itself, so that it is never sent.</summary>
    public static bool IsItsOwn(string name) => OwnNames.Contains(name) || IsNextcloudList(name) || IsUnfinished(name);

    private static bool IsNextcloudList(string name) =>
        Array.Exists(NextcloudListStarts, start => name.StartsWith(start, StringComparison.OrdinalIgnoreCase)) && name.Contains(".db", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file is still arriving: ".syncthing.Plan.docx.tmp", or ".Plan.docx.~1a2b3c" with Nextcloud.</summary>
    private static bool IsUnfinished(string name)
    {
        if (Array.Exists(SyncthingDownloadStarts, start => name.StartsWith(start, StringComparison.OrdinalIgnoreCase)) && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        int mark = name.LastIndexOf(".~", StringComparison.Ordinal);
        return mark > 0 && name[0] == '.' && name.Length > mark + 2 && name.AsSpan(mark + 2).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
    }
}

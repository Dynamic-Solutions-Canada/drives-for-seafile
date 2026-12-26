namespace SeafileSync.Folders;

/// <summary>Decides by where a folder is whether it can be synced. The full paths are all as Windows writes them.</summary>
public sealed record FolderChoice
{
    /// <summary>The folders that are synced already, whichever account that is for.</summary>
    public IReadOnlyList<string> Synced { get; init; } = [];

    /// <summary>The folders behind this app's drives.</summary>
    public IReadOnlyList<string> Drives { get; init; } = [];

    /// <summary>The folders that the official program syncs.</summary>
    public IReadOnlyList<string> OfficialProgram { get; init; } = [];

    /// <summary>Folders that belong to Windows or to programs. Neither they nor anything in them can be synced.</summary>
    public IReadOnlyList<string> Forbidden { get; init; } = [];

    /// <summary>Folders that hold too much to be synced, such as everything a person has. Those in them can be.</summary>
    public IReadOnlyList<string> TooWide { get; init; } = [];

    /// <summary>Finds out what is wrong with a folder's place.</summary>
    /// <param name="folder">The folder.</param>
    public FolderProblem FindProblem(string folder)
    {
        if (IsWholeDisk(folder)
            || Forbidden.Any(other => IsIn(folder, other) || IsIn(other, folder))
            || TooWide.Any(other => IsIn(other, folder)))
        {
            return FolderProblem.NotPersonal;
        }

        if (Synced.Any(other => Overlap(folder, other)))
        {
            return FolderProblem.AlreadySynced;
        }

        if (Drives.Any(drive => IsIn(folder, drive)))
        {
            return FolderProblem.InCloud;
        }

        if (Drives.Any(drive => IsIn(drive, folder)))
        {
            return FolderProblem.HoldsDrives;
        }

        return OfficialProgram.Any(other => Overlap(folder, other)) ? FolderProblem.InOfficialProgram : FolderProblem.None;
    }

    /// <summary>Whether a folder is another one or is somewhere in it.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="other">The one that may be around it.</param>
    public static bool IsIn(string folder, string other)
    {
        (string inner, string outer) = (Normalize(folder), Normalize(other));
        return outer.Length > 0 && (inner + "\\").StartsWith(outer + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Overlap(string one, string other) => IsIn(one, other) || IsIn(other, one);

    private static bool IsWholeDisk(string folder) => Normalize(folder) is { Length: <= 2 };

    /// <summary>The same path in one way of writing it. The official program writes slashes the other way.</summary>
    private static string Normalize(string path) => path.Replace('/', '\\').TrimEnd('\\');
}

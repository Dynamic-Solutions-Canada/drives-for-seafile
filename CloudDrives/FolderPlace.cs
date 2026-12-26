using System.ComponentModel;
using SeafileSync.Folders;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>A folder that the person chose for syncing.</summary>
/// <param name="Problem">Why it cannot be synced, or none.</param>
/// <param name="Folder">Its full path, without links or drive letters that stand for another folder.</param>
/// <param name="Identity">What tells it from any folder that takes its place later. Empty when there is a problem.</param>
public sealed record ChosenFolder(FolderProblem Problem, string Folder, string Identity)
{
    /// <summary>Which of the person's usual folders it is, or null. See <see cref="UsualFolders"/>.</summary>
    public string? UsualFolder { get; init; }

    /// <summary>
    /// The name of another program that syncs the folder, one around it or one directly in it, or null. It can be synced all
    /// the same, once the person knows.
    /// </summary>
    public string? OtherProgram { get; init; }
}

/// <summary>Finds out whether a folder of this computer can be synced.</summary>
public static class FolderPlace
{
    /// <summary>Looks at a folder.</summary>
    /// <param name="folder">The folder that the person chose.</param>
    /// <param name="synced">The folders that are synced already, for every account.</param>
    /// <param name="drives">The folders behind this app's drives, and the ones that new drives are made in.</param>
    public static ChosenFolder Look(string folder, IReadOnlyList<string> synced, IReadOnlyList<string> drives)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            return new ChosenFolder(FolderProblem.Missing, folder, string.Empty);
        }

        try
        {
            string real = WindowsDisk.RealPath(folder) ?? folder;
            FolderProblem problem = FindProblem(real, synced, drives);
            string? identity = problem == FolderProblem.None ? new WindowsDisk().IdentityOf(real) : null;
            return problem == FolderProblem.None && identity is null
                ? new ChosenFolder(FolderProblem.Missing, real, string.Empty)
                : new ChosenFolder(problem, real, identity ?? string.Empty)
                {
                    UsualFolder = UsualFolders.NameOf(real),
                    OtherProgram = problem == FolderProblem.None ? FindOtherProgram(real) : null,
                };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return new ChosenFolder(FolderProblem.NotAllowed, folder, string.Empty);
        }
    }

    private static FolderProblem FindProblem(string folder, IReadOnlyList<string> synced, IReadOnlyList<string> drives)
    {
        if (folder.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return FolderProblem.NotFixed;
        }

        DiskKind disk = DiskKind.Of(folder);

        if (!disk.IsFixed)
        {
            return FolderProblem.NotFixed;
        }

        if (!disk.IsNtfs)
        {
            return FolderProblem.WrongFormat;
        }

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        FolderChoice choice = new()
        {
            Synced = synced,
            Drives = [.. drives.Select(drive => WindowsDisk.RealPath(drive) ?? drive)],
            OfficialProgram = OfficialProgram.FindFolders(profile),
            Forbidden = [.. ForbiddenFolders(profile)],
            TooWide = [profile],
        };
        FolderProblem problem = choice.FindProblem(folder);

        if (problem != FolderProblem.None)
        {
            return problem;
        }

        return SyncRoots.IsInDrive(folder) ? FolderProblem.InCloud : MayMakeFiles(folder) ? FolderProblem.None : FolderProblem.NotAllowed;
    }

    /// <summary>Which other program syncs a folder, one around it, or one directly in it. Deeper ones take too long to look for.</summary>
    private static string? FindOtherProgram(string folder)
    {
        for (string? around = folder; around is not null; around = Path.GetDirectoryName(around))
        {
            if (OtherSyncProgram.Find(HiddenNames(around)) is { } program)
            {
                return program;
            }
        }

        EnumerationOptions onlyReal = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        return Directory.EnumerateDirectories(folder, "*", onlyReal)
            .Select(inside => OtherSyncProgram.Find(HiddenNames(inside)))
            .FirstOrDefault(program => program is not null);
    }

    /// <summary>The names in a folder that begin with a full stop, as all do by which such programs are recognised.</summary>
    private static IEnumerable<string> HiddenNames(string folder)
    {
        EnumerationOptions all = new() { AttributesToSkip = 0, IgnoreInaccessible = true, MatchType = MatchType.Simple };
        return Directory.EnumerateFileSystemEntries(folder, ".*", all).Select(path => Path.GetFileName(path));
    }

    /// <summary>The folders of Windows, of programs, and of what programs keep for the person.</summary>
    private static IEnumerable<string> ForbiddenFolders(string profile) =>
        new[]
        {
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
        }
        .Select(Environment.GetFolderPath)
        .Append(Path.Combine(profile, "AppData"))
        .Where(folder => folder.Length > 0);

    /// <summary>Whether this person may make files in a folder. Trying is the only certain way to know.</summary>
    private static bool MayMakeFiles(string folder)
    {
        string attempt = Path.Combine(folder, DownloadNames.Create());

        try
        {
            using FileStream file = new(attempt, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

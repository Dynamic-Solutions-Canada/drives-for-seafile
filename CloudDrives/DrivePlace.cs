using System.ComponentModel;
using SeafileSync.Folders;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>Why drives cannot be kept in a folder that the person chose.</summary>
public enum PlaceProblem
{
    None,

    /// <summary>There is no such folder, or its disk is not connected.</summary>
    Missing,

    /// <summary>It is on a network drive or on a disk that is meant to be unplugged, which would take the drives away.</summary>
    NotFixed,

    /// <summary>Its disk is formatted in a way that cannot hold files that are only online. Windows needs NTFS for that.</summary>
    WrongFormat,

    /// <summary>It belongs to OneDrive or a program like it, which would send the drives to its own server.</summary>
    InOtherCloud,

    /// <summary>It is synced with the server itself, so everything in the drives would be sent there once more.</summary>
    InSyncedFolder,

    /// <summary>This person may not make folders in it.</summary>
    NotAllowed,
}

/// <summary>What keeps a drive from being shown.</summary>
public enum DriveObstacleKind
{
    /// <summary>Something is in its folder that this app knows nothing about, most likely from an earlier installation.</summary>
    InTheWay,

    /// <summary>The disk it is on is not connected.</summary>
    DiskMissing,

    /// <summary>Someone renamed or moved its folder while the app was closed, and it cannot be put back now.</summary>
    Moved,

    /// <summary>Windows did not take it, also not after several attempts. That is tried again every few minutes.</summary>
    Refused,
}

/// <summary>Why a drive that is turned on is not shown.</summary>
/// <param name="Folder">The folder this is about.</param>
/// <param name="Kind">What is in the way.</param>
public sealed record DriveObstacle(string Folder, DriveObstacleKind Kind);

/// <summary>Thrown when a drive cannot be shown before the person did something about it.</summary>
internal sealed class DriveObstacleException(DriveObstacle obstacle, Exception? inner = null) : IOException($"A drive is not shown: {obstacle.Kind}", inner)
{
    public DriveObstacle Obstacle => obstacle;
}

/// <summary>Decides where the folders behind the drives are.</summary>
public static class DrivePlace
{
    /// <summary>Finds out whether drives can be kept in a folder.</summary>
    /// <param name="folder">The folder that the person chose.</param>
    /// <param name="synced">The folders of this computer that are synced, for every account.</param>
    public static PlaceProblem FindProblem(string folder, IReadOnlyList<string> synced)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            return PlaceProblem.Missing;
        }

        if (folder.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return PlaceProblem.NotFixed;
        }

        try
        {
            DiskKind disk = DiskKind.Of(folder);

            if (!disk.IsFixed)
            {
                return PlaceProblem.NotFixed;
            }

            if (!disk.IsNtfs)
            {
                return PlaceProblem.WrongFormat;
            }

            string real = WindowsDisk.RealPath(folder) ?? folder;

            if (synced.Any(other => FolderChoice.IsIn(real, other)))
            {
                return PlaceProblem.InSyncedFolder;
            }

            if (SyncRoots.IsInDrive(folder))
            {
                return PlaceProblem.InOtherCloud;
            }

            // Trying is the only certain way to know.
            string attempt = Path.Combine(folder, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(attempt);
            Directory.Delete(attempt);
            return PlaceProblem.None;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return PlaceProblem.NotAllowed;
        }
    }

    /// <summary>
    /// Finds the folder for a drive that Windows does not know at the moment. A drive that was here before gets its old
    /// folder back. Any other gets a new one, and never one with something in it: that may hold changes that never reached
    /// the server, or deletions that would then be undone.
    /// </summary>
    /// <param name="options">The drive.</param>
    /// <param name="last">Where it was before, or null.</param>
    /// <param name="state">What is remembered about the account.</param>
    /// <exception cref="DriveObstacleException">The person has to do something about it first.</exception>
    internal static string FolderFor(DriveOptions options, string? last, StateDatabase state)
    {
        foreach (string place in new[] { last, options.ParentFolder }.OfType<string>())
        {
            if (!Directory.Exists(Path.GetPathRoot(place)))
            {
                // Going on elsewhere would leave two folders for one drive once the disk is back.
                throw new DriveObstacleException(new DriveObstacle(place, DriveObstacleKind.DiskMissing));
            }
        }

        if (last is not null && Directory.Exists(last))
        {
            return last;
        }

        HashSet<string> known = new([.. SyncRoots.GetAll().Select(root => root.Folder), .. state.GetDriveFolders()], StringComparer.OrdinalIgnoreCase);
        string name = LocalNames.ToFolderName(options.Label);

        for (int number = 1; ; number++)
        {
            string folder = Path.Combine(options.ParentFolder, number == 1 ? name : $"{name} ({number})");

            if (IsFree(folder))
            {
                return folder;
            }

            if (!known.Contains(folder))
            {
                throw new DriveObstacleException(new DriveObstacle(folder, DriveObstacleKind.InTheWay));
            }
        }
    }

    /// <summary>Whether a folder can be used, because it is not there or has nothing in it.</summary>
    internal static bool IsFree(string folder) =>
        !File.Exists(folder) && (!Directory.Exists(folder) || ListedItem.In(folder).Count == 0);
}

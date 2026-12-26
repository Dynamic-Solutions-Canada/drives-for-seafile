using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NLog;
using SeafileSync.Folders;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace CloudDrives;

/// <summary>
/// Finds a drive's folder that someone renamed or moved while the app was closed. Windows shows a drive only at the place where
/// it was registered. In a folder with another name, online files do not open, and what was not sent would stay there unnoticed.
/// </summary>
internal static class LostFolder
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>What a drive's folder is found again by. Only to be asked for once the drive is connected.</summary>
    /// <remarks>Opening the folder of a drive that was just registered keeps Windows from connecting it.</remarks>
    /// <param name="folder">The drive's folder.</param>
    /// <returns>The number of the disk and that of the folder, with "-" between them, or null when the folder is not there.</returns>
    public static string? IdentityOf(string folder)
    {
        using SafeFileHandle? handle = FileHandles.Open(folder, FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES, FileHandles.ShareAll);
        return handle is null ? null : WindowsDisk.IdentityOf(handle);
    }

    /// <summary>
    /// Gives a drive's folder its old place back, also when there is an empty folder by now. Does nothing when it is there, when
    /// it is nowhere on the disk any more, or when it was deleted.
    /// </summary>
    /// <param name="folder">Where it was.</param>
    /// <param name="identity">What <see cref="IdentityOf"/> said about it then. Null when that is not known.</param>
    /// <returns>Whether it was put back.</returns>
    /// <exception cref="DriveObstacleException">It was found and cannot be put back now.</exception>
    public static bool BringBack(string folder, string? identity)
    {
        if (identity is null || IsInPlace(folder, identity) || Find(folder, identity) is not { } place)
        {
            return false;
        }

        try
        {
            if (Directory.Exists(folder))
            {
                // Fails when there is something in it, which is then for the person to look at.
                Directory.Delete(folder);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            Directory.Move(place, folder);
            Logger.Info("A drive's folder had another name or place, and got its own back");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new DriveObstacleException(new DriveObstacle(place, DriveObstacleKind.Moved), e);
        }
    }

    /// <summary>
    /// Whether the drive's own folder is where it was. Asks the folder around it, because the drive's must not be opened now,
    /// see <see cref="IdentityOf"/>.
    /// </summary>
    private static bool IsInPlace(string folder, string identity)
    {
        if (!Directory.Exists(folder))
        {
            return false;
        }

        try
        {
            string name = Path.GetFileName(folder);
            DiskItem? there = new WindowsDisk().List(Path.GetDirectoryName(folder)!).FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            return there is null || identity.EndsWith("-" + there.Id, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing says that it is another one.
            return true;
        }
    }

    /// <summary>Where a folder is now.</summary>
    /// <param name="folder">Where it was, on the same disk.</param>
    /// <param name="identity">What it is found by.</param>
    /// <returns>Its full path, or null when it is not there or in the recycle bin.</returns>
    private static unsafe string? Find(string folder, string identity)
    {
        using SafeFileHandle? disk = OpenNearest(folder);

        if (disk is null)
        {
            return null;
        }

        FILE_ID_DESCRIPTOR wanted = new() { dwSize = (uint)sizeof(FILE_ID_DESCRIPTOR), Type = FILE_ID_TYPE.ExtendedFileIdType };
        byte[] id = Convert.FromHexString(identity[(identity.IndexOf('-', StringComparison.Ordinal) + 1)..]);
        MemoryMarshal.Write(new Span<byte>(&wanted.Anonymous, sizeof(FILE_ID_128)), MemoryMarshal.Read<FILE_ID_128>(id));

        using SafeFileHandle found = PInvoke.OpenFileById(
            disk,
            wanted,
            (uint)FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES,
            FileHandles.ShareAll,
            null,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT);

        string? place = found.IsInvalid ? null : WindowsDisk.RealPath(found);

        // The number alone could belong to something on another disk that now has the old one's letter.
        return place is not null && !IsInRecycleBin(place) && WindowsDisk.IdentityOf(found) == identity ? place : null;
    }

    /// <summary>Opens the folder around a place, or the next one further out that is there. That tells Windows which disk is meant.</summary>
    private static SafeFileHandle? OpenNearest(string folder)
    {
        for (string? around = Path.GetDirectoryName(folder); around is not null; around = Path.GetDirectoryName(around))
        {
            if (FileHandles.Open(around, FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES, FileHandles.ShareAll) is { } handle)
            {
                return handle;
            }
        }

        return null;
    }

    private static bool IsInRecycleBin(string place) =>
        place.Contains(@"\$Recycle.Bin\", StringComparison.OrdinalIgnoreCase);
}

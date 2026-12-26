using SeafileSync.Folders;

namespace CloudDrives;

/// <summary>Thrown when a download is refused because the disk would be almost full.</summary>
internal sealed class DiskRoomException() : IOException("There is too little space left on the disk to download this.");

/// <summary>
/// Keeps downloads from filling the disk to the last byte. When nothing at all is left, Windows marks every online file that
/// is opened then as having no space. It goes on refusing that file after there is room again, and nothing this app can do
/// ends that. With a little left, a refused file opens again as soon as there is room.
/// </summary>
/// <param name="folder">Any folder on the disk.</param>
internal sealed class DiskRoom(string folder)
{
    /// <summary>How much downloads leave free, the same as in synced folders.</summary>
    private const long Kept = FileDownloads.RoomKept;

    /// <summary>How much is downloaded before the disk is asked again. Other programs use it too.</summary>
    private const long AskEvery = 8 * 1024 * 1024;

    private readonly DriveInfo _disk = new(Path.GetPathRoot(folder)!);
    private volatile bool _hasRefused;

    /// <summary>Whether a download was refused and there is still no room. Ends by itself.</summary>
    public bool IsShort
    {
        get
        {
            if (_hasRefused && _disk.AvailableFreeSpace > Kept)
            {
                _hasRefused = false;
            }

            return _hasRefused;
        }
    }

    /// <summary>Refuses a download that does not fit.</summary>
    /// <param name="length">How much of it is still to come.</param>
    /// <exception cref="DiskRoomException">It does not fit.</exception>
    public void Require(long length)
    {
        if (_disk.AvailableFreeSpace - length < Kept)
        {
            _hasRefused = true;
            throw new DiskRoomException();
        }
    }

    /// <summary>Does the same while a download goes on, now and then.</summary>
    /// <param name="before">How far it was.</param>
    /// <param name="after">How far it gets with the next piece.</param>
    /// <param name="end">Where it ends.</param>
    public void RequireNowAndThen(long before, long after, long end)
    {
        if (before / AskEvery != after / AskEvery)
        {
            Require(end - before);
        }
    }
}

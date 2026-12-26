using System.Runtime.InteropServices;
using Windows.Win32;

namespace CloudDrives;

/// <summary>What kind of disk a folder is on. That can be another one than its drive letter says, because a disk can be shown as a folder.</summary>
/// <param name="IsFixed">Whether it stays in the computer.</param>
/// <param name="IsNtfs">Whether it is formatted with NTFS.</param>
internal sealed record DiskKind(bool IsFixed, bool IsNtfs)
{
    /// <summary>What Windows calls a disk that stays in the computer.</summary>
    private const uint Fixed = 3;

    /// <param name="folder">A folder that is there.</param>
    /// <exception cref="IOException">Windows does not say.</exception>
    public static unsafe DiskKind Of(string folder)
    {
        const int longestPath = 32768;
        const int longestFormat = 64;
        char[] start = new char[longestPath];
        char[] format = new char[longestFormat];

        fixed (char* path = Placeholders.LongPath(folder), disk = start, name = format)
        {
            if (!PInvoke.GetVolumePathName(path, disk, longestPath) || !PInvoke.GetVolumeInformation(disk, null, 0, null, null, null, name, longestFormat))
            {
                throw FileHandles.Failure(Marshal.GetLastPInvokeError());
            }

            return new DiskKind(PInvoke.GetDriveType(disk) == Fixed, new string(name).Equals("NTFS", StringComparison.OrdinalIgnoreCase));
        }
    }
}

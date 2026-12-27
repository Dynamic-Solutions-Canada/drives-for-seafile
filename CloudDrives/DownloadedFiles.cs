namespace CloudDrives;

/// <summary>
/// What happens to files that were downloaded when their drive is taken away. The server has all of them. Files that never
/// reached it stay in any case, and those that are only online have no contents here that could be kept.
/// </summary>
public enum DownloadedFiles
{
    /// <summary>They go for good, as when the same drive comes back in another place at once.</summary>
    Delete,

    /// <summary>They go to the recycle bin, each library as one item where that is possible.</summary>
    Recycle,

    /// <summary>They stay where they are, as ordinary files.</summary>
    Keep,
}

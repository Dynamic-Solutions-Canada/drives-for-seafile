namespace CloudDrives;

/// <summary>What keeps a library from being the same on both sides, when more than waiting a moment is needed.</summary>
public enum LibraryTrouble
{
    None,

    /// <summary>The server has no space left for this computer's new files.</summary>
    NoSpace,

    /// <summary>The server refuses this account's changes.</summary>
    NotAllowed,

    /// <summary>The server reports the library as damaged.</summary>
    Damaged,

    /// <summary>
    /// The server no longer has any of the account's libraries. That looks more like trouble there than like someone's
    /// decision, so everything stays here until the drive is turned off.
    /// </summary>
    Gone,

    /// <summary>The server now keeps the library to its website, so changes on either side do not get across.</summary>
    WebsiteOnly,

    /// <summary>
    /// The library was taken away here, because the server no longer has it or no longer shows it to this account, and its
    /// folder holds something that never reached the server. This ends once someone moves or deletes the folder.
    /// </summary>
    LeftBehind,

    /// <summary>Something else went wrong. The log says what, and it is tried again now and then.</summary>
    Other,
}

/// <summary>
/// How one library in one drive is doing. It describes the present and replaces what was said before, so nothing has
/// to be cleared by anyone.
/// </summary>
/// <param name="DriveKey">The drive.</param>
/// <param name="LibraryId">The library. Empty for a new folder that could not be made into one yet.</param>
/// <param name="Name">Its folder in the drive.</param>
public sealed record LibraryState(string DriveKey, string LibraryId, string Name)
{
    /// <summary>True while files are being sent or changes made, once that takes longer than a moment.</summary>
    public bool IsSyncing { get; init; }

    /// <summary>How many changes have to wait, mostly because a program has the file open.</summary>
    public int Waiting { get; init; }

    /// <summary>
    /// How many changes stay on this computer for now, because someone else has the file locked or the folder may only be
    /// read. They are sent once that is over.
    /// </summary>
    public int NotAllowed { get; init; }

    /// <summary>
    /// True when so many files were deleted here that the server keeps them until someone agrees. It is not known how
    /// many, only that there are more than <see cref="SeafileSync.Sync.LibrarySync.MostDeletions"/>.
    /// </summary>
    public bool HoldsDeletions { get; init; }

    public LibraryTrouble Trouble { get; init; }

    /// <summary>True when there is something to say about it.</summary>
    public bool IsNoteworthy => IsSyncing || Waiting > 0 || NotAllowed > 0 || HoldsDeletions || Trouble != LibraryTrouble.None;
}

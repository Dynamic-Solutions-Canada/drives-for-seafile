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

    /// <summary>
    /// A synced folder is not there, for example because its disk is not connected. Nothing counts as deleted because of that,
    /// and it goes on by itself once the folder is back.
    /// </summary>
    FolderMissing,

    /// <summary>Another folder is in the place of the one that was chosen for syncing. The person has to say whether it is to be used.</summary>
    FolderReplaced,

    /// <summary>
    /// Windows now keeps the person's Documents, or another usual folder, in another place than the one that is synced, as
    /// when OneDrive took it over. What is gone from here was then moved, and is not deleted on the server.
    /// </summary>
    FolderMoved,

    /// <summary>The folder on the server that a folder here is synced with is not there any more, or has another name.</summary>
    CloudFolderGone,

    /// <summary>The disk of a synced folder is too full for what the server has.</summary>
    DiskFull,

    /// <summary>Something else went wrong. The log says what, and it is tried again now and then.</summary>
    Other,
}

/// <summary>
/// How one library in one drive, or one synced folder, is doing. It describes the present and replaces what was said before, so nothing has
/// to be cleared by anyone.
/// </summary>
/// <param name="DriveKey">The drive, or <see cref="SeafileSync.Folders.FolderPair.StateKey"/> of a synced folder.</param>
/// <param name="LibraryId">The library. Empty for a new folder that could not be made into one yet.</param>
/// <param name="Name">Where its folder is in the drive, with forward slashes, or the name of the synced folder.</param>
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

    /// <summary>How many files of a synced folder the server could not give, although it could be reached. They are tried again.</summary>
    public int NotDownloaded { get; init; }

    /// <summary>Whether a synced folder's library may only be read, so that nothing that is changed here gets there.</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>
    /// True when so many files were deleted here that the server keeps them until someone agrees. It is not known how
    /// many, only that there are more than <see cref="SeafileSync.Sync.LibrarySync.MostDeletions"/>, or in a synced folder
    /// more than half of it.
    /// </summary>
    public bool HoldsDeletions { get; init; }

    /// <summary>
    /// True when so much of a synced folder was deleted on the server that it stays here until someone agrees.
    /// </summary>
    public bool HoldsRemovals { get; init; }

    public LibraryTrouble Trouble { get; init; }

    /// <summary>Whether this is a synced folder and not a library in a drive.</summary>
    public bool IsFolder => SeafileSync.Folders.FolderPair.IsKey(DriveKey);

    /// <summary>True when there is something to say about it.</summary>
    public bool IsNoteworthy => IsSyncing || Waiting > 0 || NotAllowed > 0 || NotDownloaded > 0 || IsReadOnly || HoldsDeletions || HoldsRemovals || Trouble != LibraryTrouble.None;
}

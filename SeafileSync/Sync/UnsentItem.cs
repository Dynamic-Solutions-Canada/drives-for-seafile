namespace SeafileSync.Sync;

/// <summary>What was done here to something that the server does not have like that yet.</summary>
public enum UnsentChange
{
    Added,
    Edited,
    Moved,
    Deleted,

    /// <summary>Nobody can tell, because this computer does not let the app look into the folder.</summary>
    Unknown,
}

/// <summary>Why the server does not have a change yet.</summary>
public enum UnsentReason
{
    /// <summary>Nothing is in the way. It is sent in one of the next rounds.</summary>
    InLine,

    /// <summary>It is being sent now.</summary>
    Sending,

    /// <summary>A program has the file open in a way that keeps it from being read, or writes to it all the time.</summary>
    InUse,

    /// <summary>Someone else has it locked, or it is in a folder that may only be read.</summary>
    NotAllowed,

    /// <summary>It was given a name that not every computer can show, so the server keeps the old one.</summary>
    UnusableName,

    /// <summary>It does not fit on the server.</summary>
    NoSpace,

    /// <summary>So much was deleted here that the person has to agree first.</summary>
    NeedsAnswer,

    /// <summary>This computer does not let the app look into the folder.</summary>
    Unreadable,
}

/// <summary>Something on this computer that the server does not have like this yet.</summary>
/// <param name="Path">Where it is in the library, or was if it is gone, with forward slashes.</param>
/// <param name="IsFolder">Whether it is a folder.</param>
/// <param name="Change">What was done to it.</param>
/// <param name="Reason">Why the server does not have it yet.</param>
public sealed record UnsentItem(string Path, bool IsFolder, UnsentChange Change, UnsentReason Reason);

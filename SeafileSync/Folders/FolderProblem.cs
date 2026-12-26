namespace SeafileSync.Folders;

/// <summary>Why a folder of this computer cannot be synced.</summary>
public enum FolderProblem
{
    None,

    /// <summary>There is no such folder, or its disk is not connected.</summary>
    Missing,

    /// <summary>
    /// It is on a network drive or on a disk that is meant to be unplugged. Windows does not reliably tell what changes there.
    /// </summary>
    NotFixed,

    /// <summary>Its disk is formatted in a way that cannot tell files apart for good. Only NTFS does everything that is needed.</summary>
    WrongFormat,

    /// <summary>
    /// It is in a drive of this app, or belongs to OneDrive or a program like it. Two programs that both sync a folder undo
    /// each other's changes.
    /// </summary>
    InCloud,

    /// <summary>The official Seafile program syncs it, or a folder in it or around it, already.</summary>
    InOfficialProgram,

    /// <summary>It is synced already, or a folder in it or around it is.</summary>
    AlreadySynced,

    /// <summary>The folders behind this app's drives are in it, which would be synced twice.</summary>
    HoldsDrives,

    /// <summary>It belongs to Windows or to programs, or holds everything the person has. What is in there does not survive being shared.</summary>
    NotPersonal,

    /// <summary>This person may not make files in it.</summary>
    NotAllowed,
}

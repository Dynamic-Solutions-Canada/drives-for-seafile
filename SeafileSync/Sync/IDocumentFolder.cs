using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>What programs on this computer may do with a file or folder, as far as this app decides it.</summary>
public enum ItemAccess
{
    /// <summary>Whatever the folder around it allows. The app decides nothing.</summary>
    AsUsual,

    /// <summary>Only look at it, because the server would refuse a change.</summary>
    ReadOnly,

    /// <summary>Change it, although the folder around it may only be read.</summary>
    Writable,
}

/// <summary>
/// What has to be known about documents on this computer to lock them on the server while they are open. Paths are
/// relative to the library and use forward slashes.
/// </summary>
public interface IDocumentFolder
{
    /// <summary>The names of the files in a folder, hidden ones included. Empty when there is no such folder.</summary>
    IReadOnlyList<string> FilesIn(string folder);

    /// <summary>Whether a program has a file open and keeps others from writing to it.</summary>
    bool IsInUse(string path);

    /// <summary>Whether a file is there and is what the server has, so that nothing of it is left to be sent.</summary>
    bool IsSent(string path, SyncedItem item);

    /// <summary>Sets what programs may do with something.</summary>
    /// <returns>False when that was not possible now, or when it is not there.</returns>
    bool SetAccess(string path, SyncedItem item, ItemAccess access);
}

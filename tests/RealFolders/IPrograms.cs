namespace SeafileSync.Tests;

/// <summary>What the programs on the computer do while the app works with files. All paths are full ones.</summary>
public interface IPrograms
{
    /// <summary>How much room is said to be left on the disk, in bytes. Null for as much as there is.</summary>
    long? FreeSpace { get; }

    /// <summary>
    /// Held while the app changes something. Windows keeps programs away from a file from the moment the app looks at it until
    /// it is changed. Linux does not, so there a program that works beside the app holds this for each of its own changes.
    /// </summary>
    Lock AtOnce { get; }

    /// <summary>Whether a program has a file open for writing.</summary>
    bool IsInUse(string path);

    /// <summary>Whether a program lets others read a file but not rename it.</summary>
    bool KeepsName(string path);

    /// <summary>Whether nothing with this name can be made.</summary>
    bool Refuses(string path);

    /// <summary>Told before the app lists a folder. Throws when that is not possible.</summary>
    void OnList(string path);

    /// <summary>Told before the app changes something. Throws when the app is to stop there.</summary>
    void OnChange(string path);

    /// <summary>Told when the app reads a file.</summary>
    /// <returns>What the app is to read.</returns>
    Stream OnOpen(string path, Stream contents);

    /// <summary>Told when the app keeps programs from writing to a file, or ends that.</summary>
    void OnAccess(string path, bool isReadOnly);

    /// <summary>Which folder this is said to be.</summary>
    string IdentityOf(string folder, string real);

    /// <summary>Whether the system still uses the folder for what it did.</summary>
    bool IsStillUsual { get; }
}

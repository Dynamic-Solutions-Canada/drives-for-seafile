using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>
/// A synced folder in a test: what the person using the computer does in it, and what can go wrong there. One is made up,
/// for libraries in drives, and one is really on a disk, for ordinary folders.
/// </summary>
public interface ITestFolder
{
    /// <summary>Paths that behave as if a program had them open.</summary>
    HashSet<string> InUse { get; }

    /// <summary>Paths that can be read but not renamed, as when a program has the file open and lets others read it.</summary>
    HashSet<string> KeepsName { get; }

    /// <summary>Names that cannot be shown for some reason of the folder's own.</summary>
    HashSet<string> Refused { get; }

    /// <summary>Files that are there but cannot be read.</summary>
    HashSet<string> Unreadable { get; }

    /// <summary>Folders whose contents cannot be listed.</summary>
    HashSet<string> Unlistable { get; }

    /// <summary>False once another folder is in this one's place, or none.</summary>
    bool IsIntact { get; set; }

    /// <summary>What programs may do with what the app decided about.</summary>
    Dictionary<string, ItemAccess> Access { get; }

    /// <summary>Makes the app's next change fail as if the app were stopped in the middle of it.</summary>
    int? StopAfterChanges { get; set; }

    /// <summary>Whether the person changes things while the app does.</summary>
    bool ChangesAnytime { get; set; }

    /// <summary>Runs before each of the app's changes.</summary>
    Action? BeforeChange { get; set; }

    /// <summary>Runs once the app read half of the next file it sends.</summary>
    Action? WhileReading { get; set; }

    /// <summary>Stops the next listing of a folder after this many items, as if the app were stopped.</summary>
    int? StopListingAfter { get; set; }

    /// <summary>Decides at random whether a change fails because "a program has the file open".</summary>
    Func<bool> IsBusy { get; set; }

    /// <summary>Everything there is, as "path = contents", with the server's ID for contents that are not here.</summary>
    IReadOnlyList<string> Shown { get; }

    /// <summary>Every file by path. Contents that are not here are null.</summary>
    IReadOnlyDictionary<string, (string? Contents, string? Id)> Files { get; }

    /// <summary>The folders that were never opened, by path, with the server's ID for what is in them.</summary>
    IReadOnlyDictionary<string, string> Unopened { get; }

    IReadOnlyList<string> Folders { get; }

    /// <summary>Whether a folder's contents were ever listed.</summary>
    bool IsListed(string path);

    /// <summary>Opens a folder the way Explorer would.</summary>
    Task OpenAsync(LibrarySync sync, string path);

    /// <summary>Opens every folder there is.</summary>
    Task OpenAllAsync(LibrarySync sync, string path = "");

    /// <summary>Saves a file, making it when it is not there.</summary>
    void Write(string path, string contents);

    /// <summary>Saves a file the way Word does: as a new file that then takes the old one's name.</summary>
    void Replace(string path, string contents);

    /// <summary>Changes only when a file was last changed.</summary>
    void SetDate(string path, long modified);

    /// <summary>Downloads a file, as opening it does.</summary>
    void Download(string path, PretendServerContents server);

    /// <summary>When a file was last changed.</summary>
    long DateOf(string path);

    void MakeFolder(string path);

    void MakeLink(string path);

    void Delete(string path);

    void MoveTo(string from, string to);

    /// <summary>Looks an item up, ignoring capital letters.</summary>
    bool Exists(string path);

    /// <summary>The key an item is known by.</summary>
    long KeyOf(string path);
}

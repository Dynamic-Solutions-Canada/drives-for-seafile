namespace CloudDrives;

/// <summary>A file, a folder or a whole library in a drive, as the server knows it.</summary>
/// <param name="LibraryId">The library.</param>
/// <param name="Path">
/// Where it is on the server, with forward slashes, which can be another place than here until a move was sent. Empty for
/// the library itself.
/// </param>
/// <param name="Name">What it is called here.</param>
/// <param name="IsFolder">Whether it is a folder.</param>
/// <param name="IsOnServer">False for something new that was not sent yet.</param>
public sealed record DriveItem(string LibraryId, string Path, string Name, bool IsFolder, bool IsOnServer)
{
    /// <summary>Names a file's contents while they are the same here as on the server. Null once they were edited.</summary>
    internal string? UnchangedContents { get; init; }
}

/// <summary>Something in a drive that the server does not have like this yet.</summary>
/// <param name="FullPath">Where it is on this computer, or was if it is gone.</param>
/// <param name="Place">The same as a person knows it: from the library on, with forward slashes.</param>
/// <param name="Item">What was done to it, and why it waits.</param>
public sealed record UnsentFile(string FullPath, string Place, SeafileSync.Sync.UnsentItem Item);

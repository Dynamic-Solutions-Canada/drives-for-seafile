namespace SeafileSync.Sync;

/// <summary>
/// Says that an ordinary folder of this computer is synced, with real files in it, rather than a library shown in a drive.
/// What is deleted there on the server's word is gone from this computer, so more is asked about first.
/// </summary>
/// <param name="CloudPath">The folder in the library it is synced with, with forward slashes. Empty for the whole library.</param>
/// <param name="Contents">Brings the contents of files here before they are put in place.</param>
public sealed record PairedFolder(string CloudPath, IArrivingContents Contents);

/// <summary>Brings the contents of files here, so that a file is only ever put in place complete.</summary>
public interface IArrivingContents
{
    /// <summary>Says that the server's changes are looked at anew, so that what was wanted before no longer counts.</summary>
    void BeginLook();

    /// <summary>
    /// Whether a file's contents are here and can be put in place now. If not, it is noted that they are wanted.
    /// </summary>
    /// <param name="path">Where the file is to be, relative to the folder and with forward slashes.</param>
    /// <param name="file">The file as the server has it.</param>
    bool IsHere(string path, Objects.FolderEntry file);
}

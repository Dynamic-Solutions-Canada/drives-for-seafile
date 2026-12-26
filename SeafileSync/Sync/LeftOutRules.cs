using SeafileSync.Folders;
using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>
/// Says which new files and folders here stay on this computer. What the server has already is never asked about: it goes on
/// being synced, whatever its name.
/// </summary>
/// <param name="Ignored">What the library says to leave out.</param>
/// <param name="Choices">What the person chose.</param>
internal sealed record LeftOutRules(IgnoreRules Ignored, SyncChoices Choices)
{
    /// <summary>Leaves out only what always is, and what the person did not ask for.</summary>
    public static readonly LeftOutRules Usual = new(IgnoreRules.None, new SyncChoices());

    /// <summary>Whether something new stays here.</summary>
    /// <param name="local">The folder it is in, which is asked about shortcuts.</param>
    /// <param name="path">Where it is, relative to the folder and with forward slashes.</param>
    /// <param name="item">What it is.</param>
    public bool Match(ILocalFolder local, string path, LocalItem item)
    {
        bool isFile = item.Kind == LocalKind.File;

        if (isFile ? !LocalNames.IsToBeSent(item.Name) : !LocalNames.IsUsable(item.Name))
        {
            return true;
        }

        // Something that was synced before, in this library or another, carries a key and goes on being synced.
        if (item.Key is not null || item.Kind == LocalKind.Link)
        {
            return false;
        }

        return Ignored.Matches(path, item.Kind == LocalKind.Folder)
            || OtherSyncProgram.IsItsOwn(item.Name)
            || (isFile && !Choices.SendsTemporaryFiles && LocalNames.IsTemporary(item.Name))
            || (isFile && !Choices.SendsProgramShortcuts && ProgramShortcut.CanBe(item.Name) && local.IsProgramShortcut(path));
    }
}

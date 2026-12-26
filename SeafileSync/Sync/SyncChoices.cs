namespace SeafileSync.Sync;

/// <summary>What the person chose about files that are left out unless they want them.</summary>
/// <param name="SendsTemporaryFiles">
/// Whether files that end in ".tmp" are sent. Nearly all of them belong to a program that is just running, and it deletes them
/// itself.
/// </param>
/// <param name="SendsProgramShortcuts">
/// Whether shortcuts to programs are sent from the desktop. They lead nowhere on a computer without that program, and
/// installing the same one on two computers puts two of them on both.
/// </param>
public sealed record SyncChoices(bool SendsTemporaryFiles = false, bool SendsProgramShortcuts = false);

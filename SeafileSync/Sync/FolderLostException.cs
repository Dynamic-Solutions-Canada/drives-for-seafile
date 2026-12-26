namespace SeafileSync.Sync;

/// <summary>
/// The folder that shows a library is no longer this app's, so what is missing from it says nothing. Nothing was saved,
/// and the folder has to be made anew.
/// </summary>
public sealed class FolderLostException() : IOException("The folder is not there any more, or another one is in its place.");

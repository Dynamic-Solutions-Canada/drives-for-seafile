namespace SeafileSync.Folders;

/// <summary>
/// The names that downloads have until they are finished. Each is beside the place where its file goes, because only then can
/// it be put there in one step, and gets the rights that new files in that folder get.
/// </summary>
public static class DownloadNames
{
    private const string Start = "~seafile-";
    private const string End = ".tmp";

    /// <summary>Makes up a name that nothing else has. Names like it are never sent.</summary>
    public static string Create() => $"{Start}{Guid.NewGuid():N}{End}";

    /// <summary>Whether a file is a download of this app.</summary>
    public static bool IsDownload(string name) =>
        name.StartsWith(Start, StringComparison.Ordinal)
        && name.EndsWith(End, StringComparison.Ordinal)
        && Guid.TryParseExact(name[Start.Length..^End.Length], "N", out _);
}

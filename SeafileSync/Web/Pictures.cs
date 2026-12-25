namespace SeafileSync.Web;

/// <summary>Knows which files a server can make a small picture of.</summary>
public static class Pictures
{
    /// <summary>
    /// Kinds that some version of the server makes pictures of. One that it does not know after all costs a single request,
    /// and one that is missing here is never shown.
    /// </summary>
    private static readonly HashSet<string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bmp", ".gif", ".heic", ".ico", ".jfif", ".jpeg", ".jpg", ".png", ".psd", ".tif", ".tiff", ".webp",
        ".avi", ".m4v", ".mkv", ".mov", ".mp4", ".ogv", ".webm",
        ".pdf",
    };

    /// <summary>Whether it is worth asking for a picture of a file with this name.</summary>
    public static bool MayHaveOne(string name) => Kinds.Contains(Path.GetExtension(name));
}

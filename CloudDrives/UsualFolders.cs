namespace CloudDrives;

/// <summary>
/// The person's own folders that Windows knows by name, such as Documents. OneDrive can take them over at any time: it moves
/// what is in them, and tells Windows to use its folder instead.
/// </summary>
public static class UsualFolders
{
    /// <summary>All of them, in the order in which they are offered.</summary>
    public static IReadOnlyList<Environment.SpecialFolder> All { get; } =
    [
        Environment.SpecialFolder.DesktopDirectory,
        Environment.SpecialFolder.MyDocuments,
        Environment.SpecialFolder.MyPictures,
        Environment.SpecialFolder.MyVideos,
        Environment.SpecialFolder.MyMusic,
    ];

    /// <summary>Which usual folder a folder is at the moment.</summary>
    /// <param name="folder">Its full path.</param>
    /// <returns>Its name for <see cref="IsStill"/>, or null for any other folder.</returns>
    public static string? NameOf(string folder)
    {
        foreach (Environment.SpecialFolder usual in All)
        {
            if (Leads(usual, folder))
            {
                return usual.ToString();
            }
        }

        return null;
    }

    /// <summary>Whether Windows still keeps a usual folder in the same place.</summary>
    /// <param name="name">What <see cref="NameOf"/> said when the folder was chosen. Null for any other folder, which nobody moves.</param>
    /// <param name="folder">Where it was then.</param>
    public static bool IsStill(string? name, string folder) =>
        name is null || !Enum.TryParse(name, out Environment.SpecialFolder usual) || Environment.GetFolderPath(usual).Length == 0 || Leads(usual, folder);

    private static bool Leads(Environment.SpecialFolder usual, string folder)
    {
        string place = Environment.GetFolderPath(usual);
        return place.Length > 0
            && (place.Equals(folder, StringComparison.OrdinalIgnoreCase) || (WindowsDisk.RealPath(place) ?? place).Equals(folder, StringComparison.OrdinalIgnoreCase));
    }
}

namespace SeafileSync.Drives;

/// <summary>
/// The names drives get in Explorer. They are kept in one place because they are a product decision that may
/// change, and changing them never touches a file.
/// </summary>
public static class DriveLabels
{
    /// <summary>The main drive's name, and the start of every other drive's.</summary>
    public const string Main = "Seafile";

    /// <summary>Names a drive.</summary>
    /// <param name="drive">The drive.</param>
    /// <param name="sharedWithMe">The words "Shared with me" in the person's language.</param>
    /// <param name="sharedWithAll">The words "Shared with all" in the person's language.</param>
    /// <param name="account">
    /// Tells the accounts apart when there is more than one, for example "work". Null for the first account, whose
    /// drives never mention it.
    /// </param>
    public static string For(Drive drive, string sharedWithMe, string sharedWithAll, string? account = null)
    {
        string first = account is null ? Main : $"{Main} ({account})";

        return drive.Kind switch
        {
            DriveKind.Main => first,
            DriveKind.SharedWithMe => $"{first} - {sharedWithMe}",
            DriveKind.SharedWithAll => $"{first} - {sharedWithAll}",
            _ => $"{first} - {drive.GroupName}",
        };
    }
}

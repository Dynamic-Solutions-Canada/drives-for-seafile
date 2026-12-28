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
    /// <param name="account">
    /// Tells the accounts apart when there is more than one, for example "work". Null for the first account, whose
    /// drives never mention it.
    /// </param>
    public static string For(Drive drive, string? account = null)
    {
        string first = account is null ? Main : $"{Main} ({account})";

        return drive.Kind == DriveKind.Main ? first : $"{first} - {drive.GroupName}";
    }
}

namespace CloudDrives;

/// <summary>
/// Turns dates into the form the other side uses. Seafile counts whole seconds since 1970, and Windows counts tenths
/// of a millionth of a second since 1601.
/// </summary>
internal static class FileDates
{
    private const long Latest = 253402300799;

    /// <summary>The date Windows shows for one from the server. Impossible ones become the nearest possible.</summary>
    public static long Shown(long seconds) => Math.Clamp(seconds, 0, Latest);

    public static long ToFileTime(long seconds) => DateTimeOffset.FromUnixTimeSeconds(Shown(seconds)).ToFileTime();

    /// <param name="fileTime">A date as Windows keeps it with a file.</param>
    public static long ToSeconds(long fileTime) =>
        fileTime <= 0 ? 0 : Shown(DateTimeOffset.FromFileTime(fileTime).ToUnixTimeSeconds());
}

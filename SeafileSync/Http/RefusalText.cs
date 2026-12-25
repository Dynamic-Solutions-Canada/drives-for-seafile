using System.Text.Json;
using SeafileSync.Web;

namespace SeafileSync.Http;

/// <summary>
/// Tells apart the reasons behind the one status, 403, that a Seafile server gives for everything an account may not
/// do. Some mean that the account lost the library, and others only that one file has to wait.
/// </summary>
internal static class RefusalText
{
    private const string LockedStart = "File ";
    private const string LockedEnd = " is locked";
    private const string LockedByOthers = "locked by others";
    private const string ReadOnlyStart = "Update to path ";
    private const string ReadOnlyEnd = " is not allowed by folder permission settings";
    private const string WebsiteOnly = "unsyncable share permission";

    /// <summary>Reads the server's explanation.</summary>
    /// <param name="text">What came with the refusal. Empty when nothing did.</param>
    /// <returns>The reason, and what in the library it is about when the server named it.</returns>
    public static (SeafileError Error, string? Item) Read(string text)
    {
        string line = text.Trim();

        if (Between(line, LockedStart, LockedEnd) is { } locked)
        {
            return (SeafileError.FileLocked, locked);
        }

        if (line == LockedByOthers)
        {
            return (SeafileError.FileLocked, null);
        }

        if (Between(line, ReadOnlyStart, ReadOnlyEnd) is { } fixedItem)
        {
            return (SeafileError.FolderReadOnly, fixedItem);
        }

        return (line.Contains(WebsiteOnly, StringComparison.Ordinal) ? SeafileError.WebsiteOnly : SeafileError.PermissionDenied, null);
    }

    /// <summary>Reads why the web interface did not accept a request, in its own words. Null when it does not say.</summary>
    /// <param name="text">What came with the refusal.</param>
    public static string? ReadReason(string text)
    {
        try
        {
            string? reason = JsonSerializer.Deserialize(text, WebJson.Default.RefusalAnswer)?.ErrorMsg;
            return string.IsNullOrWhiteSpace(reason) ? null : reason;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Between(string line, string start, string end) =>
        line.Length > start.Length + end.Length && line.StartsWith(start, StringComparison.Ordinal) && line.EndsWith(end, StringComparison.Ordinal)
            ? line[start.Length..^end.Length].Trim('/')
            : null;
}

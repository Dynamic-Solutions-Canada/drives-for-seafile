using System.Diagnostics.CodeAnalysis;

namespace SeafileSync.Http;

/// <summary>Turns what a person types as their server into the address requests are built from.</summary>
public static class ServerAddress
{
    /// <summary>
    /// Reads a typed server address. A bare host name gets https; plain http is used only when it is typed out.
    /// </summary>
    /// <param name="text">For example "files.example.com" or "https://example.com/seafile".</param>
    /// <param name="address">The address, always ending in a slash so that paths can be appended to it.</param>
    /// <returns>False when the text is not a web address.</returns>
    public static bool TryParse(string? text, [NotNullWhen(true)] out Uri? address)
    {
        address = null;
        string trimmed = (text ?? string.Empty).Trim();

        if (trimmed.Length == 0)
        {
            return false;
        }

        string withScheme = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : "https://" + trimmed;

        if (!Uri.TryCreate(withScheme, UriKind.Absolute, out Uri? parsed)
            || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp)
            || parsed.Host.Length == 0
            || parsed.UserInfo.Length > 0)
        {
            return false;
        }

        // A page address copied from the browser may carry a query or a fragment; neither belongs to the server.
        address = new UriBuilder(parsed)
        {
            Path = parsed.AbsolutePath.TrimEnd('/') + "/",
            Query = string.Empty,
            Fragment = string.Empty,
        }.Uri;

        return true;
    }
}

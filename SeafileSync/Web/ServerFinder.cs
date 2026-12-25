using SeafileSync.Http;

namespace SeafileSync.Web;

/// <summary>
/// Finds the address a server really answers at, before anyone signs in. Many servers send visitors on, from http to https
/// or from one name to another. A browser follows that by itself, and no other request here ever does, because it would
/// carry a password or token along.
/// </summary>
public static class ServerFinder
{
    private const string Question = "api2/server-info/";

    /// <summary>How often a server may send a visitor on. More than this is a circle.</summary>
    private const int MostMoves = 5;

    /// <summary>Asks an address whether a Seafile server is there, and follows it to where it sends visitors.</summary>
    /// <param name="typed">The address as the person knows it.</param>
    /// <param name="connect">Makes a connection to an address.</param>
    /// <param name="cancellation">Stops asking.</param>
    /// <returns>The address to use from now on.</returns>
    /// <exception cref="SeafileException">No Seafile server answers there, or it sends visitors from https to http.</exception>
    public static async Task<Uri> FindAsync(Uri typed, Func<Uri, SeafileHttp> connect, CancellationToken cancellation = default)
    {
        Uri address = typed;

        for (int moves = 0; ; moves++)
        {
            using SeafileHttp http = connect(address);

            try
            {
                await new AccountClient(http).GetServerInfoAsync(cancellation).ConfigureAwait(false);
                return address;
            }
            catch (SeafileException e) when (moves < MostMoves && After(address, e.MovedTo) is { } next)
            {
                address = next;
            }
        }
    }

    /// <summary>
    /// The server's address according to where it sent a question. Null when that leads to something else, such as a page
    /// for signing in, or gives up the protection of https.
    /// </summary>
    private static Uri? After(Uri address, Uri? movedTo)
    {
        if (movedTo is null || !movedTo.AbsolutePath.EndsWith("/" + Question, StringComparison.Ordinal))
        {
            return null;
        }

        string start = movedTo.GetLeftPart(UriPartial.Path)[..^Question.Length];
        bool isSafe = movedTo.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp;
        return isSafe && ServerAddress.TryParse(start, out Uri? next) ? next : null;
    }
}

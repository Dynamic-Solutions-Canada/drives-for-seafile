using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using NLog;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Protocol;
using SeafileSync.Web;

namespace CloudDrives;

/// <summary>
/// Hands out the connection to each library, and keeps the tokens that open them between runs. They are sealed with
/// the person's Windows account, so nobody else on the computer can use them.
/// </summary>
internal sealed class LibraryConnections(SeafileHttp http, AccountClient account, StateDatabase state)
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly ConcurrentDictionary<string, SyncClient> _clients = [];

    /// <summary>Returns the connection to a library. Nothing is sent until it is used.</summary>
    public SyncClient For(string libraryId) => _clients.GetOrAdd(libraryId, Create);

    private SyncClient Create(string libraryId)
    {
        LibraryToken token = new(
            cancellation => account.GetLibraryTokenAsync(libraryId, cancellation),
            ReadToken(libraryId),
            fresh => state.SaveSealedToken(libraryId, ProtectedData.Protect(Encoding.UTF8.GetBytes(fresh), null, DataProtectionScope.CurrentUser)));
        return new SyncClient(http, libraryId, token);
    }

    private string? ReadToken(string libraryId)
    {
        if (state.GetSealedToken(libraryId) is not { } sealedToken)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(sealedToken, null, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException e)
        {
            // Sealed by another account or before Windows was set up again. A new one can always be asked for.
            Logger.Info("A saved library token could not be read: {0}", e.Message);
            return null;
        }
    }
}

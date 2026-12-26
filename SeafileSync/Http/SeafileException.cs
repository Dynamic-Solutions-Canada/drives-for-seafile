using System.Net;

namespace SeafileSync.Http;

/// <summary>What went wrong with a server request, in terms the app can act on or explain.</summary>
public enum SeafileError
{
    /// <summary>The server could not be reached or stopped answering. Always worth trying again later.</summary>
    Offline,

    /// <summary>
    /// The connection is not secure: the server's certificate is not valid, or this computer's clock is so wrong that it does
    /// not look so. Nothing was sent.
    /// </summary>
    NotSecure,

    /// <summary>The server answered with a fault of its own. Worth trying again later.</summary>
    ServerFault,

    /// <summary>The server asked us to slow down.</summary>
    Busy,

    /// <summary>The password, sign-in token or account was refused. The person has to sign in again.</summary>
    SignInRejected,

    /// <summary>The password was right, but the account also needs a code from the person's authenticator.</summary>
    TwoFactorRequired,

    /// <summary>The account may not do this in this library.</summary>
    PermissionDenied,

    /// <summary>
    /// Someone else has a file locked that the save would have changed. Nothing of the save was taken, also not what
    /// it changed elsewhere.
    /// </summary>
    FileLocked,

    /// <summary>The save would have changed a folder that the account may only read. Nothing of it was taken.</summary>
    FolderReadOnly,

    /// <summary>The library, or a folder in it, may only be looked at on the server's website.</summary>
    WebsiteOnly,

    /// <summary>The thing asked for is not on the server.</summary>
    NotFound,

    /// <summary>The library's owner has no storage space left.</summary>
    QuotaExceeded,

    /// <summary>The library was deleted from the server.</summary>
    LibraryDeleted,

    /// <summary>The server reports the library as damaged.</summary>
    LibraryCorrupted,

    /// <summary>The server is missing file contents that an upload refers to.</summary>
    BlocksMissing,

    /// <summary>The answer was not what a Seafile server sends, or did not match its own checksum.</summary>
    UnexpectedAnswer,
}

/// <summary>A server request that failed, with the reason sorted into a <see cref="SeafileError"/>.</summary>
public sealed class SeafileException : Exception
{
    public SeafileException(SeafileError error, string message, Exception? inner = null)
        : base(message, inner)
    {
        Error = error;
    }

    public SeafileError Error { get; }

    /// <summary>What in the library the server objects to, when it says so, with forward slashes. Otherwise null.</summary>
    public string? Item { get; init; }

    /// <summary>
    /// The server's own words for why it refused, in its language, when it gave any. They can name files, so they are for
    /// the person and never for the log.
    /// </summary>
    public string? Reason { get; init; }

    /// <summary>Where the server says that what was asked for is now, when it sent a redirect. Otherwise null.</summary>
    public Uri? MovedTo { get; init; }

    /// <summary>True when the same request may succeed later without anyone changing anything.</summary>
    public bool IsTemporary => Error is SeafileError.Offline or SeafileError.NotSecure or SeafileError.ServerFault or SeafileError.Busy;

    /// <summary>
    /// Sorts an HTTP status into a reason. The numbers from 440 up are Seafile's own, not standard ones.
    /// </summary>
    internal static SeafileError ErrorFor(HttpStatusCode status) => (int)status switch
    {
        401 => SeafileError.SignInRejected,
        403 => SeafileError.PermissionDenied,
        404 => SeafileError.NotFound,
        408 => SeafileError.Offline,
        429 => SeafileError.Busy,
        443 => SeafileError.QuotaExceeded,
        444 => SeafileError.LibraryDeleted,
        445 => SeafileError.LibraryCorrupted,
        446 => SeafileError.BlocksMissing,
        // A proxy in front of a stopped server answers with one of these, so they mean "not there right now".
        502 or 503 or 504 => SeafileError.Offline,
        >= 500 => SeafileError.ServerFault,
        _ => SeafileError.UnexpectedAnswer,
    };
}

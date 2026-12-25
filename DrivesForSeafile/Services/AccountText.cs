using CloudDrives;
using DrivesForSeafile.Classes;
using SeafileSync.Drives;
using SeafileSync.Http;
using SeafileSync.Web;
using WinUIAppKit.Localization;

namespace DrivesForSeafile.Services;

/// <summary>Puts accounts, drives and failures into words, the same ones everywhere.</summary>
internal static class AccountText
{
    /// <summary>One line about all accounts, for the tray icon and the popup.</summary>
    public static string Summary(AccountService accounts) => accounts.State switch
    {
        TrayState.NeedsAttention when accounts.Sessions.Any(session => session.Status == DrivesStatus.SignedOut) || accounts.IsUnreadable =>
            UiText.Get("status.sign-in-needed"),
        TrayState.NeedsAttention when accounts.Sessions.Any(session => session.HeldDeletions.Any()) => UiText.Get("status.deletions-held"),
        TrayState.NeedsAttention => UiText.Get("status.drive-not-shown"),
        TrayState.Offline => UiText.Get("status.offline"),
        TrayState.Online when accounts.Sessions.Any(session => session.Status == DrivesStatus.Syncing) => UiText.Get("status.syncing"),
        TrayState.Online => UiText.Get("status.up-to-date"),
        _ when accounts.Sessions.Count == 0 => UiText.Get("status.no-account"),
        _ => UiText.Get("status.connecting"),
    };

    /// <summary>An account as its owner knows it, with the server so that two are told apart.</summary>
    public static string Title(AccountSession session)
    {
        string host = new Uri(session.Saved.Server).Host;
        string name = session.Saved.Name.Length > 0 ? session.Saved.Name : session.Saved.User;
        return UiText.Format("account.title", ("name", name), ("server", host));
    }

    /// <summary>What a drive holds, as a caption: its libraries by name, and any that cannot be shown.</summary>
    public static string Contents(Drive drive)
    {
        string[] shown = [.. drive.Libraries.Where(library => library.IsSupported).Select(library => library.Name)];
        string[] websiteOnly = [.. drive.Libraries.Where(library => library.IsWebsiteOnly).Select(library => library.Name)];
        string[] unsupported = [.. drive.Libraries.Where(library => !library.IsSupported && !library.IsWebsiteOnly).Select(library => library.Name)];
        List<string> parts = [shown.Length == 0 ? UiText.Get("drive.empty") : string.Join(", ", shown)];

        if (unsupported.Length > 0)
        {
            parts.Add(UiText.Format("drive.unsupported", ("names", string.Join(", ", unsupported))));
        }

        if (websiteOnly.Length > 0)
        {
            parts.Add(UiText.Format("drive.website-only", ("names", string.Join(", ", websiteOnly))));
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// What there is to say about a library besides that it syncs. These lines go away by themselves. Null when there
    /// is nothing, or when the person is asked about it elsewhere.
    /// </summary>
    public static string? Notice(LibraryState library) => library.Trouble switch
    {
        LibraryTrouble.NoSpace => UiText.Format("library.no-space", ("name", library.Name)),
        LibraryTrouble.NotAllowed when library.LibraryId.Length == 0 => UiText.Format("library.not-made", ("name", library.Name)),
        LibraryTrouble.NotAllowed => UiText.Format("library.not-allowed", ("name", library.Name)),
        LibraryTrouble.Damaged => UiText.Format("library.damaged", ("name", library.Name)),
        LibraryTrouble.Gone => UiText.Get("library.gone"),
        LibraryTrouble.WebsiteOnly => UiText.Format("library.website-only", ("name", library.Name)),
        LibraryTrouble.LeftBehind => UiText.Format("library.left-behind", ("name", library.Name)),
        LibraryTrouble.Other => UiText.Format("library.trouble", ("name", library.Name)),
        _ when library.NotAllowed > 0 => UiText.Plural("library.kept", library.NotAllowed, ("name", library.Name)),
        _ when library.Waiting > 0 => UiText.Plural("library.waiting", library.Waiting, ("name", library.Name)),
        _ => null,
    };

    /// <summary>Why a drive is not shown, and what to do about it.</summary>
    public static string Obstacle(DriveObstacle obstacle) =>
        UiText.Format(obstacle.IsDiskMissing ? "drive.disk-missing" : "drive.in-the-way", ("folder", obstacle.Folder));

    /// <summary>Why drives cannot be in the folder that was chosen.</summary>
    public static string PlaceProblem(PlaceProblem problem) => UiText.Get(problem switch
    {
        CloudDrives.PlaceProblem.Missing => "place.missing",
        CloudDrives.PlaceProblem.NotFixed => "place.not-fixed",
        CloudDrives.PlaceProblem.WrongFormat => "place.wrong-format",
        CloudDrives.PlaceProblem.InOtherCloud => "place.other-cloud",
        _ => "place.not-allowed",
    });

    /// <summary>What went wrong while signing in, and what to do about it.</summary>
    public static string SignInProblem(SeafileError error) => UiText.Get(error switch
    {
        SeafileError.SignInRejected => "sign-in.rejected",
        SeafileError.TwoFactorRequired => "sign-in.code-needed",
        SeafileError.Offline => "sign-in.offline",
        SeafileError.Busy => "sign-in.busy",
        SeafileError.ServerFault => "sign-in.server-fault",
        _ => "sign-in.not-seafile",
    });

    /// <summary>What is wrong with an account as a whole. Null when there is nothing to say.</summary>
    public static string? Problem(AccountSession session) =>
        Problem(session.Status) ?? (session.IsDiskShort ? UiText.Get("account.disk-full") : null);

    /// <summary>What a status means for the person. Null when there is nothing to say.</summary>
    private static string? Problem(DrivesStatus status) => status switch
    {
        DrivesStatus.Offline => UiText.Get("account.offline"),
        DrivesStatus.SignedOut => UiText.Get("account.signed-out"),
        _ => null,
    };
}

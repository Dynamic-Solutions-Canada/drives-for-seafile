using System.Globalization;
using CloudDrives;
using DrivesForSeafile.Classes;
using SeafileSync.Drives;
using SeafileSync.Folders;
using SeafileSync.Http;
using SeafileSync.Sync;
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
        TrayState.NeedsAttention when accounts.Unopened.Count > 0 => UiText.Get("status.account-not-opened"),
        TrayState.NeedsAttention when accounts.Sessions.Any(session => session.HeldDeletions.Any()) => UiText.Get("status.deletions-held"),
        TrayState.NeedsAttention when accounts.Sessions.Any(session => session.HasFolderQuestions) => UiText.Get("status.folder-question"),
        TrayState.NeedsAttention => UiText.Get("status.drive-not-shown"),
        TrayState.Offline => UiText.Get("status.offline"),
        TrayState.Paused when accounts.IsKeptFromConnection => UiText.Get("status.metered"),
        TrayState.Paused => Paused(),
        TrayState.Online when !accounts.Transfers.IsNone => Transferring(accounts.Transfers),
        TrayState.Online when accounts.Sessions.Any(session => session.Status == DrivesStatus.Syncing) => UiText.Get("status.syncing"),
        TrayState.Online when accounts.Sessions.Any(session => session.HasWaitingChanges) => UiText.Get("status.waiting"),
        TrayState.Online => UiText.Get("status.up-to-date"),
        _ when accounts.Sessions.Count == 0 => UiText.Get("status.no-account"),
        _ => UiText.Get("status.connecting"),
    };

    /// <summary>Says how many files are being sent, downloaded, or both.</summary>
    private static string Transferring(TransferCounts files)
    {
        string uploads = files.Uploads > 0 ? UiText.Plural("status.uploading", files.Uploads) : string.Empty;
        string downloads = files.Downloads > 0 ? UiText.Plural("status.downloading", files.Downloads) : string.Empty;

        return uploads.Length > 0 && downloads.Length > 0
            ? UiText.Format("status.uploading-and-downloading", ("uploads", uploads), ("downloads", downloads))
            : uploads + downloads;
    }

    /// <summary>Says that syncing is paused, and until when if it ends by itself.</summary>
    public static string Paused() => AccountService.PausedUntil is { } until && until != DateTimeOffset.MaxValue
        ? UiText.Format("status.paused-until", ("time", until.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)))
        : UiText.Get("status.paused");

    /// <summary>What was done to a file here that the server does not know of yet, and why it waits.</summary>
    /// <param name="item">The file or folder.</param>
    /// <param name="status">How its account is doing, because nothing is sent without the server or during a pause.</param>
    public static string Unsent(UnsentItem item, DrivesStatus status)
    {
        string change = UiText.Get(item.Change switch
        {
            UnsentChange.Added => "waiting.added",
            UnsentChange.Edited => "waiting.edited",
            UnsentChange.Moved => "waiting.moved",
            UnsentChange.Unknown => "waiting.unknown",
            _ => "waiting.deleted",
        });

        string reason = UiText.Get(item.Reason switch
        {
            UnsentReason.NeedsAnswer => "waiting.needs-answer",
            UnsentReason.NotAllowed => "waiting.not-allowed",
            UnsentReason.UnusableName => "waiting.unusable-name",
            UnsentReason.NoSpace => "waiting.no-space",
            UnsentReason.InUse => "waiting.in-use",
            UnsentReason.Unreadable => "waiting.unreadable",
            _ when status is DrivesStatus.Offline or DrivesStatus.Connecting => "waiting.offline",
            _ when status == DrivesStatus.SignedOut => "waiting.signed-out",
            _ when status == DrivesStatus.Paused => "waiting.paused",
            _ when status == DrivesStatus.Metered => "waiting.metered",
            UnsentReason.Sending => "waiting.sending",
            _ => "waiting.in-line",
        });

        return $"{change} {reason}";
    }

    /// <summary>An account as its owner knows it, with the server so that two are told apart.</summary>
    public static string Title(AccountSession session)
    {
        string host = new Uri(session.Saved.Server).Host;
        string name = session.Saved.Name.Length > 0 ? session.Saved.Name : session.Saved.User;
        return UiText.Format("account.title", ("name", name), ("server", host));
    }

    /// <summary>
    /// A library by its name, and by who shared it if somebody did: several people can share one that is called "Documents".
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="withAddress">Whether to name the person's address too, to tell people with the same name apart.</param>
    public static string LibraryName(Library library, bool withAddress = false)
    {
        string? sharer = library.Kind switch
        {
            LibraryKind.SharedWithMe when withAddress && library.OwnerEmail.Length > 0 => $"{library.SharerName}, {library.OwnerEmail}",
            LibraryKind.SharedWithMe => library.SharerName,
            LibraryKind.SharedWithAll => UiText.Get("shared.everyone"),
            _ => null,
        };

        return sharer is null ? library.Name : UiText.Format("shared.library", ("name", library.Name), ("sharer", sharer));
    }

    /// <summary>
    /// What to know about a drive's libraries without opening it: that there are none, or which of them cannot be shown and
    /// why. Null when all is as expected. The others are not listed, because Explorer does that better.
    /// </summary>
    public static string? Remark(Drive drive)
    {
        if (drive.Libraries.Count == 0)
        {
            return UiText.Get("drive.empty");
        }

        string[] websiteOnly = [.. drive.Libraries.Where(library => library.IsWebsiteOnly).Select(library => LibraryName(library))];
        string[] unsupported = [.. drive.Libraries.Where(library => !library.IsSupported && !library.IsWebsiteOnly).Select(library => LibraryName(library))];
        List<string> parts = [];

        if (unsupported.Length > 0)
        {
            parts.Add(UiText.Format("drive.unsupported", ("names", string.Join(", ", unsupported))));
        }

        if (websiteOnly.Length > 0)
        {
            parts.Add(UiText.Format("drive.website-only", ("names", string.Join(", ", websiteOnly))));
        }

        return parts.Count > 0 ? string.Join(' ', parts) : null;
    }

    /// <summary>
    /// What there is to say about a library besides that it syncs. These lines go away by themselves. Null when there
    /// is nothing, or when the person is asked about it elsewhere.
    /// </summary>
    public static string? Notice(LibraryState library) => library.Trouble switch
    {
        LibraryTrouble.NoSpace => UiText.Format("library.no-space", ("name", Place(library.Name))),
        LibraryTrouble.NotAllowed when library.LibraryId.Length == 0 => UiText.Format("library.not-made", ("name", Place(library.Name))),
        LibraryTrouble.NotAllowed => UiText.Format("library.not-allowed", ("name", Place(library.Name))),
        LibraryTrouble.Damaged => UiText.Format("library.damaged", ("name", Place(library.Name))),
        LibraryTrouble.Gone => UiText.Get("library.gone"),
        LibraryTrouble.WebsiteOnly => UiText.Format("library.website-only", ("name", Place(library.Name))),
        LibraryTrouble.LeftBehind => UiText.Format("library.left-behind", ("name", Place(library.Name))),
        LibraryTrouble.DiskFull => UiText.Format("folder.disk-full", ("name", Place(library.Name))),
        LibraryTrouble.Other => UiText.Format("library.trouble", ("name", Place(library.Name))),
        _ when library.NotAllowed > 0 => UiText.Plural("library.kept", library.NotAllowed, ("name", Place(library.Name))),
        _ when library.NotDownloaded > 0 => UiText.Plural("library.not-downloaded", library.NotDownloaded, ("name", Place(library.Name))),
        _ when library.Waiting > 0 => UiText.Plural("library.waiting", library.Waiting, ("name", Place(library.Name))),
        _ => null,
    };

    /// <summary>A place with forward slashes as the app shows it, such as "Shared with me \u203A Jane Smith \u203A Documents".</summary>
    public static string Place(string path) => path.Replace("/", " \u203A ", StringComparison.Ordinal);

    /// <summary>Where on the server a synced folder's files are, such as "Documents \u203A Letters".</summary>
    /// <param name="library">The library's name.</param>
    /// <param name="path">The folder in it, with forward slashes. Empty for all of it.</param>
    public static string CloudPlace(string library, string path) =>
        string.Join(" \u203A ", path.Split('/', StringSplitOptions.RemoveEmptyEntries).Prepend(library));

    /// <summary>Why a folder of this computer cannot be synced, and what to do about it.</summary>
    public static string FolderProblem(FolderProblem problem) => UiText.Get(problem switch
    {
        SeafileSync.Folders.FolderProblem.Missing => "place.missing",
        SeafileSync.Folders.FolderProblem.NotFixed => "folder.not-fixed",
        SeafileSync.Folders.FolderProblem.WrongFormat => "folder.wrong-format",
        SeafileSync.Folders.FolderProblem.InCloud => "folder.in-cloud",
        SeafileSync.Folders.FolderProblem.InOfficialProgram => "folder.in-official",
        SeafileSync.Folders.FolderProblem.AlreadySynced => "folder.already",
        SeafileSync.Folders.FolderProblem.HoldsDrives => "folder.holds-drives",
        SeafileSync.Folders.FolderProblem.NotPersonal => "folder.not-personal",
        _ => "folder.not-allowed",
    });

    /// <summary>Why a drive is not shown, and what to do about it.</summary>
    public static string Obstacle(DriveObstacle obstacle) =>
        UiText.Format(
            obstacle.Kind switch
            {
                DriveObstacleKind.DiskMissing => "drive.disk-missing",
                DriveObstacleKind.InTheWay => "drive.in-the-way",
                DriveObstacleKind.Moved => "drive.moved",
                _ => "drive.refused",
            },
            ("folder", obstacle.Folder));

    /// <summary>Why drives cannot be in the folder that was chosen.</summary>
    public static string PlaceProblem(PlaceProblem problem) => UiText.Get(problem switch
    {
        CloudDrives.PlaceProblem.Missing => "place.missing",
        CloudDrives.PlaceProblem.NotFixed => "place.not-fixed",
        CloudDrives.PlaceProblem.WrongFormat => "place.wrong-format",
        CloudDrives.PlaceProblem.InOtherCloud => "place.other-cloud",
        CloudDrives.PlaceProblem.InSyncedFolder => "place.synced",
        _ => "place.not-allowed",
    });

    /// <summary>What went wrong while signing in, and what to do about it.</summary>
    public static string SignInProblem(SeafileError error) => UiText.Get(error switch
    {
        SeafileError.SignInRejected => "sign-in.rejected",
        SeafileError.TwoFactorRequired => "sign-in.code-needed",
        SeafileError.Offline => "sign-in.offline",
        SeafileError.NotSecure => "sign-in.not-secure",
        SeafileError.Busy => "sign-in.busy",
        SeafileError.ServerFault => "sign-in.server-fault",
        _ => "sign-in.not-seafile",
    });

    /// <summary>What is wrong with an account as a whole. Null when there is nothing to say.</summary>
    public static string? Problem(AccountSession session) =>
        (session.IsNotSecure ? UiText.Get("account.not-secure") : Problem(session.Status)) ?? (session.IsDiskShort ? UiText.Get("account.disk-full") : null);

    /// <summary>What a status means for the person. Null when there is nothing to say.</summary>
    private static string? Problem(DrivesStatus status) => status switch
    {
        DrivesStatus.Offline => UiText.Get("account.offline"),
        DrivesStatus.SignedOut => UiText.Get("account.signed-out"),
        _ => null,
    };
}

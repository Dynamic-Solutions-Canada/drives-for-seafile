using WinUIAppKit.Theming;
using WinUIAppKit.Windowing;

namespace DrivesForSeafile.Classes;

/// <summary>
/// User settings, saved as settings.json by <see cref="SettingsManager"/>. The kit's store owns the file's
/// <c>SchemaVersion</c>; never declare one here. Accounts are not in it: see <see cref="Services.AccountStore"/>.
/// </summary>
public sealed class UserSettings
{
    public AppThemeChoice AppTheme { get; set; }

    /// <summary>Interface language identity (for example "fr-CA"), or null to follow Windows.</summary>
    public string? Language { get; set; }

    /// <summary>Start at sign-in. Registered once on first run; afterwards Windows' own state is the truth.</summary>
    public bool Startup { get; set; } = true;

    /// <summary>
    /// Until when syncing is paused, or null when it is not. The latest date there is means until the person resumes it. Kept
    /// so that restarting the PC does not end a pause.
    /// </summary>
    public DateTimeOffset? PausedUntil { get; set; }

    /// <summary>
    /// Whether to go on by itself while the connection to the internet costs by use, as over a phone. Files that are opened
    /// always download.
    /// </summary>
    public bool SyncOnMeteredConnections { get; set; }

    /// <summary>Whether to send shortcuts to programs from a synced desktop. On another PC the program is often missing.</summary>
    public bool SyncProgramShortcuts { get; set; }

    /// <summary>Whether to send files that end in .tmp.</summary>
    public bool SyncTemporaryFiles { get; set; }

    /// <summary>Last normal position and size of the window.</summary>
    public WindowPlacement? Window { get; set; }
}

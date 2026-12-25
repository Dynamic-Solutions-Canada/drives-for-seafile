using System.IO;
using System.Text.Json.Nodes;
using WinUIAppKit;
using WinUIAppKit.Localization;
using WinUIAppKit.Settings;
using WinUIAppKit.Theming;

namespace DrivesForSeafile.Classes;

/// <summary>
/// The app's settings: settings.json in its data folder, loaded and saved by the kit's versioned
/// <see cref="JsonSettingsStore{T}"/> (CONF-3). Edits apply and save immediately.
/// </summary>
public static class SettingsManager
{
    /// <summary>Folder name under %AppData% for settings, accounts and logs.</summary>
    public const string DataFolderName = "DrivesForSeafile";

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    /// <summary>Upgrades for older settings files, one step per schema version. None yet.</summary>
    private static readonly IReadOnlyList<Action<JsonObject>> Upgrades = [];

    private static readonly JsonSettingsStore<UserSettings> Store = new(Path.Combine(DataDirectory, "settings.json"), Upgrades);

    /// <summary>The load result of an unreadable file, until the Settings page tells the person (CONF-2).</summary>
    private static SettingsLoadResult<UserSettings>? _pendingResetNotice;

    /// <summary>Where the app keeps its files.</summary>
    public static string DataDirectory => AppEnvironment.DataDirectory(DataFolderName);

    /// <summary>The loaded settings. Valid after <see cref="Restore"/>; replaced by <see cref="Reset"/>.</summary>
    public static UserSettings Current { get; private set; } = new();

    /// <summary>True when no settings file existed at launch.</summary>
    public static bool IsFirstRun { get; private set; }

    public static bool NeedsResetNotice => _pendingResetNotice is not null;

    /// <summary>Hands the pending notice to the page that shows it, once. Null when there is none.</summary>
    public static SettingsLoadResult<UserSettings>? TakeResetNotice()
    {
        SettingsLoadResult<UserSettings>? notice = _pendingResetNotice;
        _pendingResetNotice = null;
        return notice;
    }

    /// <summary>Loads the settings and applies the saved theme. Never throws.</summary>
    public static void Restore()
    {
        SettingsLoadResult<UserSettings> result = Store.Load();
        Current = result.Settings;
        IsFirstRun = result.Outcome == SettingsLoadOutcome.FirstRun;
        _pendingResetNotice = result.NeedsResetNotice ? result : null;
        Logger.Info("Settings: {Outcome} (file schema {FileVersion})", result.Outcome, result.FileSchemaVersion?.ToString() ?? "none");
        AppTheme.Set(Current.AppTheme);
    }

    /// <summary>"Reset settings" (CONF-4). The store keeps the current file; accounts and their drives are not touched.</summary>
    public static void Reset()
    {
        Current = Store.Reset().Settings;
        AppTheme.Set(Current.AppTheme);
        UiText.SetOverride(Current.Language);
    }

    /// <summary>Changes one or more settings and saves them.</summary>
    public static void Change(Action<UserSettings> change)
    {
        change(Current);
        Save();
    }

    /// <summary>Saves the settings. Failures are logged by the store, never thrown.</summary>
    public static void Save() => Store.Save(Current);
}

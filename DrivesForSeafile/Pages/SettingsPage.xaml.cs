using CloudDrives;
using DrivesForSeafile.Classes;
using DrivesForSeafile.Controls;
using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIAppKit.Localization;
using Microsoft.Windows.Storage.Pickers;
using WinUIAppKit.Settings;
using WinUIAppKit.Windowing;

namespace DrivesForSeafile.Pages;

/// <summary>
/// App-wide settings. The rows are the kit's (UI-4); this page saves what they report. Edits apply and save immediately.
/// </summary>
public sealed partial class SettingsPage : Page
{
    private readonly AccountService _accounts = MainWindow.Accounts;

    public SettingsPage()
    {
        InitializeComponent();
        ShowDrives();

        StartupRow.Registration = MainWindow.Startup;
        StartupRow.StatusChanged += isOn => SettingsManager.Change(settings => settings.Startup = isOn);
        LanguageRow.ChoiceChanged += identity => SettingsManager.Change(settings => settings.Language = identity);
        ThemeRow.ChoiceChanged += choice => SettingsManager.Change(settings => settings.AppTheme = choice);

        Bind(MeteredSwitch, SettingsManager.Current.SyncOnMeteredConnections, (settings, isOn) => settings.SyncOnMeteredConnections = isOn);
        Bind(ShortcutsSwitch, SettingsManager.Current.SyncProgramShortcuts, (settings, isOn) => settings.SyncProgramShortcuts = isOn);
        Bind(TemporarySwitch, SettingsManager.Current.SyncTemporaryFiles, (settings, isOn) => settings.SyncTemporaryFiles = isOn);

        // Read once the page is shown, because the page can be built while the window is being created.
        Loaded += (_, _) => ResetRow.Window = SettingsWindow.Instance;
        ResetRow.ResetAsync = () =>
        {
            SettingsManager.Reset();
            _accounts.PauseUntil(null);
            _accounts.ApplyPreferences();
            return Task.CompletedTask;
        };
        ResetRow.KeptNote = () => UiText.Get("settings.reset-kept");
        ResetRow.ResetCompleted += SettingsWindow.ReloadSettingsPage;

        if (SettingsManager.TakeResetNotice() is { } notice)
        {
            NoticeHost.Content = SettingsResetNotice.Create(notice.BackupPath);
        }
    }

    /// <summary>Has a switch show a setting about syncing, and every account follow it once the person changes it.</summary>
    private void Bind(ToggleSwitch row, bool isOn, Action<UserSettings, bool> change)
    {
        row.IsOn = isOn;
        row.Toggled += (_, _) =>
        {
            SettingsManager.Change(settings => change(settings, row.IsOn));
            _accounts.ApplyPreferences();
        };
    }

    private void ShowDrives()
    {
        PlaceText.Text = AccountSession.DrivesFolderIn(_accounts.DrivesPlace);
        RemoveButton.IsEnabled = _accounts.Sessions.Count > 0;
    }

    /// <summary>Has the person choose another folder for the drives, and moves them there.</summary>
    private async void ChangePlace_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsWindow.Instance is not { } window || await new FolderPicker(window.AppWindow.Id).PickSingleFolderAsync() is not { } picked)
        {
            return;
        }

        if (string.Equals(picked.Path, _accounts.DrivesPlace, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        IReadOnlyList<string> synced = _accounts.SyncedFolders;
        PlaceProblem problem = await Task.Run(() => DrivePlace.FindProblem(picked.Path, synced));

        if (problem != PlaceProblem.None)
        {
            if (await ConfirmDialog.ConfirmAsync(window, UiText.Get("place.refused"), AccountText.PlaceProblem(problem), UiText.Get("place.choose-another")))
            {
                ChangePlace_Click(sender, e);
            }

            return;
        }

        bool isAgreed = _accounts.Sessions.Count == 0 || await ConfirmDialog.ConfirmAsync(
            window,
            UiText.Get("place.move-title"),
            UiText.Format("place.move-text", ("folder", AccountSession.DrivesFolderIn(picked.Path))),
            UiText.Get("place.move"));

        if (isAgreed)
        {
            await WorkAsync(async () =>
            {
                IReadOnlyList<string> left = await _accounts.MoveDrivesAsync(picked.Path);

                if (left.Count > 0)
                {
                    await ConfirmDialog.ConfirmAsync(
                        window,
                        UiText.Get("place.stayed-title"),
                        UiText.Format("place.stayed", ("folders", string.Join('\n', left))),
                        UiText.Get("place.stayed-ok"),
                        UiText.Get("removal.left-close"));
                }
            });
        }
    }

    /// <summary>
    /// Takes everything of the app away, for uninstalling it. Windows gives an app no chance to ask anything while it is
    /// being uninstalled, so this has to come first.
    /// </summary>
    private async void RemoveDrives_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsWindow.Instance is not { } window
            || await RemovalDialog.AskAsync(window, UiText.Get("uninstall.question"), UiText.Get("uninstall.text"), UiText.Get("uninstall.confirm")) is not { } keepDownloaded)
        {
            return;
        }

        await WorkAsync(async () =>
        {
            await RemovalDialog.TellWhatIsLeftAsync(window, await _accounts.RemoveAllAsync(keepDownloaded));

            if (await ConfirmDialog.ConfirmAsync(window, UiText.Get("uninstall.done-title"), UiText.Get("uninstall.done"), UiText.Get("uninstall.open"), UiText.Get("removal.left-close")))
            {
                await global::Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:appsfeatures"));
            }
        });
    }

    /// <summary>Does something that takes the drives away for a while, during which nothing else here can be chosen.</summary>
    private async Task WorkAsync(Func<Task> work)
    {
        DrivesPanel.IsHitTestVisible = false;
        Progress.Visibility = Visibility.Visible;

        try
        {
            await work();
        }
        finally
        {
            DrivesPanel.IsHitTestVisible = true;
            Progress.Visibility = Visibility.Collapsed;
            ShowDrives();
        }
    }
}

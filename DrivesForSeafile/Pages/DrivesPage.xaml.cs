using DrivesForSeafile.Classes;
using DrivesForSeafile.Controls;
using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIAppKit.Localization;

namespace DrivesForSeafile.Pages;

/// <summary>The accounts, each with its drives and a switch for every one.</summary>
public sealed partial class DrivesPage : Page, ILivePage
{
    private readonly AccountService _accounts = MainWindow.Accounts;

    public DrivesPage()
    {
        InitializeComponent();
        Refresh();
        _accounts.Changed += Refresh;
        UiText.Changed += Refresh;
        Unloaded += (_, _) => Detach();
    }

    /// <inheritdoc/>
    public void Detach()
    {
        _accounts.Changed -= Refresh;
        UiText.Changed -= Refresh;
    }

    /// <summary>
    /// Brings the sections up to date. A section stays the same object for as long as its account is listed, so that a
    /// switch being used keeps the focus.
    /// </summary>
    private void Refresh()
    {
        AccountSection[] current = [.. AccountsPanel.Children.OfType<AccountSection>()];

        foreach (AccountSection gone in current.Where(section => !_accounts.Sessions.Contains(section.Session)))
        {
            AccountsPanel.Children.Remove(gone);
        }

        foreach (AccountSession session in _accounts.Sessions)
        {
            if (current.FirstOrDefault(section => section.Session == session) is { } shown)
            {
                shown.Refresh();
            }
            else
            {
                AccountsPanel.Children.Add(new AccountSection(session, _accounts));
            }
        }

        Show(PauseBar, AccountService.PausedUntil is null ? null : AccountText.Paused());
        Show(MeteredBar, _accounts.IsKeptFromConnection ? UiText.Get("status.metered-note") : null);

        IReadOnlyList<string> unopened = _accounts.Unopened;
        Show(UnopenedBar, unopened.Count == 0 ? null : UiText.Format("account.not-opened", ("names", string.Join(", ", unopened))));

        bool isEmpty = _accounts.Sessions.Count == 0 && unopened.Count == 0;
        WelcomeCard.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        Welcome.Say(
            UiText.Get(_accounts.IsUnreadable ? "welcome.unreadable-title" : "welcome.title"),
            UiText.Get(_accounts.IsUnreadable ? "welcome.unreadable" : "welcome.text"));
    }

    /// <summary>Shows a bar with a message, or hides it when there is none.</summary>
    private static void Show(InfoBar bar, string? message)
    {
        bar.Message = message ?? string.Empty;
        bar.IsOpen = message is not null;
        bar.Visibility = message is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Turns on the setting of the same name.</summary>
    private void UseMetered_Click(object sender, RoutedEventArgs e)
    {
        SettingsManager.Change(settings => settings.SyncOnMeteredConnections = true);
        _accounts.ApplyPreferences();
    }

    private void Resume_Click(object sender, RoutedEventArgs e) => _accounts.PauseUntil(null);

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsWindow.Instance is { } window)
        {
            await SignInDialog.AddAccountAsync(window, _accounts);
        }
    }
}

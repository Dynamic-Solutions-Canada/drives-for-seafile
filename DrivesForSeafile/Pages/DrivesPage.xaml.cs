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

        bool isPaused = AccountService.PausedUntil is not null;
        PauseBar.Message = isPaused ? AccountText.Paused() : string.Empty;
        PauseBar.IsOpen = isPaused;
        PauseBar.Visibility = isPaused ? Visibility.Visible : Visibility.Collapsed;

        bool isEmpty = _accounts.Sessions.Count == 0;
        WelcomeCard.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        Welcome.Say(
            UiText.Get(_accounts.IsUnreadable ? "welcome.unreadable-title" : "welcome.title"),
            UiText.Get(_accounts.IsUnreadable ? "welcome.unreadable" : "welcome.text"));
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

using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SeafileSync.Http;
using WinUIAppKit.Localization;

namespace DrivesForSeafile.Controls;

/// <summary>
/// Asks for a server, a name and a password, and signs in. It stays open with the reason when that fails, so nothing
/// typed is lost.
/// </summary>
internal sealed class SignInDialog
{
    /// <summary>One at a time: WinUI allows no second dialog in a window.</summary>
    private static bool _isOpen;

    private readonly AccountService _accounts;
    private readonly AccountSession? _existing;
    private readonly ContentDialog _dialog;
    private readonly TextBox _server = new() { PlaceholderText = "https://files.example.com", IsSpellCheckEnabled = false };
    private readonly TextBox _user = new() { IsSpellCheckEnabled = false };
    private readonly PasswordBox _password = new();
    private readonly TextBox _code = new() { Visibility = Visibility.Collapsed, MaxLength = 12, IsSpellCheckEnabled = false };
    private readonly TextBox _suffix = new() { MaxLength = 40 };
    private readonly InfoBar _message = new() { IsClosable = false, IsOpen = false };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed };

    /// <summary>Stops a sign-in that is still going on when the dialog goes away, so that no account appears afterwards.</summary>
    private readonly CancellationTokenSource _cancellation = new();

    /// <summary>What the person most likely has to change after a failure. Gets the focus then.</summary>
    private Control _toCorrect;

    private SignInDialog(FrameworkElement root, AccountService accounts, AccountSession? existing)
    {
        _accounts = accounts;
        _existing = existing;
        _toCorrect = _password;
        _server.Header = UiText.Get("sign-in.server");
        _user.Header = UiText.Get("sign-in.user");
        _password.Header = UiText.Get("sign-in.password");
        _code.Header = UiText.Get("sign-in.code");
        _suffix.Header = UiText.Get("sign-in.suffix");
        // As a text of its own, because a plain description is cut off at the end of the line.
        _suffix.Description = new TextBlock { Text = UiText.Get("sign-in.suffix-note"), TextWrapping = TextWrapping.Wrap };
        _suffix.Visibility = existing is null && accounts.Sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (existing is not null)
        {
            _server.Text = existing.Saved.Server;
            _user.Text = existing.Saved.User;
            _server.IsEnabled = false;
            _user.IsEnabled = false;
        }

        _dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            RequestedTheme = root.ActualTheme,
            Title = UiText.Get(existing is null ? "account.add" : "account.sign-in-again"),
            PrimaryButtonText = UiText.Get("sign-in.button"),
            CloseButtonText = UiText.Get("kit.dialog.cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = new StackPanel { Width = 380, Spacing = 12, Children = { _message, _server, _user, _password, _code, _suffix, _progress } },
        };
        _dialog.PrimaryButtonClick += OnSignIn;
        _dialog.CloseButtonClick += (_, _) => _cancellation.Cancel();
    }

    public static Task AddAccountAsync(Window window, AccountService accounts) => ShowAsync(window, accounts, null);

    public static Task SignInAgainAsync(Window window, AccountService accounts, AccountSession existing) => ShowAsync(window, accounts, existing);

    private static async Task ShowAsync(Window window, AccountService accounts, AccountSession? existing)
    {
        if (_isOpen || window.Content is not FrameworkElement { XamlRoot: not null } root)
        {
            return;
        }

        SignInDialog signIn = new(root, accounts, existing);
        void OnWindowClosed(object sender, WindowEventArgs args)
        {
            signIn._cancellation.Cancel();
            signIn._dialog.Hide();
        }

        window.Closed += OnWindowClosed;
        _isOpen = true;

        try
        {
            await signIn._dialog.ShowAsync();
        }
        finally
        {
            signIn._cancellation.Cancel();
            _isOpen = false;
            window.Closed -= OnWindowClosed;
        }
    }

    private async void OnSignIn(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // The button closes the dialog unless told otherwise before this method first waits.
        ContentDialogButtonClickDeferral deferral = args.GetDeferral();
        SetBusy(true);

        try
        {
            args.Cancel = !await TrySignInAsync();
        }
        finally
        {
            SetBusy(false);
            deferral.Complete();
        }

        if (args.Cancel)
        {
            _toCorrect.Focus(FocusState.Programmatic);
        }
    }

    /// <returns>True when signed in, false when the dialog should stay open.</returns>
    private async Task<bool> TrySignInAsync()
    {
        if (!ServerAddress.TryParse(_server.Text, out Uri? server))
        {
            Show(InfoBarSeverity.Error, UiText.Get("sign-in.bad-address"));
            _toCorrect = _server;
            return false;
        }

        if (_user.Text.Trim().Length == 0 || _password.Password.Length == 0)
        {
            Show(InfoBarSeverity.Error, UiText.Get("sign-in.incomplete"));
            _toCorrect = _user.Text.Trim().Length == 0 ? _user : _password;
            return false;
        }

        if (_existing is null && _accounts.IsListed(server, _user.Text.Trim()))
        {
            return ShowListed();
        }

        try
        {
            string? code = _code.Visibility == Visibility.Visible ? _code.Text : null;

            if (_existing is null)
            {
                string suffix = _suffix.Text.Trim();

                switch (await _accounts.AddAsync(server, _user.Text.Trim(), _password.Password, code, suffix.Length > 0 ? suffix : server.Host, _cancellation.Token))
                {
                    case AddedAccount.Listed:
                        return ShowListed();
                    case AddedAccount.NotSaved:
                        Show(InfoBarSeverity.Error, UiText.Get("sign-in.not-saved"));
                        return false;
                }
            }
            else
            {
                await _accounts.SignInAgainAsync(_existing, _password.Password, code, _cancellation.Token);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            // The person closed the dialog, so there is nothing to keep it open for.
            return true;
        }
        catch (SeafileException e)
        {
            NLog.LogManager.GetCurrentClassLogger().Info("Signing in failed: {0} {1}", e.Error, e.Message);
            ShowFailure(e.Error);
            return false;
        }
    }

    /// <summary>Says that the account is in the app already.</summary>
    /// <returns>False, because the dialog stays open.</returns>
    private bool ShowListed()
    {
        Show(InfoBarSeverity.Error, UiText.Get("sign-in.listed"));
        _toCorrect = _user;
        return false;
    }

    private void ShowFailure(SeafileError error)
    {
        if (error != SeafileError.TwoFactorRequired)
        {
            Show(InfoBarSeverity.Error, AccountText.SignInProblem(error));
            _toCorrect = error == SeafileError.SignInRejected || _existing is not null ? _password : _server;
            return;
        }

        // The server answers the same whether no code was given or a wrong one.
        bool wasAsked = _code.Visibility == Visibility.Visible;
        _code.Visibility = Visibility.Visible;
        _toCorrect = _code;

        if (wasAsked)
        {
            Show(InfoBarSeverity.Error, UiText.Get("sign-in.code-wrong"));
        }
        else
        {
            Show(InfoBarSeverity.Informational, AccountText.SignInProblem(error));
        }
    }

    private void Show(InfoBarSeverity severity, string text)
    {
        _message.Severity = severity;
        _message.Message = text;
        _message.IsOpen = true;
    }

    private void SetBusy(bool isBusy)
    {
        _progress.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        _dialog.IsPrimaryButtonEnabled = !isBusy;
    }
}

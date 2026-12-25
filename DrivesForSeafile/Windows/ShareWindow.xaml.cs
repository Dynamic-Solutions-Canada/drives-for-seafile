using System.Globalization;
using System.Runtime.InteropServices;
using CloudDrives;
using DrivesForSeafile.Classes;
using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SeafileSync.Http;
using SeafileSync.Web;
using WinUIAppKit.Localization;
using WinUIAppKit.Windowing;
using global::Windows.ApplicationModel.DataTransfer;

namespace DrivesForSeafile.Windows;

/// <summary>
/// Makes a link to a file, a folder or a library, or shows the one there is. Opened from Explorer's menu, one at a time.
/// </summary>
public sealed partial class ShareWindow : Window
{
    private static ShareWindow? _instance;

    private readonly ItemClient _server;
    private readonly DriveItem _item;

    /// <summary>The link the server has. It can have expired, and is replaced then.</summary>
    private ShareLink? _link;

    private ShareWindow(ItemClient server, DriveItem item)
    {
        InitializeComponent();
        _server = server;
        _item = item;
        Title = UiText.Format("share.title", ("name", item.Name));
        Caption.Title = AboutContent.ProductName;
        NameText.Text = Title;
        WarningText.Text = UiText.Get(item.IsFolder ? "share.warning-folder" : "share.warning");
        WindowChrome.SetUpSettingsWindow(this, Caption, App.IconPath, null, defaultWidthDip: 500, defaultHeightDip: 560, minWidthDip: 380, minHeightDip: 320);
        Closed += (_, _) => _instance = _instance == this ? null : _instance;
    }

    /// <summary>Opens the window for an item. One that is open for another is closed.</summary>
    /// <param name="server">Asks the item's server.</param>
    /// <param name="item">What to share. Its server has to know it already.</param>
    internal static void Show(ItemClient server, DriveItem item)
    {
        _instance?.Close();
        _instance = new ShareWindow(server, item);
        WindowChrome.BringToFront(_instance);
        _ = _instance.OpenAsync();
    }

    private void Password_Click(object sender, RoutedEventArgs e) => ShowField(PasswordBox, PasswordCheck.IsChecked == true);

    private void End_Click(object sender, RoutedEventArgs e) => ShowField(DaysBox, EndCheck.IsChecked == true);

    /// <summary>Shows a field once its box is ticked, ready for typing, or hides it.</summary>
    private static void ShowField(Control field, bool isWanted)
    {
        field.Visibility = isWanted ? Visibility.Visible : Visibility.Collapsed;

        if (isWanted)
        {
            field.Focus(FocusState.Programmatic);
        }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        string? password = PasswordCheck.IsChecked == true ? PasswordBox.Text : null;

        // A box that was ticked and left empty must not make a link that is open to everybody.
        if (password is { Length: 0 })
        {
            Say(InfoBarSeverity.Error, UiText.Get("share.password-missing"));
            PasswordBox.Focus(FocusState.Programmatic);
            return;
        }

        if (EndCheck.IsChecked == true && double.IsNaN(DaysBox.Value))
        {
            Say(InfoBarSeverity.Error, UiText.Get("share.days-missing"));
            DaysBox.Focus(FocusState.Programmatic);
            return;
        }

        await RunAsync(() => CreateAsync(password, EndCheck.IsChecked == true ? (int)DaysBox.Value : null));
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => Copy();

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (await ConfirmDialog.ConfirmAsync(this, UiText.Get("share.stop-title"), UiText.Get("share.stop-text"), UiText.Get("share.stop")))
        {
            await RunAsync(async () =>
            {
                if (_link is { } link)
                {
                    await _server.EndLinkAsync(link);
                }

                _link = null;
                Say(InfoBarSeverity.Success, UiText.Get("share.stopped"));
            });
        }
    }

    /// <summary>Shows what the server has. If that cannot be found out, neither part of the window would be true.</summary>
    private async Task OpenAsync()
    {
        if (await TryAsync(FindAsync))
        {
            ShowLink();
        }
    }

    private async Task FindAsync() => _link = await _server.FindLinkAsync(_item.LibraryId, _item.Path, _item.IsFolder);

    /// <summary>
    /// Makes the link and copies it. Looks first whether one was made meanwhile, on the website or another computer: the server
    /// allows one only, and that one stays as it is.
    /// </summary>
    private async Task CreateAsync(string? password, int? days)
    {
        await FindAsync();

        if (_link is { IsExpired: false })
        {
            Say(InfoBarSeverity.Warning, UiText.Get("share.exists"));
            return;
        }

        if (_link is { } expired)
        {
            await _server.EndLinkAsync(expired);
        }

        _link = null;
        _link = await _server.CreateLinkAsync(_item.LibraryId, _item.Path, _item.IsFolder, password, days);
        Copy();
    }

    /// <summary>Does something on the server, and shows how things are afterwards.</summary>
    private async Task RunAsync(Func<Task> action)
    {
        await TryAsync(action);
        ShowLink();
    }

    /// <summary>Does something that asks the server. Nothing else can be chosen meanwhile.</summary>
    /// <returns>False when it failed. The reason is shown then.</returns>
    private async Task<bool> TryAsync(Func<Task> action)
    {
        Progress.Visibility = Visibility.Visible;
        NewPanel.IsHitTestVisible = LinkPanel.IsHitTestVisible = CreateButton.IsEnabled = false;
        ShowMessage(false);

        try
        {
            await action();
            return true;
        }
        catch (SeafileException e)
        {
            NLog.LogManager.GetCurrentClassLogger().Info("Sharing failed: {0} {1}", e.Error, e.Message);
            Say(InfoBarSeverity.Error, Explain(e));
            return false;
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            NewPanel.IsHitTestVisible = LinkPanel.IsHitTestVisible = CreateButton.IsEnabled = true;
        }
    }

    private static string Explain(SeafileException failure) => failure switch
    {
        { IsTemporary: true } => UiText.Get("share.offline"),
        { Reason: { Length: > 0 } reason } => UiText.Format("share.server-says", ("reason", reason)),
        _ => UiText.Get("share.refused"),
    };

    private void ShowLink()
    {
        bool isShared = _link is { IsExpired: false };
        NewPanel.Visibility = isShared ? Visibility.Collapsed : Visibility.Visible;
        LinkPanel.Visibility = isShared ? Visibility.Visible : Visibility.Collapsed;

        if (_link is not { } link)
        {
            return;
        }

        if (link.IsExpired)
        {
            Say(InfoBarSeverity.Informational, UiText.Get("share.expired"));
            return;
        }

        AddressBox.Text = link.Address;
        string end = link.Expires is { } expires
            ? UiText.Format("share.ends", ("date", expires.ToLocalTime().ToString("f", CultureInfo.CurrentCulture)))
            : UiText.Get("share.endless");
        TermsText.Text = link.Password is { } password ? $"{UiText.Format("share.has-password", ("password", password))}\n{end}" : end;
    }

    private void Copy()
    {
        if (_link is not { } link)
        {
            return;
        }

        try
        {
            DataPackage text = new();
            text.SetText(link.Address);
            Clipboard.SetContent(text);

            // Without this it would be gone once the app ends.
            Clipboard.Flush();
            Say(InfoBarSeverity.Success, UiText.Get("share.copied"));
        }
        catch (COMException e)
        {
            // Another program is using the clipboard at this moment.
            NLog.LogManager.GetCurrentClassLogger().Info("A link could not be copied: {0}", e.Message);
            Say(InfoBarSeverity.Warning, UiText.Get("share.not-copied"));
        }
    }

    private void Say(InfoBarSeverity severity, string text)
    {
        Message.Severity = severity;
        Message.Message = text;
        ShowMessage(true);
    }

    /// <summary>Shows or hides the message. Closed but not hidden, it would still leave a gap.</summary>
    private void ShowMessage(bool isWanted)
    {
        Message.IsOpen = isWanted;
        Message.Visibility = isWanted ? Visibility.Visible : Visibility.Collapsed;
    }
}

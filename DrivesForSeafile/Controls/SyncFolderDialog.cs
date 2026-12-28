using CloudDrives;
using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SeafileSync.Drives;
using SeafileSync.Http;
using SeafileSync.Web;
using WinUIAppKit.Localization;

namespace DrivesForSeafile.Controls;

/// <summary>
/// Asks what a folder of this computer is to be synced with. A library of the same name is suggested, or a new one, so that
/// in most cases one click is enough.
/// </summary>
internal sealed class SyncFolderDialog
{
    /// <summary>One at a time: WinUI allows no second dialog in a window.</summary>
    private static bool _isOpen;

    private readonly ChosenFolder _folder;
    private readonly SavedFolder? _before;
    private readonly string _name;
    private readonly ContentDialog _dialog;
    private readonly ComboBox _account = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _library = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CloudFolderList _place = new();
    private readonly InfoBar _message = new() { IsClosable = false, IsOpen = false, Severity = InfoBarSeverity.Error };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed };

    private SyncFolderDialog(FrameworkElement root, AccountService accounts, ChosenFolder folder, (AccountSession Session, SavedFolder Folder)? before)
    {
        (_folder, _before) = (folder, before?.Folder);
        _name = System.IO.Path.GetFileName(folder.Folder);

        _account.Header = UiText.Get("sync-folder.account");
        _account.ItemsSource = accounts.Sessions.Where(session => before is null || session == before.Value.Session).Select(session => new AccountChoice(session)).ToArray();
        _account.Visibility = _account.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _account.SelectedIndex = 0;
        _library.Header = UiText.Get("sync-folder.library");
        AutomationProperties.SetAutomationId(_library, "SyncLibraryBox");
        _place.Failed += Show;

        _dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            RequestedTheme = root.ActualTheme,
            Title = UiText.Format("sync-folder.title", ("name", _name)),
            PrimaryButtonText = UiText.Get("sync-folder.start"),
            CloseButtonText = UiText.Get("kit.dialog.cancel"),
            DefaultButton = ContentDialogButton.Primary,
            Content = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Width = 420,
                    Spacing = 12,
                    Children =
                    {
                        _message,
                        new StackPanel { Children = { new TextBlock { Text = UiText.Get("sync-folder.here") }, PageText.Caption(folder.Folder) } },
                        _account,
                        _library,
                        _place,
                        PageText.Caption(UiText.Get("sync-folder.combined")),
                        _progress,
                    },
                },
            },
        };

        ListLibraries();
        _account.SelectionChanged += (_, _) => ListLibraries();
        _library.SelectionChanged += async (_, _) => await ShowPlaceAsync();
        _dialog.Opened += async (_, _) => await ShowPlaceAsync();
        _dialog.PrimaryButtonClick += OnStart;
    }

    private AccountSession Session => ((AccountChoice)_account.SelectedItem).Session;

    /// <summary>Asks, and starts syncing when the person agrees.</summary>
    /// <param name="window">The window to ask in.</param>
    /// <param name="accounts">The accounts to choose from.</param>
    /// <param name="folder">The folder of this computer, which was found fit for it.</param>
    /// <param name="before">How it is synced already, and by which account, when it needs another place. Null for a new one.</param>
    public static async Task ShowAsync(Window window, AccountService accounts, ChosenFolder folder, (AccountSession Session, SavedFolder Folder)? before)
    {
        if (_isOpen || accounts.Sessions.Count == 0 || window.Content is not FrameworkElement { XamlRoot: not null } root)
        {
            return;
        }

        SyncFolderDialog sync = new(root, accounts, folder, before);
        void OnWindowClosed(object sender, WindowEventArgs args) => sync._dialog.Hide();
        window.Closed += OnWindowClosed;
        _isOpen = true;

        try
        {
            await sync._dialog.ShowAsync();
        }
        finally
        {
            _isOpen = false;
            window.Closed -= OnWindowClosed;
        }
    }

    /// <summary>Why the server did not do something, in words.</summary>
    internal static string Reason(SeafileException e) => e.Error is SeafileError.Offline or SeafileError.Busy or SeafileError.ServerFault
        ? UiText.Get("sync-folder.offline")
        : e.Reason is { } reason ? UiText.Format("share.server-says", ("reason", reason)) : UiText.Get("sync-folder.refused");

    /// <summary>
    /// Lists the libraries that the account may change. The person's own of the same name is chosen, and if there is none, a
    /// new one.
    /// </summary>
    private void ListLibraries()
    {
        List<LibraryChoice> choices =
        [
            .. Session.Drives.SelectMany(drive => drive.Libraries
                .Where(library => library.IsSupported && library.CanWrite)
                .Select(library => new LibraryChoice(library, drive.Kind == DriveKind.Main ? AccountText.LibraryName(library) : $"{Session.LabelOf(drive)} \u203A {library.Name}"))),
        ];

        // Two people with the same name can share libraries with the same name.
        HashSet<string> repeated = [.. choices.GroupBy(choice => choice.Text).Where(alike => alike.Count() > 1).Select(alike => alike.Key)];
        choices = [.. choices.Select(choice => choice.Library is { Kind: LibraryKind.SharedWithMe } library && repeated.Contains(choice.Text)
            ? choice with { Text = AccountText.LibraryName(library, withAddress: true) }
            : choice)];

        bool isKnown = Session.Drives.Count > 0;
        LibraryChoice? same = choices.FirstOrDefault(choice => choice.Library is { Kind: LibraryKind.Mine } own && own.Name.Equals(_name, StringComparison.OrdinalIgnoreCase));

        // Nothing is made for as long as it is not known whether there is one already.
        if (same is null && isKnown)
        {
            same = new LibraryChoice(null, UiText.Format("sync-folder.new-library", ("name", _name)));
            choices.Insert(0, same);
        }

        _library.ItemsSource = choices;
        _library.SelectedItem = same;
        _dialog.IsPrimaryButtonEnabled = isKnown;
        Show(isKnown ? null : UiText.Get("sync-folder.no-libraries"));
    }

    private Task ShowPlaceAsync() => _place.ShowAsync(Session.Items, (_library.SelectedItem as LibraryChoice)?.Library);

    private async void OnStart(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // The button closes the dialog unless told otherwise before this method first waits.
        ContentDialogButtonClickDeferral deferral = args.GetDeferral();
        SetBusy(true);

        try
        {
            args.Cancel = !await TryStartAsync();
        }
        finally
        {
            SetBusy(false);
            deferral.Complete();
        }
    }

    /// <returns>True when the folder is synced now, false when the dialog should stay open.</returns>
    private async Task<bool> TryStartAsync()
    {
        if (_library.SelectedItem is not LibraryChoice choice)
        {
            return false;
        }

        // As they are now: the server can take a while to answer.
        AccountSession session = Session;
        string path = choice.Library is null ? string.Empty : _place.Path;

        try
        {
            string id = choice.Library?.Id ?? await session.CreateLibraryAsync(_name);
            session.AddFolder(new SavedFolder
            {
                Id = Guid.NewGuid().ToString("N"),
                Folder = _folder.Folder,
                Identity = _folder.Identity,
                UsualFolder = _folder.UsualFolder,
                LibraryId = id,
                LibraryName = choice.Library?.Name ?? _name,
                CloudPath = path,
            }, _before);
            return true;
        }
        catch (SeafileException e)
        {
            NLog.LogManager.GetCurrentClassLogger().Info("A library could not be made for a folder: {0} {1}", e.Error, e.Message);
            Show(Reason(e));
            return false;
        }
        catch (Exception e)
        {
            // For example because the account was signed out meanwhile. The dialog stays, and says that it did not work.
            NLog.LogManager.GetCurrentClassLogger().Warn(e, "A folder could not be synced");
            Show(UiText.Get("sync-folder.failed"));
            return false;
        }
    }

    private void Show(string? problem)
    {
        _message.Message = problem ?? string.Empty;
        _message.IsOpen = problem is not null;
    }

    private void SetBusy(bool isBusy)
    {
        _progress.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        _dialog.IsPrimaryButtonEnabled = !isBusy;
        _account.IsEnabled = !isBusy;
        _library.IsEnabled = !isBusy;
        _place.IsHitTestVisible = !isBusy;
    }

    private sealed record AccountChoice(AccountSession Session)
    {
        public override string ToString() => AccountText.Title(Session);
    }

    /// <param name="Library">The library, or null for a new one.</param>
    /// <param name="Text">What the list shows.</param>
    private sealed record LibraryChoice(Library? Library, string Text)
    {
        public override string ToString() => Text;
    }
}

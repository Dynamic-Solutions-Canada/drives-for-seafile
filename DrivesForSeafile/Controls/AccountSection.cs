using CloudDrives;
using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SeafileSync.Drives;
using WinUIAppKit;
using WinUIAppKit.Localization;
using WinUIAppKit.Windowing;

namespace DrivesForSeafile.Controls;

/// <summary>
/// One account on the drives page: its name, what is wrong or waits for an answer if anything does, and a row per drive.
/// </summary>
public sealed partial class AccountSection : StackPanel
{
    private readonly AccountService _accounts;
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap };
    private readonly InfoBar _problem = new() { IsClosable = false, Margin = new Thickness(0, 0, 0, 8) };
    private readonly StackPanel _questions = new() { Spacing = 8 };
    private readonly StackPanel _rows = new() { Spacing = 12 };
    private readonly HyperlinkButton _signOut = new() { Margin = new Thickness(-12, 4, 0, 0) };

    /// <summary>What the rows were built from. They are only rebuilt when this changes.</summary>
    private string _built = string.Empty;

    /// <summary>The same for the questions.</summary>
    private string _asked = string.Empty;

    public AccountSection(AccountSession session, AccountService accounts)
    {
        Session = session;
        _accounts = accounts;
        _title.Style = (Style)Application.Current.Resources["SectionHeaderStyle"];
        _signOut.Click += SignOut_Click;

        Children.Add(_title);
        Children.Add(_problem);
        Children.Add(_questions);
        Children.Add(new Border { Style = (Style)Application.Current.Resources["CardBorderStyle"], Child = _rows });
        Children.Add(_signOut);
        Refresh();
    }

    public AccountSession Session { get; }

    /// <summary>Shows the account as it is now.</summary>
    public void Refresh()
    {
        _title.Text = AccountText.Title(Session);
        _signOut.Content = UiText.Get("account.sign-out");
        ShowProblem();
        ShowQuestions();

        string wanted = string.Join('\n', Session.Drives.Select(drive =>
            $"{Session.LabelOf(drive)}|{AccountText.Remark(drive)}|{Session.IsOn(drive)}|{Session.IsShown(drive)}|{string.Join('|', Notices(drive))}")
            .Concat(Session.FindLeftOverFolders()));

        if (wanted != _built || _rows.Children.Count == 0)
        {
            _built = wanted;
            ShowDrives();
        }
    }

    private void ShowProblem()
    {
        string? problem = AccountText.Problem(Session);
        _problem.IsOpen = problem is not null;
        _problem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;

        if (problem is null)
        {
            return;
        }

        bool isSignedOut = Session.Status == DrivesStatus.SignedOut;
        _problem.Severity = isSignedOut ? InfoBarSeverity.Warning : InfoBarSeverity.Informational;
        _problem.Message = problem;
        Button action = new() { Content = UiText.Get(isSignedOut ? "account.sign-in-again" : "account.try-again") };
        action.Click += isSignedOut ? SignInAgain_Click : (_, _) => Session.Refresh();
        _problem.ActionButton = action;
    }

    /// <summary>
    /// Asks about every library in which very much was deleted here. The question stays until it is answered, and the
    /// server keeps the files until then.
    /// </summary>
    private void ShowQuestions()
    {
        LibraryState[] held = [.. Session.HeldDeletions.Where(library => !library.IsFolder)];
        string wanted = UiText.Locale + string.Join('\n', held.Select(library => $"{library.DriveKey}|{library.LibraryId}|{library.Name}"));

        if (wanted == _asked)
        {
            return;
        }

        _asked = wanted;
        _questions.Children.Clear();
        _questions.Margin = new Thickness(0, 0, 0, held.Length > 0 ? 8 : 0);

        foreach (LibraryState library in held)
        {
            _questions.Children.Add(QuestionBar.AskAboutDeletions(Session, library));
        }
    }

    /// <summary>What there is to say about a drive, each thing once even when it is true for all of its libraries.</summary>
    private IEnumerable<string> Notices(Drive drive)
    {
        IEnumerable<string> notices = Session.StatesIn(drive).Select(AccountText.Notice).OfType<string>().Distinct();

        if (Session.FindObstacle(drive) is { } obstacle)
        {
            return notices.Append(AccountText.Obstacle(obstacle));
        }

        return Session.FindLeftFolder(drive) is null || Session.IsOn(drive) ? notices : notices.Append(UiText.Get("drive.left"));
    }

    private void ShowDrives()
    {
        _rows.Children.Clear();

        if (Session.Drives.Count == 0)
        {
            _rows.Children.Add(PageText.Caption(UiText.Get(Session.Status == DrivesStatus.Connecting ? "account.loading" : "account.no-list")));
        }

        foreach (Drive drive in Session.Drives)
        {
            _rows.Children.Add(Row(drive));
        }

        foreach (string folder in Session.FindLeftOverFolders())
        {
            _rows.Children.Add(LeftOver(folder));
        }
    }

    /// <summary>Says that files are left in the folder of a drive the account does not have any more.</summary>
    private static InfoBar LeftOver(string folder)
    {
        Button show = new() { Content = UiText.Get("drive.open-left") };
        show.Click += (_, _) => AppEnvironment.OpenFolder(folder);
        return new InfoBar
        {
            IsOpen = true,
            IsClosable = false,
            Severity = InfoBarSeverity.Informational,
            Message = UiText.Format("drive.left-over", ("folder", folder)),
            ActionButton = show,
        };
    }

    /// <summary>A drive: its name in Explorer, what to know about it, a button that opens it, and its switch.</summary>
    private Grid Row(Drive drive)
    {
        string label = Session.LabelOf(drive);
        bool isOn = Session.IsOn(drive);

        Grid row = new() { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        StackPanel texts = new() { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });

        if (AccountText.Remark(drive) is { } remark)
        {
            texts.Children.Add(PageText.Caption(remark));
        }

        foreach (string notice in Notices(drive))
        {
            texts.Children.Add(PageText.Caption(notice));
        }

        row.Children.Add(texts);

        if (isOn && Session.IsShown(drive))
        {
            Button open = new() { Content = UiText.Get("drive.open"), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(open, UiText.Format("drive.open-name", ("name", label)));
            open.Click += (_, _) => Session.Open(drive);
            Grid.SetColumn(open, 1);
            row.Children.Add(open);
        }
        else if (FindFolderToShow(drive) is { } left)
        {
            Button show = new() { Content = UiText.Get("drive.open-left"), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(show, UiText.Format("drive.open-left-name", ("name", label)));
            show.Click += (_, _) => AppEnvironment.OpenFolder(left);
            Grid.SetColumn(show, 1);
            row.Children.Add(show);
        }

        ToggleSwitch toggle = new()
        {
            IsOn = isOn,
            OnContent = string.Empty,
            OffContent = string.Empty,
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(toggle, UiText.Format("drive.show-name", ("name", label)));
        toggle.Toggled += (_, _) => Session.SetOn(drive, toggle.IsOn);
        Grid.SetColumn(toggle, 2);
        row.Children.Add(toggle);
        return row;
    }

    /// <summary>The folder a drive is not shown from and that the person should look at. Null when there is none.</summary>
    private string? FindFolderToShow(Drive drive) => Session.FindObstacle(drive) switch
    {
        { Kind: DriveObstacleKind.InTheWay or DriveObstacleKind.Moved } obstacle => obstacle.Folder,
        not null => null,
        _ => Session.FindLeftFolder(drive),
    };

    private async void SignInAgain_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsWindow.Instance is { } window)
        {
            await SignInDialog.SignInAgainAsync(window, _accounts, Session);
        }
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        if (SettingsWindow.Instance is { } window
            && await RemovalDialog.AskAsync(
                window,
                UiText.Format("sign-out.title", ("name", AccountText.Title(Session))),
                UiText.Get("sign-out.text"),
                UiText.Get("account.sign-out")) is { } downloaded)
        {
            IsHitTestVisible = false;
            await RemovalDialog.TellWhatIsLeftAsync(window, await _accounts.RemoveAsync(Session, downloaded));
        }
    }
}

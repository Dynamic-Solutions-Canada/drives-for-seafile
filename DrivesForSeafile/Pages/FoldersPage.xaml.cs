using System.IO;
using CloudDrives;
using DrivesForSeafile.Controls;
using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using SeafileSync.Folders;
using WinUIAppKit;
using WinUIAppKit.Localization;
using WinUIAppKit.Windowing;

namespace DrivesForSeafile.Pages;

/// <summary>
/// The folders of this computer that are synced. The ones most people would choose are suggested, and any other can be added.
/// </summary>
public sealed partial class FoldersPage : Page, ILivePage
{
    private readonly AccountService _accounts = MainWindow.Accounts;

    /// <summary>What the page was built from. It is only rebuilt when this changes, so that a button keeps the focus.</summary>
    private string? _built;

    public FoldersPage()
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

    private void Refresh()
    {
        (AccountSession Session, SavedFolder Folder)[] synced =
        [
            .. _accounts.Sessions.SelectMany(session => session.Folders.Select(folder => (session, folder)))
                .OrderBy(entry => Path.GetFileName(entry.folder.Folder), StringComparer.CurrentCultureIgnoreCase),
        ];
        string[] suggested = [.. FindSuggested(synced.Select(entry => entry.Folder.Folder))];
        string wanted = string.Join('\n', synced.Select(entry => $"{entry.Folder}|{PlaceOf(entry.Session, entry.Folder)}|{Describe(entry.Session.StateOf(entry.Folder))}")
            .Concat(suggested)
            .Append($"{_accounts.Sessions.Count}|{UiText.Locale}"));

        if (wanted == _built)
        {
            return;
        }

        _built = wanted;
        bool hasAccount = _accounts.Sessions.Count > 0;
        ShowSynced(synced, hasAccount);
        ShowSuggested(hasAccount ? suggested : []);
        AddButton.IsEnabled = hasAccount;
    }

    /// <summary>Everything about a folder's state that the page shows.</summary>
    private static string? Describe(LibraryState? state) =>
        state is null ? null : $"{state.Trouble}|{state.HoldsDeletions}|{state.HoldsRemovals}|{NoticeAbout(state)}";

    private void ShowSynced((AccountSession Session, SavedFolder Folder)[] synced, bool hasAccount)
    {
        Rows.Children.Clear();
        Questions.Children.Clear();
        Nothing.Say(
            UiText.Get(hasAccount ? "folders.none-title" : "folders.no-account-title"),
            UiText.Get(hasAccount ? "folders.none" : "folders.no-account"));
        Nothing.Visibility = synced.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach ((AccountSession session, SavedFolder folder) in synced)
        {
            LibraryState? state = session.StateOf(folder);
            Rows.Children.Add(Row(session, folder, state));

            foreach (InfoBar question in state is null ? [] : QuestionsAbout(session, folder, state))
            {
                Questions.Children.Add(question);
            }
        }

        Questions.Margin = new Thickness(0, 0, 0, Questions.Children.Count > 0 ? 8 : 0);
    }

    private void ShowSuggested(string[] suggested)
    {
        SuggestedPanel.Visibility = suggested.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Suggested.Children.Clear();

        foreach (string folder in suggested)
        {
            Button sync = Button("folder.sync", "folder.sync-name", folder);
            sync.Click += async (_, _) => await AddAsync(folder);
            Suggested.Children.Add(Row(folder, [folder], sync));
        }
    }

    /// <summary>The usual folders that are on this computer and not synced yet.</summary>
    private static IEnumerable<string> FindSuggested(IEnumerable<string> synced)
    {
        HashSet<string> taken = new(synced, StringComparer.OrdinalIgnoreCase);
        return UsualFolders.All.Select(Environment.GetFolderPath).Where(folder => folder.Length > 0 && !taken.Contains(folder) && Directory.Exists(folder)).Distinct();
    }

    /// <summary>A synced folder: where it is, what it is synced with, how it is doing, and what can be done with it.</summary>
    private Grid Row(AccountSession session, SavedFolder folder, LibraryState? state)
    {
        string place = PlaceOf(session, folder);
        List<string> captions =
        [
            folder.Folder,
            _accounts.Sessions.Count > 1
                ? UiText.Format("folder.with-account", ("place", place), ("account", AccountText.Title(session)))
                : UiText.Format("folder.with", ("place", place)),
        ];

        if (state is not null && NoticeAbout(state) is { } notice)
        {
            captions.Add(notice);
        }

        Button open = Button("folder.open", "folder.open-name", folder.Folder);
        open.Click += (_, _) => AppEnvironment.OpenFolder(folder.Folder);
        open.IsEnabled = state?.Trouble != LibraryTrouble.FolderMissing;
        Button stop = Button("folder.stop", "folder.stop-name", folder.Folder);
        stop.Click += async (_, _) => await StopAsync(session, folder);
        return Row(folder.Folder, captions, open, stop);
    }

    private static Grid Row(string folder, IEnumerable<string> captions, params Button[] buttons)
    {
        Grid row = new() { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        StackPanel texts = new() { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = Path.GetFileName(folder), TextWrapping = TextWrapping.Wrap });

        foreach (string caption in captions)
        {
            texts.Children.Add(PageText.Caption(caption));
        }

        row.Children.Add(texts);

        foreach (Button button in buttons)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(button, row.ColumnDefinitions.Count - 1);
            row.Children.Add(button);
        }

        return row;
    }

    /// <summary>A button of a row, which a screen reader names together with the folder.</summary>
    private static Button Button(string text, string name, string folder)
    {
        Button button = new() { Content = UiText.Get(text), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, UiText.Format(name, ("name", Path.GetFileName(folder))));
        return button;
    }

    /// <summary>What there is to say about a folder. Null when there is nothing, or when it is a question.</summary>
    private static string? NoticeAbout(LibraryState state) => state.Trouble switch
    {
        LibraryTrouble.FolderMissing => UiText.Get("folder.missing"),
        LibraryTrouble.FolderReplaced or LibraryTrouble.FolderMoved or LibraryTrouble.CloudFolderGone or LibraryTrouble.Gone => null,
        LibraryTrouble.None when state.IsReadOnly => UiText.Get("folder.read-only"),
        _ => AccountText.Notice(state),
    };

    private IEnumerable<InfoBar> QuestionsAbout(AccountSession session, SavedFolder folder, LibraryState state)
    {
        if (state.HoldsDeletions)
        {
            yield return QuestionBar.AskAboutDeletions(session, state);
        }

        if (state.HoldsRemovals)
        {
            yield return QuestionBar.Ask(
                UiText.Format("folder.removals-title", ("name", state.Name)),
                UiText.Get("folder.removals"),
                (UiText.Get("folder.removals-keep"), () => QuestionBar.Try(session.KeepRemovedAsync(state))),
                (UiText.Get("folder.removals-allow"), () => QuestionBar.Do(() => session.AllowRemovals(state))));
        }

        if (state.Trouble == LibraryTrouble.FolderReplaced)
        {
            yield return QuestionBar.Ask(
                UiText.Format("folder.replaced-title", ("name", state.Name)),
                UiText.Get("folder.replaced"),
                (UiText.Get("folder.replaced-use"), () => QuestionBar.Try(UseReplacedAsync(session, folder))),
                (UiText.Get("folder.stop"), () => QuestionBar.Try(StopAsync(session, folder))));
        }

        if (state.Trouble == LibraryTrouble.FolderMoved)
        {
            yield return QuestionBar.Ask(
                UiText.Format("folder.moved-title", ("name", state.Name)),
                UiText.Get("folder.moved"),
                (UiText.Get("folder.stop"), () => QuestionBar.Try(StopAsync(session, folder))),
                (UiText.Get("folder.moved-keep"), () => QuestionBar.Do(() => KeepHere(session, folder))));
        }

        if (state.Trouble is LibraryTrouble.CloudFolderGone or LibraryTrouble.Gone)
        {
            yield return QuestionBar.Ask(
                UiText.Format("folder.cloud-gone-title", ("name", state.Name)),
                state.Trouble == LibraryTrouble.Gone ? UiText.Get("folder.gone") : UiText.Format("folder.cloud-gone", ("place", PlaceOf(session, folder))),
                (UiText.Get("folder.cloud-gone-choose"), () => QuestionBar.Try(AddAsync(folder.Folder, (session, folder)))),
                (UiText.Get("folder.stop"), () => QuestionBar.Try(StopAsync(session, folder))));
        }
    }

    /// <summary>What a folder is synced with, by the name the library has now.</summary>
    private static string PlaceOf(AccountSession session, SavedFolder folder)
    {
        string? name = session.Drives.SelectMany(drive => drive.Libraries).FirstOrDefault(library => library.Id == folder.LibraryId)?.Name;
        return AccountText.CloudPlace(name ?? folder.LibraryName, folder.CloudPath);
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (SettingsWindow.Instance is { } window && await new FolderPicker(window.AppWindow.Id).PickSingleFolderAsync() is { } picked)
            {
                await AddAsync(picked.Path);
            }
        }
        catch (Exception exception)
        {
            // Nothing was chosen then, and the page is still there to try again.
            NLog.LogManager.GetCurrentClassLogger().Warn(exception, "A folder could not be chosen");
        }
    }

    /// <summary>Has the person choose what to sync a folder with, if the folder is fit for it.</summary>
    /// <param name="folder">The folder of this computer.</param>
    /// <param name="before">How it is synced already, and by which account, when it needs another place. Null for a new one.</param>
    private async Task AddAsync(string folder, (AccountSession Session, SavedFolder Folder)? before = null)
    {
        if (SettingsWindow.Instance is not { } window || await LookAtAsync(window, folder, before is not null) is not { } chosen)
        {
            return;
        }

        await SyncFolderDialog.ShowAsync(window, _accounts, chosen, before);
    }

    /// <summary>
    /// Goes on with a folder although Windows no longer uses it as the person's Documents or the like. Both sides are compared
    /// afresh, so that nothing that was moved away meanwhile is deleted on the server.
    /// </summary>
    private static void KeepHere(AccountSession session, SavedFolder folder) =>
        session.AddFolder(folder with { Id = Guid.NewGuid().ToString("N"), UsualFolder = null }, folder);

    /// <summary>Goes on with the folder that is now in the place of the chosen one, as if it had just been added.</summary>
    private async Task UseReplacedAsync(AccountSession session, SavedFolder folder)
    {
        if (SettingsWindow.Instance is { } window && await LookAtAsync(window, folder.Folder, isSynced: true) is { } chosen)
        {
            session.AddFolder(folder with { Id = Guid.NewGuid().ToString("N"), Folder = chosen.Folder, Identity = chosen.Identity, UsualFolder = chosen.UsualFolder }, folder);
        }
    }

    /// <summary>Finds out whether a folder can be synced, and says why when it cannot.</summary>
    /// <returns>The folder, or null when it cannot be synced.</returns>
    private async Task<ChosenFolder?> LookAtAsync(Window window, string folder, bool isSynced)
    {
        ChosenFolder chosen = await _accounts.LookAtAsync(folder, isSynced);

        string name = Path.GetFileName(folder) is { Length: > 0 } last ? last : folder;

        if (chosen.Problem == FolderProblem.None)
        {
            return isSynced || chosen.OtherProgram is not { } program || await AcceptsOtherAsync(window, name, program) ? chosen : null;
        }

        if (await ConfirmDialog.ConfirmAsync(
            window,
            UiText.Format("folder.refused", ("name", name)),
            AccountText.FolderProblem(chosen.Problem),
            UiText.Get("folder.choose-another")))
        {
            Add_Click(this, new RoutedEventArgs());
        }

        return null;
    }

    /// <summary>Warns that another program syncs a folder too, and asks whether to go on regardless.</summary>
    private static Task<bool> AcceptsOtherAsync(Window window, string name, string program) => ConfirmDialog.ConfirmAsync(
        window,
        UiText.Format("folder.other-title", ("name", name), ("program", program)),
        UiText.Format("folder.other-text", ("program", program)),
        UiText.Get("folder.other-confirm"));

    private static async Task StopAsync(AccountSession session, SavedFolder folder)
    {
        if (SettingsWindow.Instance is { } window && await ConfirmDialog.ConfirmAsync(
            window,
            UiText.Format("folder.stop-title", ("name", Path.GetFileName(folder.Folder))),
            UiText.Get("folder.stop-text"),
            UiText.Get("folder.stop")))
        {
            session.RemoveFolder(folder);
        }
    }
}

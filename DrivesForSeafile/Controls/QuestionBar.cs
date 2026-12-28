using CloudDrives;
using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SeafileSync.Sync;
using WinUIAppKit.Localization;

namespace DrivesForSeafile.Controls;

/// <summary>Something the person has to decide. It stays on its page until they did, and nothing is lost meanwhile.</summary>
internal static class QuestionBar
{
    /// <summary>Asks something.</summary>
    /// <param name="title">What happened.</param>
    /// <param name="text">What it means, and the question.</param>
    /// <param name="answers">
    /// What each button says and does, and whether that settled the question. The safest comes first. No button works while one
    /// is at it, nor after the question was settled: the bar goes once the new state is known.
    /// </param>
    public static InfoBar Ask(string title, string text, params (string Text, Func<Task<bool>> Act)[] answers)
    {
        InfoBar question = new()
        {
            IsOpen = true,
            IsClosable = false,
            Severity = InfoBarSeverity.Warning,
            Title = title,
            Message = text,
        };

        StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 16) };

        foreach ((string answer, Func<Task<bool>> act) in answers)
        {
            Button button = new() { Content = answer };
            button.Click += async (_, _) =>
            {
                Enable(buttons, false);
                bool isSettled = false;

                try
                {
                    isSettled = await act();
                }
                catch (Exception e)
                {
                    // Nothing was decided, so the question stays, and a fault in it must not end the app.
                    NLog.LogManager.GetCurrentClassLogger().Warn(e, "An answer could not be carried out");
                }

                Enable(buttons, !isSettled);
            };
            buttons.Children.Add(button);
        }

        question.Content = buttons;
        return question;
    }

    /// <summary>Asks whether very many deletions made here are meant.</summary>
    /// <param name="session">The account.</param>
    /// <param name="library">The library in a drive, or the synced folder.</param>
    public static InfoBar AskAboutDeletions(AccountSession session, LibraryState library) => Ask(
        library.IsFolder
            ? UiText.Format("folder.emptied-title", ("name", library.Name))
            : UiText.Format("deletions.title", ("count", LibrarySync.MostDeletions), ("name", AccountText.Place(library.Name))),
        UiText.Get("deletions.text"),
        (UiText.Get("deletions.undo"), () => Try(session.UndoDeletionsAsync(library))),
        (UiText.Get("deletions.allow"), () => Do(() => session.AllowDeletions(library))));

    /// <summary>An answer that is over at once and settles the question.</summary>
    public static Task<bool> Do(Action act)
    {
        act();
        return Task.FromResult(true);
    }

    /// <summary>An answer that may not be possible now. The question then stays, and can be answered again.</summary>
    public static async Task<bool> Try(Task attempt)
    {
        await attempt;
        return false;
    }

    /// <summary>The buttons themselves are turned off, because the keyboard would still reach ones that only ignore the mouse.</summary>
    private static void Enable(StackPanel buttons, bool isEnabled)
    {
        foreach (Button button in buttons.Children.OfType<Button>())
        {
            button.IsEnabled = isEnabled;
        }
    }
}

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
    /// <param name="answers">What each button says and does. The safest comes first. No button works while one is at it.</param>
    public static InfoBar Ask(string title, string text, params (string Text, Func<Task> Act)[] answers)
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

        foreach ((string answer, Func<Task> act) in answers)
        {
            Button button = new() { Content = answer };
            button.Click += async (_, _) =>
            {
                buttons.IsHitTestVisible = false;

                try
                {
                    await act();
                }
                finally
                {
                    buttons.IsHitTestVisible = true;
                }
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
            : UiText.Format("deletions.title", ("count", LibrarySync.MostDeletions), ("name", library.Name)),
        UiText.Get("deletions.text"),
        (UiText.Get("deletions.undo"), () => session.UndoDeletionsAsync(library)),
        (UiText.Get("deletions.allow"), () => Do(() => session.AllowDeletions(library))));

    /// <summary>Makes something that is over at once into an answer.</summary>
    public static Task Do(Action act)
    {
        act();
        return Task.CompletedTask;
    }
}

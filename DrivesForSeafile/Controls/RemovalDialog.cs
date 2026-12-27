using CloudDrives;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIAppKit;
using WinUIAppKit.Localization;
using WinUIAppKit.Windowing;

namespace DrivesForSeafile.Controls;

/// <summary>Asks before drives are taken away, and what is to happen to the files that were downloaded.</summary>
internal static class RemovalDialog
{
    /// <summary>One at a time: WinUI allows no second dialog in a window.</summary>
    private static bool _isOpen;

    /// <summary>Asks. Cancel is what Enter does, as with the kit's own questions.</summary>
    /// <param name="window">The window to ask in.</param>
    /// <param name="title">The question.</param>
    /// <param name="text">What will happen.</param>
    /// <param name="confirm">What the button that goes ahead says.</param>
    /// <returns>What is to happen to the downloaded files, or null when nothing is to happen.</returns>
    public static async Task<DownloadedFiles?> AskAsync(Window window, string title, string text, string confirm)
    {
        if (_isOpen || window.Content is not FrameworkElement { XamlRoot: not null } root)
        {
            return null;
        }

        RadioButtons files = new()
        {
            Header = UiText.Get("removal.files"),
            ItemsSource = new[] { UiText.Get("removal.recycle"), UiText.Get("removal.keep") },
            SelectedIndex = 0,
        };

        ContentDialog dialog = new()
        {
            XamlRoot = root.XamlRoot,
            RequestedTheme = root.ActualTheme,
            Title = title,
            Content = new StackPanel
            {
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                    files,
                    new TextBlock { Text = UiText.Get("removal.unsent"), TextWrapping = TextWrapping.Wrap },
                },
            },
            PrimaryButtonText = confirm,
            CloseButtonText = UiText.Get("kit.dialog.cancel"),
            DefaultButton = ContentDialogButton.Close,
        };

        void OnWindowClosed(object sender, WindowEventArgs args) => dialog.Hide();
        window.Closed += OnWindowClosed;
        _isOpen = true;

        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary ? files.SelectedIndex == 1 ? DownloadedFiles.Keep : DownloadedFiles.Recycle : null;
        }
        finally
        {
            _isOpen = false;
            window.Closed -= OnWindowClosed;
        }
    }

    /// <summary>Says where files are that stayed. Says nothing when none did.</summary>
    /// <param name="window">The window to say it in.</param>
    /// <param name="folders">The folders they are in.</param>
    public static async Task TellWhatIsLeftAsync(Window window, IReadOnlyList<string> folders)
    {
        if (folders.Count > 0 && await ConfirmDialog.ConfirmAsync(
            window,
            UiText.Get("removal.left-title"),
            UiText.Format("removal.left", ("folders", string.Join('\n', folders))),
            UiText.Get("removal.left-open"),
            UiText.Get("removal.left-close")))
        {
            AppEnvironment.OpenFolder(folders[0]);
        }
    }
}

using CloudDrives;
using DrivesForSeafile.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SeafileSync.Sync;
using WinUIAppKit.Localization;

namespace DrivesForSeafile.Pages;

/// <summary>Everything in the drives that is not on the server yet, with the reason. It follows along while it is shown.</summary>
public sealed partial class WaitingPage : Page, ILivePage
{
    /// <summary>How many files to list. Nobody reads more, and the rest is given as a number.</summary>
    private const int MostShown = 200;

    /// <summary>How often to look again while the page is shown. It costs the server nothing.</summary>
    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(3);

    private readonly AccountService _accounts = MainWindow.Accounts;
    private readonly DispatcherQueueTimer _timer;

    /// <summary>What the rows were built from. They are only rebuilt when this changes.</summary>
    private string? _built;

    private bool _isLooking;
    private bool _isDetached;

    public WaitingPage()
    {
        InitializeComponent();
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = LookEvery;
        _timer.Tick += (_, _) => Look();
        _timer.Start();
        _accounts.Changed += Look;
        UiText.Changed += Look;
        Unloaded += (_, _) => Detach();
        Look();
    }

    /// <inheritdoc/>
    public void Detach()
    {
        _isDetached = true;
        _timer.Stop();
        _accounts.Changed -= Look;
        UiText.Changed -= Look;
    }

    /// <summary>Finds out what waits now and shows it. Does nothing while it is still busy with that.</summary>
    private async void Look()
    {
        if (_isLooking)
        {
            return;
        }

        _isLooking = true;

        try
        {
            List<(UnsentFile File, string Text)> found = [];

            foreach (AccountSession session in _accounts.Sessions)
            {
                // Away from the interface, because it looks at the files.
                IReadOnlyList<UnsentFile> files = await Task.Run(session.FindUnsentAsync);
                found.AddRange(files.Select(file => (file, AccountText.Unsent(file.Item, session.Status))));
            }

            if (!_isDetached)
            {
                Show([.. found.OrderBy(entry => Rank(entry.File.Item.Reason)).ThenBy(entry => entry.File.Place, StringComparer.CurrentCultureIgnoreCase)]);
            }
        }
        catch (Exception e)
        {
            // The page is only information, so a fault in it must not end the app. It looks again in a moment.
            NLog.LogManager.GetCurrentClassLogger().Warn(e, "What waits could not be listed");
        }
        finally
        {
            _isLooking = false;
        }
    }

    /// <summary>What needs the person comes first, and what goes by itself last.</summary>
    private static int Rank(UnsentReason reason) => reason switch
    {
        UnsentReason.NeedsAnswer => 0,
        UnsentReason.NoSpace => 1,
        UnsentReason.NotAllowed => 2,
        UnsentReason.InUse => 3,
        UnsentReason.Sending => 4,
        _ => 5,
    };

    private void Show((UnsentFile File, string Text)[] files)
    {
        string wanted = $"{UiText.Locale}|{files.Length}\n" + string.Join('\n', files.Take(MostShown).Select(entry => $"{entry.File.FullPath}|{entry.Text}"));

        if (wanted == _built)
        {
            return;
        }

        _built = wanted;
        Rows.Children.Clear();
        Nothing.Say(UiText.Get("waiting.none-title"), UiText.Get("waiting.none"));
        Nothing.Visibility = files.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach ((UnsentFile file, string text) in files.Take(MostShown))
        {
            Rows.Children.Add(Row(file, text));
        }

        if (files.Length > MostShown)
        {
            Rows.Children.Add(Caption(UiText.Plural("waiting.more", files.Length - MostShown)));
        }
    }

    /// <summary>A file: where it is, and below that what was done to it and why it waits.</summary>
    private static StackPanel Row(UnsentFile file, string text)
    {
        TextBlock place = new() { Text = file.Place.Replace("/", " \u203A ", StringComparison.Ordinal), TextWrapping = TextWrapping.Wrap };
        ToolTipService.SetToolTip(place, file.FullPath);
        return new StackPanel { Children = { place, Caption(text) } };
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Opacity = 0.75,
    };
}

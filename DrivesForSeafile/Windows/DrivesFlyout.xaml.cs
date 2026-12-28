using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SeafileSync.Drives;
using WinUIAppKit.Localization;
using WinUIAppKit.Theming;
using WinUIAppKit.Windowing;

namespace DrivesForSeafile.Windows;

/// <summary>
/// The popup over the tray icon: the drives, to open one, and how things are. How the window behaves comes from the
/// kit's <see cref="FlyoutController"/>.
/// </summary>
public sealed partial class DrivesFlyout : Window
{
    private const double WidthDip = 360;

    private readonly AccountService _accounts;
    private readonly FlyoutController _controller;

    /// <summary>What the list of drives was last built from, and in which language. Null before the first time.</summary>
    private (string Locale, (AccountSession Session, string Key, string Label, bool IsShown)[] Drives)? _built;

    public DrivesFlyout(AccountService accounts)
    {
        InitializeComponent();
        _accounts = accounts;
        AppTheme.Track(this);
        Refresh();
        _controller = new FlyoutController(this, WindowRoot, WidthDip);
        _controller.Opening += Refresh;

        // Whoever looks wants to see how things are now, not at the last check.
        _controller.Opening += _accounts.Look;
        _accounts.Changed += OnChanged;
        UiText.Changed += OnChanged;
    }

    /// <summary>Opens the popup, or closes it when it is open.</summary>
    public void Toggle(int anchorX, int anchorY) => _controller.Toggle(anchorX, anchorY);

    public void Dismiss() => _controller.Dismiss();

    /// <summary>The screens changed, so where the popup was may no longer exist.</summary>
    public void OnDisplayChanged()
    {
        _controller.Dismiss();
        _controller.Park();
    }

    private void OnChanged()
    {
        // It is brought up to date whenever it opens.
        if (_controller.IsOpen)
        {
            Refresh();
            _controller.UpdateSize();
        }
    }

    private void Refresh()
    {
        StatusText.Text = AccountText.Summary(_accounts);

        // While files are on their way the status changes all the time, and a button must not go away under the pointer.
        (AccountSession, string, string, bool)[] wanted = [.. _accounts.Sessions.SelectMany(session =>
            session.Drives.Where(session.IsOn).Select(drive => (session, drive.Key, session.LabelOf(drive), session.IsShown(drive))))];

        if (wanted.Length > 0 && _built is { } built && built.Locale == UiText.Locale && built.Drives.SequenceEqual(wanted))
        {
            return;
        }

        _built = (UiText.Locale, wanted);
        DrivesPanel.Children.Clear();

        foreach (AccountSession session in _accounts.Sessions)
        {
            foreach (Drive drive in session.Drives.Where(session.IsOn))
            {
                DrivesPanel.Children.Add(DriveButton(session, drive));
            }
        }

        if (DrivesPanel.Children.Count == 0)
        {
            DrivesPanel.Children.Add(new TextBlock
            {
                Text = UiText.Get(_accounts.Sessions.Count == 0 ? "flyout.no-account" : "flyout.no-drives"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 4, 10, 8),
            });
        }
    }

    private Button DriveButton(AccountSession session, Drive drive)
    {
        StackPanel content = new() { Orientation = Orientation.Horizontal, Spacing = 12 };
        content.Children.Add(new FontIcon { Glyph = "\uEDA2", FontSize = 16 });
        content.Children.Add(new TextBlock { Text = session.LabelOf(drive), TextTrimming = TextTrimming.CharacterEllipsis });

        Button button = new()
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            IsEnabled = session.IsShown(drive),
        };
        AutomationProperties.SetName(button, UiText.Format("drive.open-name", ("name", session.LabelOf(drive))));
        button.Click += (_, _) =>
        {
            _controller.Dismiss();
            session.Open(drive);
        };
        return button;
    }

    private void Manage_Click(object sender, RoutedEventArgs e)
    {
        _controller.Dismiss();
        SettingsWindow.ShowInstance();
    }
}

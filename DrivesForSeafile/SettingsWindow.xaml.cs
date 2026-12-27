using DrivesForSeafile.Classes;
using DrivesForSeafile.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinUIAppKit.Localization;
using WinUIAppKit.Pages;
using WinUIAppKit.Windowing;

namespace DrivesForSeafile;

/// <summary>
/// The window people see, hosted in the kit's <see cref="SettingsShell"/>: the accounts with their drives, the
/// synced folders, what waits to be sent, Settings, Our other apps and About. One instance at a time.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private const string DrivesTag = "drives";
    private const string FoldersTag = "folders";
    private const string WaitingTag = "waiting";

    private static SettingsWindow? _instance;

    private readonly NavigationViewItem _drivesItem = new() { Tag = DrivesTag, Icon = new FontIcon { Glyph = "\uEDA2" } };
    private readonly NavigationViewItem _foldersItem = new() { Tag = FoldersTag, Icon = new FontIcon { Glyph = "\uE8F7" } };
    private readonly NavigationViewItem _waitingItem = new() { Tag = WaitingTag, Icon = new FontIcon { Glyph = "\uE898" } };

    private SettingsWindow()
    {
        InitializeComponent();
        Closed += OnClosed;

        Shell.Caption = AboutContent.ProductName;
        Shell.IconPngPath = App.IconPngPath;
        AutomationProperties.SetAutomationId(_drivesItem, "DrivesNavItem");
        AutomationProperties.SetAutomationId(_foldersItem, "FoldersNavItem");
        AutomationProperties.SetAutomationId(_waitingItem, "WaitingNavItem");
        Shell.MenuItems.Add(_drivesItem);
        Shell.MenuItems.Add(_foldersItem);
        Shell.MenuItems.Add(_waitingItem);
        Relabel();
        UiText.Changed += Relabel;

        WindowChrome.SetUpSettingsWindow(this, Shell.TitleBar, App.IconPath, SettingsManager.Current.Window);
        Shell.PageSelected += OnPageSelected;
        Shell.Select(DrivesTag);
    }

    /// <summary>The open window, or null when it is closed. Dialogs are shown on it.</summary>
    internal static Window? Instance => _instance;

    /// <summary>Shows the window on the page it was on, or on the drives when it is new.</summary>
    public static void ShowInstance() => Show(null);

    public static void ShowSettings() => Show(SettingsShell.SettingsTag);

    /// <summary>Opens the Settings page afresh after a reset, because the kit's rows read their state once.</summary>
    public static void ReloadSettingsPage()
    {
        if (_instance?.Shell.ContentFrame.Content is SettingsPage)
        {
            _instance.Shell.ContentFrame.Navigate(typeof(SettingsPage), null);
        }
    }

    private static void Show(string? tag)
    {
        _instance ??= new SettingsWindow();

        if (tag is not null)
        {
            _instance.Shell.Select(tag);
        }

        WindowChrome.BringToFront(_instance);

        // Whoever opens it wants to see how things are now, not at the last check.
        MainWindow.Accounts.Look();
    }

    private void Relabel()
    {
        _drivesItem.Content = UiText.Get("nav.drives");
        _foldersItem.Content = UiText.Get("nav.folders");
        _waitingItem.Content = UiText.Get("nav.waiting");
    }

    private void OnPageSelected(string tag)
    {
        (Type page, object? parameter) = tag switch
        {
            SettingsShell.SettingsTag => (typeof(SettingsPage), null),
            SettingsShell.AboutTag => (typeof(AboutPage), AboutContent.Create()),
            SettingsShell.OtherAppsTag => (typeof(TechnicallyReal.Promo.PromotedAppsPage), null),
            FoldersTag => (typeof(FoldersPage), null),
            WaitingTag => (typeof(WaitingPage), null),
            _ => (typeof(DrivesPage), (object?)null),
        };

        if (Shell.ContentFrame.Content?.GetType() != page)
        {
            Shell.ContentFrame.Navigate(page, parameter);
        }
    }

    private void OnClosed(object sender, WindowEventArgs e)
    {
        _instance = null;
        UiText.Changed -= Relabel;

        // Unloaded isn't reliably raised when a window closes, so tell the page directly.
        if (Shell.ContentFrame.Content is ILivePage page)
        {
            page.Detach();
        }

        if (WindowChrome.CapturePlacement(this) is { } placement)
        {
            SettingsManager.Change(settings => settings.Window = placement);
        }
    }
}

using System.IO;
using DrivesForSeafile.Classes;
using DrivesForSeafile.Services;
using Microsoft.UI.Xaml;
using WinUIAppKit;
using WinUIAppKit.Hosting;
using WinUIAppKit.Localization;
using WinUIAppKit.Logging;

namespace DrivesForSeafile;

/// <summary>
/// Application entry point. The app stays running, because files in a drive can only be opened while it does:
/// <see cref="MainWindow"/> is a hidden host that owns the tray icon and the accounts, and
/// <see cref="SettingsWindow"/> is the window people see.
/// </summary>
public partial class App : Application
{
    private Window? _host;

    public App()
    {
        // The shared NLog config writes to %AppData%\<data folder>; name it before anything logs.
        AppLogging.UseDataFolder(SettingsManager.DataFolderName);

        if (ExplorerCommands.IsAskedWhileClosed)
        {
            // Somebody opened a menu in Explorer after leaving the app. That is no reason to start it.
            ExplorerCommands.AnswerWhileClosed();
            Environment.Exit(0);
        }

        InitializeComponent();
    }

    /// <summary>App icon (.ico) for window title bars and the taskbar.</summary>
    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Resources", "DrivesForSeafile.ico");

    /// <summary>256 px PNG of the app icon for in-app images (.ico frames get stretched).</summary>
    public static string IconPngPath => Path.Combine(AppContext.BaseDirectory, "Resources", "DrivesForSeafile.png");

    /// <summary>Starts crash logging first (LOG-7), then the settings, then the hidden host window.</summary>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _host = AppBootstrap.Launch(this, ClaimInstanceAndRestoreSettings, () => new MainWindow());
    }

    /// <summary>
    /// The settings step of the launch. The single instance is claimed first, so a second launch asks the running copy
    /// to show itself and exits without touching a file.
    /// </summary>
    private static void ClaimInstanceAndRestoreSettings()
    {
        if (!MainWindow.ClaimSingleInstance())
        {
            SingleInstance.ExitThisLaunch();
        }

        SettingsManager.Restore();
        UiText.Configure(typeof(App).Assembly, "DrivesForSeafile.Localization.", AppLanguages.Supported, SettingsManager.Current.Language);
    }
}

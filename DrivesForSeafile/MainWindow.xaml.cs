using CloudDrives.Menu;
using DrivesForSeafile.Classes;
using DrivesForSeafile.Services;
using DrivesForSeafile.Windows;
using Microsoft.UI.Xaml;
using WinUIAppKit;
using WinUIAppKit.Hosting;
using WinUIAppKit.Localization;
using WinUIAppKit.Logging;
using WinUIAppKit.Startup;
using WinUIAppKit.Theming;
using WinUIAppKit.Tray;
using static WinUIAppKit.Interop.NativeMethods;

namespace DrivesForSeafile;

/// <summary>
/// Hidden host window (the kit's <see cref="HostWindow"/>: 1x1, off-screen, never closes). Owns the tray icon, the
/// accounts and the tray popup. The app only ends from the tray menu, or when Windows ends it.
/// </summary>
public sealed partial class MainWindow : Window
{
    // App identity. Never reuse a sibling app's values, and never change them: Windows keeps the choice to show the
    // tray icon by the GUID, and a second launch finds the running copy by the title and the message.
    private const string HostTitle = "Drives for Seafile Host";
    private const string MutexName = "DrivesForSeafile";
    private const string ShowMessageName = "DrivesForSeafile_Show";

    private static readonly Guid TrayGuid = new("e2d0c6a4-0f0b-4c7e-a1a7-6c1f3f0a9d52");

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private readonly HostWindow _host;
    private readonly TrayIcon _tray;
    private readonly DrivesFlyout _flyout;
    private readonly global::Windows.UI.ViewManagement.UISettings _uiSettings = new();

    public MainWindow()
    {
        InitializeComponent();

        _host = new HostWindow(this, HostTitle, ShowMessageName);
        _host.ShowRequested += SettingsWindow.ShowInstance;
        RegisterApplicationRestart("--silent", 0);

        Accounts = new AccountService(DispatcherQueue);
        _flyout = new DrivesFlyout(Accounts);

        _tray = new TrayIcon(_host.Hwnd, TrayGuid, "DrivesForSeafile_TrayCallback");
        _tray.Clicked += anchor => _flyout.Toggle(anchor.X, anchor.Y);
        _tray.DoubleClicked += anchor => _flyout.ShowAt(anchor.X, anchor.Y);
        _tray.ContextMenuRequested += ShowMenu;
        _tray.RenderNeeded += UpdateTrayIcon;
        _tray.DisplayChanged += _flyout.OnDisplayChanged;

        Accounts.Changed += UpdateTrayIcon;
        AppTheme.Changed += UpdateTrayIcon;
        UiText.Changed += UpdateTrayIcon;
        _uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(UpdateTrayIcon);

        // The shared "Our other apps" page has its own texts; point it at our language choice.
        TechnicallyReal.Promo.PromoLocalization.LocaleProvider = () => UiText.Locale;
        UiText.Changed += TechnicallyReal.Promo.PromoLocalization.Refresh;

        // Windows keeps the first text it is given as the icon's name, in its settings and for screen readers, so that
        // one has no status in it.
        _tray.Update(RenderTrayIcon(), AboutContent.ProductName);

        ExplorerMenu menu = ExplorerCommands.Start(Accounts);

        // These run in order when the person picks Exit, and when Windows shuts down or closes the app for an update.
        _host.AddExitStep("save settings", SettingsManager.Save);
        _host.AddExitStep("leave Explorer's menu", menu.Dispose);
        _host.AddExitStep("disconnect the drives", Accounts.Stop);
        _host.AddExitStep("remove the tray icon", _tray.Dispose);

        if (SettingsManager.IsFirstRun && SettingsManager.Current.Startup)
        {
            _ = Startup.RegisterOnFirstRunAsync();
        }

        Startup.RemoveUnpackagedEntries();
        Logger.Info("Started v{Version}, packaged={Packaged}", AppEnvironment.Version, AppEnvironment.IsPackaged);
        Accounts.Start();
        UpdateTrayIcon();
        ShowFirstWindow();
    }

    /// <summary>"Start with Windows". The name is the manifest's startup task, and never changes.</summary>
    public static StartupRegistration Startup { get; } = new("DrivesForSeafileStartup", AboutContent.ProductName);

    public static AccountService Accounts { get; private set; } = null!;

    /// <summary>
    /// Claims the single instance. When another copy is running, asks it to show itself, unless this is a silent start
    /// with Windows, and returns false.
    /// </summary>
    public static bool ClaimSingleInstance()
    {
        if (SingleInstance.TryClaim(MutexName))
        {
            return true;
        }

        if (!Startup.IsSilentLaunch())
        {
            SingleInstance.SignalRunningInstance(HostTitle, ShowMessageName);
        }

        return false;
    }

    /// <summary>
    /// Opens the window, except when the app starts with Windows and there is nothing the person needs to know.
    /// </summary>
    private static void ShowFirstWindow()
    {
        if (SettingsManager.NeedsResetNotice)
        {
            SettingsWindow.ShowSettings();
        }
        else if (!Startup.IsSilentLaunch() || Accounts.IsUnreadable)
        {
            SettingsWindow.ShowInstance();
        }
    }

    private void UpdateTrayIcon()
    {
        _tray.Update(RenderTrayIcon(), $"{AboutContent.ProductName} – {AccountText.Summary(Accounts)}");
    }

    private static byte[] RenderTrayIcon() =>
        TrayIconRenderer.Render(Accounts.State, TrayIcon.TaskbarIsDark(), TrayIcon.IconPixelSize);

    private void ShowMenu(int x, int y)
    {
        new TrayMenu()
            .Add(UiText.Get("menu.open"), SettingsWindow.ShowInstance)
            .Add(UiText.Get("menu.check"), Accounts.Refresh)
            .Add(UiText.Get("kit.settings.title"), SettingsWindow.ShowSettings)
            .Add(UiText.Get("menu.logs"), AppLogging.OpenLogsFolder)
            .AddSeparator()
            .Add(UiText.Get("menu.exit"), _host.Exit)
            .Show(_host.Hwnd, x, y);
    }
}

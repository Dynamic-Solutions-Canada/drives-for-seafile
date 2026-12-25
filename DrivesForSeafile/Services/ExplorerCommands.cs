using System.Runtime.InteropServices;
using CloudDrives.Menu;
using DrivesForSeafile.Classes;
using SeafileSync.Http;
using SeafileSync.Sync;
using WinUIAppKit.Localization;

namespace DrivesForSeafile.Services;

/// <summary>The app's commands in Explorer's menu for files in the drives.</summary>
internal static class ExplorerCommands
{
    // How Windows' message box looks: a warning sign, and in front of the window the person was using.
    private const uint WarningIcon = 0x30;
    private const uint InFront = 0x10000;

    /// <summary>The command that locks a file, as the package manifest calls it. Never changes.</summary>
    private static readonly Guid Lock = new("B3E6D1F4-52C8-4A07-8E1B-97D40A6C2F35");

    /// <summary>Whether Windows started this program for the menu alone, while the app is not running.</summary>
    public static bool IsAskedWhileClosed => Environment.GetCommandLineArgs().Contains(ExplorerMenu.Argument);

    /// <summary>Offers the commands for as long as the app runs.</summary>
    public static ExplorerMenu Start(AccountService accounts) =>
        new([LockCommand.Create(Lock, () => accounts.Sessions.Select(session => session.Shown), TextFor, ShowFailure)]);

    /// <summary>Says for the app that is not running that there is nothing to offer, and returns after a few seconds.</summary>
    public static void AnswerWhileClosed() => ExplorerMenu.AnswerForClosedApp([Lock]);

    private static string TextFor(LockOffer offer) => UiText.Get(offer switch
    {
        LockOffer.Unlock => "menu.unlock",
        LockOffer.Wait => "menu.locked",
        _ => "menu.lock",
    });

    /// <summary>
    /// Says why nothing happened. As a message of its own, because the person just asked for it in Explorer and none of the
    /// app's windows need be open.
    /// </summary>
    private static void ShowFailure(SeafileException failure, bool wasToLock)
    {
        string reason = failure.IsTemporary ? "lock.offline" : failure.Error == SeafileError.FileLocked ? "lock.taken" : "lock.refused";
        string text = UiText.Get(wasToLock ? "lock.failed" : "lock.not-ended") + " " + UiText.Get(reason);
        _ = MessageBoxW(0, text, AboutContent.ProductName, WarningIcon | InFront);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string title, uint kind);
}

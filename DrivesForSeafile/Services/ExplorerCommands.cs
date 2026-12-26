using System.Runtime.InteropServices;
using CloudDrives;
using CloudDrives.Explorer;
using DrivesForSeafile.Classes;
using DrivesForSeafile.Windows;
using Microsoft.UI.Dispatching;
using SeafileSync.Http;
using SeafileSync.Sync;
using SeafileSync.Web;
using WinUIAppKit.Localization;
using Launcher = global::Windows.System.Launcher;

namespace DrivesForSeafile.Services;

/// <summary>What the app adds to Explorer for files in the drives: commands in the menu, and pictures of files that are only online.</summary>
internal static class ExplorerCommands
{
    // How Windows' message box looks: a warning sign, and in front of the window the person was using.
    private const uint WarningIcon = 0x30;
    private const uint InFront = 0x10000;

    /// <summary>The entry in the menu under which the commands are, as the package manifest calls it. Never changes.</summary>
    private static readonly Guid Menu = new("4C97E0A2-1F6D-4B35-8E09-7D3A5C82B6F1");

    /// <summary>The maker of pictures, likewise.</summary>
    private static readonly Guid Thumbnails = new("92D4F0B3-7E16-4C8A-8F25-D05A1B9C6E37");

    /// <summary>The commands. Only the menu itself uses these IDs.</summary>
    private static readonly Guid Lock = new("B3E6D1F4-52C8-4A07-8E1B-97D40A6C2F35");
    private static readonly Guid Share = new("5D8E2B71-9A3C-4F06-B1E4-C7206D9F8A13");
    private static readonly Guid Versions = new("0A7F94C6-E25B-4D18-9C73-3B61F5D8E042");
    private static readonly Guid Website = new("E61C38A9-4B70-4259-A8D2-96F40B7E1C5D");

    /// <summary>Whether Windows started this program for Explorer alone, while the app is not running.</summary>
    public static bool IsAskedWhileClosed => Environment.GetCommandLineArgs().Contains(ExplorerParts.Argument);

    /// <summary>Offers the commands and the pictures for as long as the app runs.</summary>
    /// <param name="accounts">The accounts.</param>
    /// <param name="interfaceQueue">The interface's thread, because Explorer calls on others.</param>
    public static ExplorerParts Start(AccountService accounts, DispatcherQueue interfaceQueue)
    {
        IEnumerable<AccountDrives> Drives() => accounts.Sessions.Select(session => session.Shown);

        MenuCommand Command(Guid id, string text, Func<DriveItem, bool> fits, Action<ItemClient, DriveItem> choose) =>
            ItemCommand.Create(id, Drives, () => UiText.Get(text), fits, (drives, item) => Choose(accounts, drives, item, choose));

        MenuGroup menu = new(
            Menu,
            AboutContent.ShownName,
            AccountSession.DriveIcon,
            [
                LockCommand.Create(Lock, Drives, TextFor, ShowFailure),
                Command(Share, "menu.share", _ => true, (server, item) => interfaceQueue.TryEnqueue(() => ShareWindow.Show(server, item))),
                Command(Versions, "menu.versions", item => !item.IsFolder, (server, item) => _ = OpenAsync(server, ItemClient.VersionsPageOf(item.LibraryId, item.Path))),
                Command(Website, "menu.website", _ => true, (server, item) => _ = OpenAsync(server, ItemClient.PageOf(item.LibraryId, item.Path, item.IsFolder))),
            ]);

        return new ExplorerParts(
            menu,
            Thumbnails,
            new ThumbnailSource(() => accounts.Sessions.Select(session => (session.Shown, session.Items))));
    }

    /// <summary>Says for the app that is not running that there is nothing to offer, and returns after a few seconds.</summary>
    public static void AnswerWhileClosed() => ExplorerParts.AnswerForClosedApp(Menu, Thumbnails);

    /// <summary>Goes on with a command, unless the server does not know the file yet.</summary>
    private static void Choose(AccountService accounts, AccountDrives drives, DriveItem item, Action<ItemClient, DriveItem> choose)
    {
        if (!item.IsOnServer)
        {
            // Not on this thread, which Explorer waits for.
            Task.Run(() => Tell(UiText.Format("item.not-sent", ("name", item.Name))));
        }
        else if (accounts.Sessions.FirstOrDefault(session => session.Shown == drives) is { } session)
        {
            choose(session.Items, item);
        }
    }

    /// <summary>Opens a page of the website in the browser, signed in.</summary>
    private static async Task OpenAsync(ItemClient server, string page)
    {
        try
        {
            // The address signs in whoever has it, so it is never logged.
            await Launcher.LaunchUriAsync(await server.OpenPageAsync(page));
        }
        catch (SeafileException e)
        {
            NLog.LogManager.GetCurrentClassLogger().Info("A page of the website could not be opened: {0}", e.Message);
            Tell(UiText.Get(e.IsTemporary ? "share.offline" : "item.not-opened"));
        }
    }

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
        Tell(UiText.Get(wasToLock ? "lock.failed" : "lock.not-ended") + " " + UiText.Get(reason));
    }

    /// <summary>Shows a message in front of Explorer, and returns once it was closed.</summary>
    private static void Tell(string text) => _ = MessageBoxW(0, text, AboutContent.ShownName, WarningIcon | InFront);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string title, uint kind);
}

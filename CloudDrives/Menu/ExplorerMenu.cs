using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using NLog;
using Windows.Win32;
using Windows.Win32.System.Com;

namespace CloudDrives.Menu;

/// <summary>What Explorer's menu shows for one command.</summary>
/// <param name="Title">Its text.</param>
/// <param name="IsEnabled">Whether it can be chosen. If not, it only tells something.</param>
public sealed record MenuEntry(string Title, bool IsEnabled);

/// <summary>One command in Explorer's menu for files in the drives.</summary>
/// <param name="ClassId">What the app's package manifest calls it. Never changes.</param>
/// <param name="Find">
/// What to show for the selected files and folders, by full path, or null to leave it out. Explorer waits for the answer.
/// </param>
/// <param name="Choose">Does it. Called on a thread of Windows' own, and should return at once.</param>
public sealed record MenuCommand(Guid ClassId, Func<IReadOnlyList<string>, MenuEntry?> Find, Action<IReadOnlyList<string>> Choose);

/// <summary>
/// Adds commands to the menu that Explorer shows for files in the drives. The commands run in this program, never inside
/// Explorer, so a fault in them cannot take Explorer down.
/// </summary>
/// <remarks>
/// The package manifest names each command and this program, and Windows starts the program when it is needed and not
/// running. See <see cref="AnswerForClosedApp"/> for that.
/// </remarks>
public sealed unsafe class ExplorerMenu : IDisposable
{
    /// <summary>What Windows starts the program with when only the menu is wanted. The package manifest says the same.</summary>
    public const string Argument = "--explorer-menu";

    /// <summary>How long a program that was started for the menu alone stays, so that opening the menu again is quick.</summary>
    private static readonly TimeSpan ClosedAppStays = TimeSpan.FromSeconds(5);

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly List<uint> _registered = [];

    /// <summary>Offers the commands to Explorer until this is disposed of.</summary>
    public ExplorerMenu(IEnumerable<MenuCommand> commands)
    {
        // On a thread of the pool, so that Explorer's questions arrive on such threads too and not on the interface's.
        Task.Run(() =>
        {
            foreach (MenuCommand command in commands)
            {
                Register(command);
            }
        }).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Answers for an app that is not running: nothing is offered, because nothing could be done. Without it Windows would
    /// start the whole app because somebody opened a menu.
    /// </summary>
    /// <param name="classIds">The commands in the package manifest.</param>
    public static void AnswerForClosedApp(IEnumerable<Guid> classIds)
    {
        using ExplorerMenu menu = new(classIds.Select(classId => new MenuCommand(classId, _ => null, _ => { })));
        Thread.Sleep(ClosedAppStays);
    }

    public void Dispose()
    {
        foreach (uint registered in _registered)
        {
            PInvoke.CoRevokeClassObject(registered);
        }

        _registered.Clear();
    }

    private void Register(MenuCommand command)
    {
        StrategyBasedComWrappers wrappers = new();
        nint factory = wrappers.GetOrCreateComInterfaceForObject(new CommandFactory(new ExplorerCommand(command), wrappers), CreateComInterfaceFlags.None);

        try
        {
            Guid classId = command.ClassId;
            uint registered;
            PInvoke.CoRegisterClassObject(&classId, (IUnknown*)factory, CLSCTX.CLSCTX_LOCAL_SERVER, REGCLS.REGCLS_MULTIPLEUSE, &registered).ThrowOnFailure();
            _registered.Add(registered);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException)
        {
            // Everything else works without it.
            Logger.Warn(e, "A command could not be added to Explorer's menu");
        }
        finally
        {
            Marshal.Release(factory);
        }
    }
}

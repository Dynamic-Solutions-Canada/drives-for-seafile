using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using NLog;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace CloudDrives.Menu;

/// <summary>
/// Answers Explorer's questions about one command. Every answer is made anew from the selected items, because Explorer may
/// ask for several selections at once.
/// </summary>
[GeneratedComClass]
internal sealed unsafe partial class ExplorerCommand(MenuCommand command) : IExplorerCommand
{
    /// <summary>The most items the menu looks at. Explorer waits meanwhile, and each takes a moment.</summary>
    private const int MostItems = 100;

    // The states of a command in Windows' EXPCMDSTATE.
    private const uint Enabled = 0;
    private const uint Disabled = 1;
    private const uint Hidden = 2;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public int GetTitle(nint items, out nint title)
    {
        title = 0;

        if (Find(items) is not { } entry)
        {
            return HRESULT.E_FAIL;
        }

        // Explorer frees it.
        title = Marshal.StringToCoTaskMemUni(entry.Title);
        return HRESULT.S_OK;
    }

    public int GetIcon(nint items, out nint icon)
    {
        icon = 0;
        return HRESULT.E_NOTIMPL;
    }

    public int GetToolTip(nint items, out nint toolTip)
    {
        toolTip = 0;
        return HRESULT.E_NOTIMPL;
    }

    public int GetCanonicalName(out Guid name)
    {
        name = command.ClassId;
        return HRESULT.S_OK;
    }

    public int GetState(nint items, int mayBeSlow, out uint state)
    {
        state = Find(items) switch
        {
            null => Hidden,
            { IsEnabled: true } => Enabled,
            _ => Disabled,
        };
        return HRESULT.S_OK;
    }

    public int Invoke(nint items, nint context)
    {
        try
        {
            command.Choose(PathsOf((IShellItemArray*)items));
            return HRESULT.S_OK;
        }
        catch (Exception e)
        {
            Logger.Error(e, "A command from Explorer's menu failed");
            return HRESULT.E_FAIL;
        }
    }

    public int GetFlags(out uint flags)
    {
        flags = 0;
        return HRESULT.S_OK;
    }

    public int EnumSubCommands(out nint commands)
    {
        commands = 0;
        return HRESULT.E_NOTIMPL;
    }

    /// <summary>What to show for the selected items. Null, which leaves the command out, also when that cannot be found out.</summary>
    private MenuEntry? Find(nint items)
    {
        try
        {
            IReadOnlyList<string> paths = PathsOf((IShellItemArray*)items);
            return paths.Count == 0 ? null : command.Find(paths);
        }
        catch (Exception e)
        {
            // An exception must not reach Windows.
            Logger.Warn(e, "Explorer's menu could not be filled");
            return null;
        }
    }

    /// <summary>The full paths of the selected items. None when anything in the selection is not a file or folder.</summary>
    private static IReadOnlyList<string> PathsOf(IShellItemArray* items)
    {
        if (items is null)
        {
            return [];
        }

        items->GetCount(out uint count);

        if (count > MostItems)
        {
            return [];
        }

        List<string> paths = [];

        for (uint index = 0; index < count; index++)
        {
            IShellItem* item;
            items->GetItemAt(index, &item);

            try
            {
                item->GetDisplayName(SIGDN.SIGDN_FILESYSPATH, out PWSTR path);
                paths.Add(path.ToString());
                Marshal.FreeCoTaskMem((nint)path.Value);
            }
            finally
            {
                item->Release();
            }
        }

        return paths;
    }
}

/// <summary>Hands Windows the one object there is of a command.</summary>
[GeneratedComClass]
internal sealed partial class CommandFactory(ExplorerCommand command, StrategyBasedComWrappers wrappers) : IClassFactory
{
    /// <summary>Windows' CLASS_E_NOAGGREGATION: the object cannot be made part of another one.</summary>
    private const int NoAggregation = unchecked((int)0x80040110);

    public int CreateInstance(nint outer, in Guid interfaceId, out nint instance)
    {
        instance = 0;

        if (outer != 0)
        {
            return NoAggregation;
        }

        nint made = wrappers.GetOrCreateComInterfaceForObject(command, CreateComInterfaceFlags.None);

        try
        {
            return Marshal.QueryInterface(made, interfaceId, out instance);
        }
        finally
        {
            Marshal.Release(made);
        }
    }

    public int LockServer(int isLocked) => HRESULT.S_OK;
}

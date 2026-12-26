using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using NLog;
using Windows.Win32.Foundation;

namespace CloudDrives.Explorer;

/// <summary>
/// Answers Explorer's questions about one command. Every answer is made anew from the selected items, because Explorer may
/// ask for several selections at once.
/// </summary>
[GeneratedComClass]
internal sealed partial class ExplorerCommand(MenuCommand command) : IExplorerCommand
{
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
        name = command.Id;
        return HRESULT.S_OK;
    }

    public int GetState(nint items, int mayBeSlow, out uint state)
    {
        state = Find(items) switch
        {
            null => CommandState.Hidden,
            { IsEnabled: true } => CommandState.Enabled,
            _ => CommandState.Disabled,
        };
        return HRESULT.S_OK;
    }

    public int Invoke(nint items, nint context)
    {
        try
        {
            command.Choose(Selection.PathsOf(items));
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
    public MenuEntry? Find(nint items)
    {
        try
        {
            IReadOnlyList<string> paths = Selection.PathsOf(items);
            return paths.Count == 0 ? null : command.Find(paths);
        }
        catch (Exception e)
        {
            // An exception must not reach Windows.
            Logger.Warn(e, "Explorer's menu could not be filled");
            return null;
        }
    }
}

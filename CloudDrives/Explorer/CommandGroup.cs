using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Windows.Win32.Foundation;

namespace CloudDrives.Explorer;

/// <summary>
/// The one entry this program has in Explorer's menu, which opens to its commands. If the package manifest named each of them
/// instead, Windows would put them under the app's own name.
/// </summary>
/// <param name="classId">What the package manifest calls the entry.</param>
/// <param name="title">Its text.</param>
/// <param name="iconAddress">Its icon, as "file,index".</param>
/// <param name="commands">What is under it.</param>
[GeneratedComClass]
internal sealed partial class CommandGroup(Guid classId, string title, string iconAddress, IReadOnlyList<ExplorerCommand> commands) : IExplorerCommand
{
    /// <summary>Windows' ECF_HASSUBCOMMANDS.</summary>
    private const uint HasSubcommands = 1;

    public int GetTitle(nint items, out nint text)
    {
        // Explorer frees it.
        text = Marshal.StringToCoTaskMemUni(title);
        return HRESULT.S_OK;
    }

    public int GetIcon(nint items, out nint icon)
    {
        // Explorer frees it, and does not resolve names such as %SystemRoot%.
        icon = Marshal.StringToCoTaskMemUni(Environment.ExpandEnvironmentVariables(iconAddress));
        return HRESULT.S_OK;
    }

    public int GetToolTip(nint items, out nint toolTip)
    {
        toolTip = 0;
        return HRESULT.E_NOTIMPL;
    }

    public int GetCanonicalName(out Guid name)
    {
        name = classId;
        return HRESULT.S_OK;
    }

    public int GetState(nint items, int mayBeSlow, out uint state)
    {
        state = commands.Any(command => command.Find(items) is not null) ? CommandState.Enabled : CommandState.Hidden;
        return HRESULT.S_OK;
    }

    public int Invoke(nint items, nint context) => HRESULT.S_OK;

    public int GetFlags(out uint flags)
    {
        flags = HasSubcommands;
        return HRESULT.S_OK;
    }

    public int EnumSubCommands(out nint list) => CommandList.Create(commands, 0, out list);
}

/// <summary>Hands Explorer the commands of a group one after the other.</summary>
/// <param name="commands">The commands.</param>
/// <param name="first">Where to begin.</param>
[GeneratedComClass]
internal sealed unsafe partial class CommandList(IReadOnlyList<ExplorerCommand> commands, int first) : IEnumExplorerCommand
{
    /// <summary>Windows' S_FALSE: there were not as many as asked for.</summary>
    private const int Fewer = 1;

    private static readonly StrategyBasedComWrappers Wrappers = new();

    private int _next = first;

    /// <summary>Makes a list for Explorer, which lets go of it itself.</summary>
    public static int Create(IReadOnlyList<ExplorerCommand> commands, int first, out nint list)
    {
        list = Offer(new CommandList(commands, first), typeof(IEnumExplorerCommand).GUID);
        return HRESULT.S_OK;
    }

    public int Next(uint count, nint* found, uint* fetched)
    {
        uint given = 0;

        while (given < count && _next < commands.Count)
        {
            found[given++] = Offer(commands[_next++], typeof(IExplorerCommand).GUID);
        }

        if (fetched is not null)
        {
            *fetched = given;
        }

        return given == count ? HRESULT.S_OK : Fewer;
    }

    public int Skip(uint count)
    {
        bool isEnough = count <= commands.Count - _next;
        _next = isEnough ? _next + (int)count : commands.Count;
        return isEnough ? HRESULT.S_OK : Fewer;
    }

    public int Reset()
    {
        _next = 0;
        return HRESULT.S_OK;
    }

    public int Clone(out nint copy) => Create(commands, _next, out copy);

    /// <summary>Makes something Windows can call out of an object.</summary>
    private static nint Offer(object made, Guid interfaceId)
    {
        nint unknown = Wrappers.GetOrCreateComInterfaceForObject(made, CreateComInterfaceFlags.None);

        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, interfaceId, out nint asked));
            return asked;
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }
}

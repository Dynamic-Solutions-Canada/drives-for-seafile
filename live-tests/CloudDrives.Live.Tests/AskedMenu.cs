using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using CloudDrives.Explorer;

namespace CloudDrives.Tests;

/// <summary>Asks for the app's command in the menu of a file the way Explorer does, from another program.</summary>
internal static partial class AskedMenu
{
    private const uint LocalServer = 4;
    private const uint Hidden = 2;
    private const uint Disabled = 1;

    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>The command's text for these files, "(hidden)", or the text and "(disabled)".</summary>
    public static string TextFor(params string[] paths) => TextFor(DriveHost.LockCommandId, paths);

    /// <summary>The same for another command.</summary>
    public static string TextFor(Guid classId, string[] paths) => With(classId, paths, (command, items) =>
    {
        Marshal.ThrowExceptionForHR(command.GetState(items, 0, out uint state));

        if (state == Hidden)
        {
            return "(hidden)";
        }

        Marshal.ThrowExceptionForHR(command.GetTitle(items, out nint title));
        string text = Marshal.PtrToStringUni(title)!;
        Marshal.FreeCoTaskMem(title);
        return state == Disabled ? text + " (disabled)" : text;
    });

    /// <summary>Chooses the command for these files.</summary>
    public static void Choose(params string[] paths) => Choose(DriveHost.LockCommandId, paths);

    /// <summary>The same for another command.</summary>
    public static void Choose(Guid classId, string[] paths) => With(classId, paths, (command, items) =>
    {
        Marshal.ThrowExceptionForHR(command.Invoke(items, 0));
        return true;
    });

    private static T With<T>(Guid classId, string[] paths, Func<IExplorerCommand, nint, T> use)
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(classId, 0, LocalServer, typeof(IExplorerCommand).GUID, out nint command));
        nint items = Select(paths);

        try
        {
            return use((IExplorerCommand)Wrappers.GetOrCreateObjectForComInstance(command, CreateObjectFlags.UniqueInstance), items);
        }
        finally
        {
            Marshal.Release(items);
            Marshal.Release(command);
        }
    }

    /// <summary>The files as Explorer hands over a selection.</summary>
    private static nint Select(string[] paths)
    {
        nint[] ids = [.. paths.Select(path =>
        {
            Marshal.ThrowExceptionForHR(SHParseDisplayName(path, 0, out nint id, 0, 0));
            return id;
        })];

        try
        {
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)ids.Length, ids, out nint items));
            return items;
        }
        finally
        {
            Array.ForEach(ids, Marshal.FreeCoTaskMem);
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid classId, nint outer, uint context, in Guid interfaceId, out nint instance);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHParseDisplayName(string name, nint context, out nint id, uint wanted, nint found);

    [LibraryImport("shell32.dll")]
    private static partial int SHCreateShellItemArrayFromIDLists(uint count, [In] nint[] ids, out nint items);
}

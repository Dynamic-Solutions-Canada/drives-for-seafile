using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using CloudDrives.Explorer;

namespace CloudDrives.Tests;

/// <summary>Asks for the app's commands in the menu of a file the way Explorer does, from another program.</summary>
internal static unsafe partial class AskedMenu
{
    private const uint LocalServer = 4;
    private const uint Hidden = 2;
    private const uint Disabled = 1;

    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>The command's text for these files, "(hidden)", or the text and "(disabled)".</summary>
    public static string TextFor(params string[] paths) => TextFor(DriveHost.LockCommandId, paths);

    /// <summary>The same for another command.</summary>
    public static string TextFor(Guid id, string[] paths) => With(paths, (group, items) => Under(group, id, command => TextOf(command, items)));

    /// <summary>The same for the entry that has the commands under it.</summary>
    public static string GroupTextFor(params string[] paths) => With(paths, TextOf);

    /// <summary>The icon of that entry.</summary>
    public static string GroupIconFor(params string[] paths) => With(paths, (group, items) =>
    {
        Marshal.ThrowExceptionForHR(group.GetIcon(items, out nint icon));
        return Take(icon);
    });

    private static string TextOf(IExplorerCommand command, nint items)
    {
        Marshal.ThrowExceptionForHR(command.GetState(items, 0, out uint state));

        if (state == Hidden)
        {
            return "(hidden)";
        }

        Marshal.ThrowExceptionForHR(command.GetTitle(items, out nint title));
        string text = Take(title);
        return state == Disabled ? text + " (disabled)" : text;
    }

    /// <summary>Chooses the command for these files.</summary>
    public static void Choose(params string[] paths) => Choose(DriveHost.LockCommandId, paths);

    /// <summary>The same for another command.</summary>
    public static void Choose(Guid id, string[] paths) => With(paths, (group, items) => Under(group, id, command =>
    {
        Marshal.ThrowExceptionForHR(command.Invoke(items, 0));
        return true;
    }));

    /// <summary>Finds one of the commands that are under the entry. While the app is closed there are none, and all are hidden.</summary>
    private static T Under<T>(IExplorerCommand group, Guid id, Func<IExplorerCommand, T> use)
    {
        Marshal.ThrowExceptionForHR(group.EnumSubCommands(out nint list));
        IEnumExplorerCommand commands = Take<IEnumExplorerCommand>(list);
        nint found;
        uint fetched;

        while (commands.Next(1, &found, &fetched) == 0 && fetched == 1)
        {
            IExplorerCommand command = Take<IExplorerCommand>(found);
            Marshal.ThrowExceptionForHR(command.GetCanonicalName(out Guid name));

            if (name == id)
            {
                return use(command);
            }
        }

        return typeof(T) == typeof(string) ? (T)(object)"(hidden)" : throw new InvalidOperationException("There is no such command.");
    }

    /// <summary>Takes over a text Windows handed out.</summary>
    private static string Take(nint handed)
    {
        string text = Marshal.PtrToStringUni(handed)!;
        Marshal.FreeCoTaskMem(handed);
        return text;
    }

    /// <summary>Takes over something Windows handed out.</summary>
    private static T Take<T>(nint handed)
    {
        try
        {
            return (T)Wrappers.GetOrCreateObjectForComInstance(handed, CreateObjectFlags.UniqueInstance);
        }
        finally
        {
            Marshal.Release(handed);
        }
    }

    private static T With<T>(string[] paths, Func<IExplorerCommand, nint, T> use)
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(DriveHost.MenuId, 0, LocalServer, typeof(IExplorerCommand).GUID, out nint command));
        nint items = Select(paths);

        try
        {
            return use(Take<IExplorerCommand>(command), items);
        }
        finally
        {
            Marshal.Release(items);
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

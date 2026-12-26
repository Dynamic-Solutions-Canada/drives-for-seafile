using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace CloudDrives.Explorer;

/// <summary>What is selected in Explorer.</summary>
internal static unsafe class Selection
{
    /// <summary>The most items the menu looks at. Explorer waits meanwhile, and each takes a moment.</summary>
    private const int MostItems = 100;

    /// <summary>The full paths of the selected items. None when anything in the selection is not a file or folder.</summary>
    public static IReadOnlyList<string> PathsOf(nint selection)
    {
        IShellItemArray* items = (IShellItemArray*)selection;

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

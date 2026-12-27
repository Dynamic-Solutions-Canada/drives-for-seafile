using NLog;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell;

namespace CloudDrives;

/// <summary>Puts files and folders into Windows' recycle bin.</summary>
internal static class RecycleBin
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>
    /// Moves items to the recycle bin, a folder with everything in it as one item. Windows deletes for good what the bin
    /// has no room for, and everything when the person turned the bin off. So this is only for files that exist elsewhere.
    /// What Windows could not move stays where it was.
    /// </summary>
    /// <param name="paths">The full paths. None of them may be in a drive that Windows still knows as one.</param>
    public static void Take(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        // The part of Windows that does this works only on a thread of this kind.
        Thread thread = new(() => Move(paths)) { IsBackground = true, Name = "Recycle bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        int left = paths.Count(Path.Exists);

        if (left > 0)
        {
            Logger.Warn("{0} of {1} items could not go to the recycle bin and stayed", left, paths.Count);
        }
    }

    private static unsafe void Move(IReadOnlyList<string> paths)
    {
        IFileOperation* operation = null;

        try
        {
            PInvoke.CoCreateInstance(typeof(FileOperation).GUID, null, CLSCTX.CLSCTX_ALL, out operation).ThrowOnFailure();

            // Nothing is asked and nothing shown: the person already chose this in the app.
            operation->SetOperationFlags(
                FILEOPERATION_FLAGS.FOFX_RECYCLEONDELETE
                | FILEOPERATION_FLAGS.FOF_NOCONFIRMATION
                | FILEOPERATION_FLAGS.FOF_NOERRORUI
                | FILEOPERATION_FLAGS.FOF_SILENT
                | FILEOPERATION_FLAGS.FOF_NO_CONNECTED_ELEMENTS);

            foreach (string path in paths)
            {
                Add(operation, path);
            }

            operation->PerformOperations();
        }
        catch (Exception e)
        {
            // Whatever it is, it must not end the app from this thread. The files are still there, and are reported as such.
            Logger.Warn(e, "The recycle bin could not be used");
        }
        finally
        {
            if (operation is not null)
            {
                operation->Release();
            }
        }
    }

    private static unsafe void Add(IFileOperation* operation, string path)
    {
        void* item;
        Guid kind = IShellItem.IID_Guid;

        fixed (char* name = path)
        {
            HRESULT found = PInvoke.SHCreateItemFromParsingName(name, null, &kind, &item);

            if (found.Failed)
            {
                Logger.Warn("An item could not be found for the recycle bin: {0}", found);
                return;
            }
        }

        try
        {
            operation->DeleteItem((IShellItem*)item, null);
        }
        finally
        {
            ((IShellItem*)item)->Release();
        }
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace CloudDrives;

/// <summary>Opens files and folders by Windows' own calls, without ever following a link.</summary>
internal static unsafe class FileHandles
{
    /// <summary>Lets others do anything with the item meanwhile.</summary>
    public const FILE_SHARE_MODE ShareAll = FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE;

    /// <summary>Lets others do anything but write to it. Opening fails while a program has it open for writing.</summary>
    public const FILE_SHARE_MODE ShareReading = FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_DELETE;

    private const uint Synchronize = 0x00100000;

    /// <summary>Opens an item that is there.</summary>
    /// <param name="path">The item.</param>
    /// <param name="access">What is going to be done with it.</param>
    /// <param name="sharing">What other programs may do meanwhile.</param>
    /// <returns>The item, or null when there is nothing there.</returns>
    /// <exception cref="IOException">It is in use, or Windows refused.</exception>
    public static SafeFileHandle? Open(string path, FILE_ACCESS_RIGHTS access, FILE_SHARE_MODE sharing)
    {
        SafeFileHandle handle = PInvoke.CreateFile(
            Placeholders.LongPath(path),
            (uint)access | Synchronize,
            sharing,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT,
            null);

        if (!handle.IsInvalid)
        {
            return handle;
        }

        int error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        return error is (int)WIN32_ERROR.ERROR_FILE_NOT_FOUND or (int)WIN32_ERROR.ERROR_PATH_NOT_FOUND ? null : throw Failure(error);
    }

    /// <summary>
    /// Deletes exactly the item that is open, even if something else has its name by now. Fails for a folder that is not
    /// empty.
    /// </summary>
    /// <param name="handle">The item, opened with the right to delete it.</param>
    /// <exception cref="IOException">Windows refused.</exception>
    public static void Delete(SafeFileHandle handle)
    {
        FILE_DISPOSITION_INFO_EX info = new()
        {
            Flags = FILE_DISPOSITION_INFO_EX_FLAGS.FILE_DISPOSITION_FLAG_DELETE
                | FILE_DISPOSITION_INFO_EX_FLAGS.FILE_DISPOSITION_FLAG_POSIX_SEMANTICS
                | FILE_DISPOSITION_INFO_EX_FLAGS.FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE,
        };

        Set(handle, FILE_INFO_BY_HANDLE_CLASS.FileDispositionInfoEx, info);
    }

    /// <summary>Asks Windows something about an item that is open.</summary>
    /// <typeparam name="T">The form of the answer.</typeparam>
    /// <exception cref="IOException">Windows refused.</exception>
    public static T Get<T>(SafeFileHandle handle, FILE_INFO_BY_HANDLE_CLASS question)
        where T : unmanaged
    {
        T answer;

        if (!PInvoke.GetFileInformationByHandleEx((HANDLE)handle.DangerousGetHandle(), question, &answer, (uint)sizeof(T)))
        {
            throw Failure(Marshal.GetLastPInvokeError());
        }

        return answer;
    }

    /// <summary>Changes something about an item that is open.</summary>
    /// <exception cref="IOException">Windows refused.</exception>
    public static void Set<T>(SafeFileHandle handle, FILE_INFO_BY_HANDLE_CLASS what, T value)
        where T : unmanaged
    {
        if (!PInvoke.SetFileInformationByHandle((HANDLE)handle.DangerousGetHandle(), what, &value, (uint)sizeof(T)))
        {
            throw Failure(Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>The disk's own number for a file or folder, as text.</summary>
    public static string Name(FILE_ID_128 id) => Convert.ToHexStringLower(new ReadOnlySpan<byte>(&id, sizeof(FILE_ID_128)));

    /// <summary>Whether something failed because a program has the item open in a way that does not go with it.</summary>
    public static bool IsInUse(IOException e) =>
        Code(e) is (int)WIN32_ERROR.ERROR_SHARING_VIOLATION or (int)WIN32_ERROR.ERROR_LOCK_VIOLATION;

    /// <summary>Windows' own number for what went wrong.</summary>
    public static int Code(IOException e) => e.HResult & 0xFFFF;

    /// <summary>Turns Windows' number for what went wrong into an exception.</summary>
    public static IOException Failure(int error) => new(new Win32Exception(error).Message, unchecked((int)0x80070000) | error);
}

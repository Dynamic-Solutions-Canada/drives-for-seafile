using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SeafileSync.Objects;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.CloudFilters;
using Windows.Win32.Storage.FileSystem;

namespace CloudDrives;

/// <summary>What other programs may do with an item while this one has it open.</summary>
internal enum Others
{
    /// <summary>Anything. It may change at any moment.</summary>
    MayWrite,

    /// <summary>Only read it. Opening fails while a program has it open for writing.</summary>
    MayRead,

    /// <summary>Nothing. Opening fails while any program has it open.</summary>
    StayOut,
}

/// <summary>
/// One file or folder on this computer, held open to look at it, or to change it as a placeholder. What it says about
/// the item was true when it was opened, and stays true for as long as others are kept from writing.
/// </summary>
internal sealed unsafe class OpenedItem : IDisposable
{
    /// <summary>The most Windows keeps with a placeholder.</summary>
    private const int LongestIdentity = 4096;

    private const uint Synchronize = 0x00100000;

    private readonly SafeFileHandle _handle;
    private bool _hasNewContents;

    private OpenedItem(SafeFileHandle handle)
    {
        _handle = handle;
        Look();
    }

    /// <summary>What it stands for. Null for anything this app did not make.</summary>
    public PlaceholderIdentity? Identity { get; private set; }

    public bool IsPlaceholder { get; private set; }

    /// <summary>Windows' own mark that nobody touched the item since this app last looked after it.</summary>
    public bool IsInSync { get; private set; }

    public FileAttributes Attributes { get; private set; }

    public long Size { get; private set; }

    /// <summary>When it was last changed, in seconds since 1970 (UTC).</summary>
    public long Modified { get; private set; }

    /// <summary>
    /// Changes whenever a file does. One exception: while a program keeps a file open and goes on writing, Windows may
    /// count that only once it is closed.
    /// </summary>
    public string Stamp { get; private set; } = string.Empty;

    /// <summary>
    /// Whether a file still has the contents its identity names. Renaming takes Windows' mark away, so without it the
    /// size, the date and the count of written bytes decide.
    /// </summary>
    public bool IsUnchanged => Identity is { FileId: not null } identity
        && identity.Size == Size
        && identity.Modified == Modified
        && (IsInSync || !_hasNewContents);

    /// <summary>
    /// Whether a file got another date and nothing else. That is certain only while part of its contents is not here:
    /// Windows brings in all of a file before anyone can write to it.
    /// </summary>
    public bool HasOnlyNewDate => Identity is { FileId: not null } identity
        && identity.Size == Size
        && identity.Modified != Modified
        && !_hasNewContents
        && Attributes.HasFlag(Placeholders.NotFullyHere);

    private HANDLE Handle => (HANDLE)_handle.DangerousGetHandle();

    /// <summary>Opens an item without following links and without downloading anything.</summary>
    /// <param name="path">The item.</param>
    /// <param name="others">What other programs may do meanwhile.</param>
    /// <param name="toDelete">Whether <see cref="Delete"/> is going to be used.</param>
    /// <returns>The item, or null when there is nothing there.</returns>
    /// <exception cref="IOException">It is in use, or Windows refused.</exception>
    public static OpenedItem? Open(string path, Others others, bool toDelete = false)
    {
        // This asks for the right to change the item's permissions rather than to write to it. Cloud Files accepts
        // either, and in a read-only library only the first is allowed.
        uint access = (uint)(FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES | FILE_ACCESS_RIGHTS.WRITE_DAC) | Synchronize;
        FILE_SHARE_MODE sharing = FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE;

        if (others != Others.MayWrite)
        {
            // Windows only compares sharing between programs that asked for the contents, so ask for them.
            access |= (uint)FILE_ACCESS_RIGHTS.FILE_READ_DATA;
            sharing = others == Others.StayOut ? FILE_SHARE_MODE.FILE_SHARE_NONE : FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_DELETE;
        }

        if (toDelete)
        {
            access |= (uint)FILE_ACCESS_RIGHTS.DELETE;
        }

        SafeFileHandle handle = PInvoke.CreateFile(
            Placeholders.LongPath(path),
            access,
            sharing,
            null,
            FILE_CREATION_DISPOSITION.OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT,
            null);

        if (!handle.IsInvalid)
        {
            return new OpenedItem(handle);
        }

        int error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        return error is (int)WIN32_ERROR.ERROR_FILE_NOT_FOUND or (int)WIN32_ERROR.ERROR_PATH_NOT_FOUND ? null : throw Failure(error);
    }

    /// <summary>Whether opening failed because a program has the item open in a way that does not go with it.</summary>
    public static bool IsInUse(IOException e) =>
        (e.HResult & 0xFFFF) is (int)WIN32_ERROR.ERROR_SHARING_VIOLATION or (int)WIN32_ERROR.ERROR_LOCK_VIOLATION;

    public void Dispose() => _handle.Dispose();

    /// <summary>Whether it is this item of a library.</summary>
    public bool Is(string libraryId, long key) => Identity is { } identity && identity.LibraryId == libraryId && identity.Key == key;

    /// <summary>
    /// Records what the item stands for from now on, and makes an ordinary file or folder a placeholder for that. Its
    /// contents stay.
    /// </summary>
    /// <param name="identity">What it stands for.</param>
    /// <param name="isSame">
    /// Whether it is now the same as on the server. A file then gets the identity's date too, if it has another.
    /// </param>
    public void Become(PlaceholderIdentity identity, bool isSame)
    {
        CF_FS_METADATA metadata = new() { FileSize = Size };
        metadata.BasicInfo.LastWriteTime = FileDates.ToFileTime(identity.Modified);
        bool newDate = isSame && identity.FileId is not null && identity.Modified != Modified;
        byte[] bytes = identity.ToBytes();

        fixed (byte* pointer = bytes)
        {
            if (!IsPlaceholder)
            {
                CF_CONVERT_FLAGS flags = isSame ? CF_CONVERT_FLAGS.CF_CONVERT_FLAG_MARK_IN_SYNC : CF_CONVERT_FLAGS.CF_CONVERT_FLAG_NONE;
                PInvoke.CfConvertToPlaceholder(Handle, pointer, (uint)bytes.Length, flags, null, null).ThrowOnFailure();
            }

            if (IsPlaceholder || newDate)
            {
                CF_UPDATE_FLAGS flags = isSame ? CF_UPDATE_FLAGS.CF_UPDATE_FLAG_MARK_IN_SYNC : CF_UPDATE_FLAGS.CF_UPDATE_FLAG_NONE;
                PInvoke.CfUpdatePlaceholder(Handle, newDate ? &metadata : null, pointer, (uint)bytes.Length, null, 0, flags, null, null).ThrowOnFailure();
            }
        }

        Look();
    }

    /// <summary>Gives an unchanged file other contents, by dropping those that are here and naming the new ones.</summary>
    /// <param name="identity">What it stands for from now on.</param>
    /// <param name="item">Its new size and date.</param>
    /// <returns>Whether it is always to be kept on this computer, so that the new contents have to be downloaded.</returns>
    public bool Replace(PlaceholderIdentity identity, FolderEntry item)
    {
        CF_FS_METADATA metadata = Placeholders.MetadataOf(item);
        // Zero leaves the attributes alone. Any other value would also wipe the "always keep" mark, which is one of them.
        metadata.BasicInfo.FileAttributes = 0;
        bool isKept = Attributes.HasFlag(Placeholders.AlwaysKeep);
        byte[] bytes = identity.ToBytes();
        HRESULT result;

        if (isKept)
        {
            // Windows refuses to drop anything from a file that is always to be kept, out of date or not.
            SetKept(CF_PIN_STATE.CF_PIN_STATE_UNSPECIFIED);
        }

        fixed (byte* pointer = bytes)
        {
            CF_UPDATE_FLAGS flags = CF_UPDATE_FLAGS.CF_UPDATE_FLAG_MARK_IN_SYNC | CF_UPDATE_FLAGS.CF_UPDATE_FLAG_DEHYDRATE;
            result = PInvoke.CfUpdatePlaceholder(Handle, &metadata, pointer, (uint)bytes.Length, null, 0, flags, null, null);
        }

        if (isKept)
        {
            SetKept(CF_PIN_STATE.CF_PIN_STATE_PINNED);
        }

        result.ThrowOnFailure();
        Look();
        return isKept;
    }

    /// <summary>
    /// Records that a folder's contents have been listed, so that Windows does not ask for them when it is opened.
    /// </summary>
    public void MarkListed()
    {
        CF_UPDATE_FLAGS flags = CF_UPDATE_FLAGS.CF_UPDATE_FLAG_DISABLE_ON_DEMAND_POPULATION | CF_UPDATE_FLAGS.CF_UPDATE_FLAG_MARK_IN_SYNC;
        PInvoke.CfUpdatePlaceholder(Handle, null, null, 0, null, 0, flags, null, null).ThrowOnFailure();
    }

    /// <summary>Downloads the whole of a file and waits for it.</summary>
    public void Download() => PInvoke.CfHydratePlaceholder(Handle, 0, -1, CF_HYDRATE_FLAGS.CF_HYDRATE_FLAG_NONE, null).ThrowOnFailure();

    /// <summary>Drops a file's downloaded contents, keeping the placeholder. Windows refuses for a changed file.</summary>
    public void FreeUpSpace() => PInvoke.CfDehydratePlaceholder(Handle, 0, -1, CF_DEHYDRATE_FLAGS.CF_DEHYDRATE_FLAG_NONE, null).ThrowOnFailure();

    /// <summary>
    /// Deletes exactly this item, even if something else has its name by now. Needs it to be opened for that. Fails for
    /// a folder that is not empty.
    /// </summary>
    /// <exception cref="IOException">Windows refused.</exception>
    public void Delete()
    {
        FILE_DISPOSITION_INFO_EX info = new()
        {
            Flags = FILE_DISPOSITION_INFO_EX_FLAGS.FILE_DISPOSITION_FLAG_DELETE
                | FILE_DISPOSITION_INFO_EX_FLAGS.FILE_DISPOSITION_FLAG_POSIX_SEMANTICS
                | FILE_DISPOSITION_INFO_EX_FLAGS.FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE,
        };

        if (!PInvoke.SetFileInformationByHandle(Handle, FILE_INFO_BY_HANDLE_CLASS.FileDispositionInfoEx, &info, (uint)sizeof(FILE_DISPOSITION_INFO_EX)))
        {
            throw Failure(Marshal.GetLastPInvokeError());
        }
    }

    private static IOException Failure(int error) => new(new Win32Exception(error).Message, unchecked((int)0x80070000) | error);

    private void SetKept(CF_PIN_STATE state) =>
        PInvoke.CfSetPinState(Handle, state, CF_SET_PIN_FLAGS.CF_SET_PIN_FLAG_NONE, null).ThrowOnFailure();

    /// <summary>Reads everything this class says about the item.</summary>
    private void Look()
    {
        BY_HANDLE_FILE_INFORMATION file;

        if (!PInvoke.GetFileInformationByHandle(Handle, &file))
        {
            int error = Marshal.GetLastPInvokeError();
            Dispose();
            throw Failure(error);
        }

        long written = ((long)file.ftLastWriteTime.dwHighDateTime << 32) | (uint)file.ftLastWriteTime.dwLowDateTime;
        Attributes = (FileAttributes)file.dwFileAttributes;
        Size = ((long)file.nFileSizeHigh << 32) | file.nFileSizeLow;
        Modified = FileDates.ToSeconds(written);
        Stamp = $"{ReadChangeNumber()} {written} {Size}";
        LookAtPlaceholder();
    }

    private void LookAtPlaceholder()
    {
        int length = sizeof(CF_PLACEHOLDER_STANDARD_INFO) + LongestIdentity;
        byte* buffer = stackalloc byte[length];
        uint returned;
        HRESULT result = PInvoke.CfGetPlaceholderInfo(Handle, CF_PLACEHOLDER_INFO_CLASS.CF_PLACEHOLDER_INFO_STANDARD, buffer, (uint)length, &returned);

        IsPlaceholder = result.Succeeded;

        if (!IsPlaceholder)
        {
            (Identity, IsInSync, _hasNewContents) = (null, false, true);
            return;
        }

        CF_PLACEHOLDER_STANDARD_INFO* info = (CF_PLACEHOLDER_STANDARD_INFO*)buffer;
        ReadOnlySpan<byte> bytes = new((byte*)&info->FileIdentity, (int)Math.Min(info->FileIdentityLength, LongestIdentity));
        Identity = PlaceholderIdentity.TryRead(bytes, out PlaceholderIdentity? identity) ? identity : null;
        IsInSync = info->InSyncState == CF_IN_SYNC_STATE.CF_IN_SYNC_STATE_IN_SYNC;
        _hasNewContents = info->ModifiedDataSize != 0;
    }

    /// <summary>The disk's own number for the last change to the file, or 0 when the disk keeps none.</summary>
    private long ReadChangeNumber()
    {
        // The number's place in the record, which Windows calls USN_RECORD_V2 and has not changed since Windows 2000.
        const int place = 24;
        const int longestRecord = 1024;
        byte* buffer = stackalloc byte[longestRecord];
        uint returned;
        bool found = PInvoke.DeviceIoControl(Handle, PInvoke.FSCTL_READ_FILE_USN_DATA, null, 0, buffer, longestRecord, &returned, null);
        return found && returned >= place + sizeof(long) ? *(long*)(buffer + place) : 0;
    }
}

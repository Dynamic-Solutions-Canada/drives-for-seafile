using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using NLog;
using SeafileSync.Folders;
using SeafileSync.Sync;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.FileSystem;

namespace CloudDrives;

/// <summary>
/// The computer's disk, for syncing ordinary folders. Whatever changes a file first opens it, so that what was looked at and
/// what is changed is certain to be the same file, and nobody can write to it in between.
/// </summary>
internal sealed unsafe partial class WindowsDisk : IDisk
{
    /// <summary>What a person can set on a file, which a new version of it takes over.</summary>
    private const FileAttributes Settable =
        FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>On a file whose contents would have to be fetched from somewhere when it is read.</summary>
    private const FileAttributes NotHere = FileAttributes.Offline | (FileAttributes)0x00040000 | Placeholders.NotFullyHere;

    private const FILE_ACCESS_RIGHTS Looking = FILE_ACCESS_RIGHTS.FILE_READ_ATTRIBUTES;

    public WindowsDisk() => ShowPlaceholders();

    /// <inheritdoc/>
    /// <remarks>The disk counts finer, but the clock it reads moves on about 64 times a second on some computers.</remarks>
    public TimeSpan ClockStep { get; } = TimeSpan.FromMilliseconds(100);

    public IReadOnlyList<DiskItem> List(string folder)
    {
        const int bufferSize = 64 * 1024;
        using SafeFileHandle handle = FileHandles.Open(folder, Looking | FILE_ACCESS_RIGHTS.FILE_LIST_DIRECTORY, FileHandles.ShareAll)
            ?? throw new DirectoryNotFoundException(folder);

        if (Look(handle, folder).Kind != LocalKind.Folder)
        {
            // Opened like this, a link to a folder looks empty, which must never pass for a folder that is.
            throw new IOException("It is no ordinary folder.");
        }

        List<DiskItem> items = [];

        // As numbers of eight bytes, because Windows wants them at such addresses.
        ulong[] buffer = new ulong[bufferSize / sizeof(ulong)];
        FILE_INFO_BY_HANDLE_CLASS question = FILE_INFO_BY_HANDLE_CLASS.FileIdExtdDirectoryRestartInfo;

        fixed (ulong* start = buffer)
        {
            while (PInvoke.GetFileInformationByHandleEx((HANDLE)handle.DangerousGetHandle(), question, start, bufferSize))
            {
                question = FILE_INFO_BY_HANDLE_CLASS.FileIdExtdDirectoryInfo;
                AddItems(folder, (byte*)start, items);
            }

            int error = Marshal.GetLastPInvokeError();

            // Half a folder must never pass for a whole one, or the rest would look deleted.
            return error == (int)WIN32_ERROR.ERROR_NO_MORE_FILES ? items : throw FileHandles.Failure(error);
        }
    }

    public DiskItem? Find(string path, bool whileQuiet = false)
    {
        using SafeFileHandle? handle = whileQuiet ? OpenQuiet(path, Looking) : FileHandles.Open(path, Looking, FileHandles.ShareAll);
        return handle is null ? null : Look(handle, path);
    }

    public string? IdentityOf(string folder)
    {
        using SafeFileHandle? handle = FileHandles.Open(folder, Looking, FileHandles.ShareAll);

        if (handle is null || Look(handle, folder).Kind != LocalKind.Folder)
        {
            return null;
        }

        return IdentityOf(handle);
    }

    public bool IsStillUsual(string? usualFolder, string folder) => UsualFolders.IsStill(usualFolder, folder);

    /// <summary>The number of the disk and that of the item on it, with "-" between them.</summary>
    public static string IdentityOf(SafeFileHandle handle)
    {
        FILE_ID_INFO id = FileHandles.Get<FILE_ID_INFO>(handle, FILE_INFO_BY_HANDLE_CLASS.FileIdInfo);
        return $"{id.VolumeSerialNumber:x16}-{FileHandles.Name(id.FileId)}";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A file that is quiet is read a portion at a time, see <see cref="BriefFile"/>. One that a program has open is read at once,
    /// whatever is being written.
    /// </remarks>
    public DiskFile? Open(string path, bool whileQuiet)
    {
        if (!whileQuiet)
        {
            return OpenInUse(path);
        }

        // Nobody can write to it while this is open, so what is said about it belongs to what is read.
        using SafeFileHandle? quiet = OpenQuiet(path, Looking);

        if (quiet is null || Look(quiet, path) is not { Kind: LocalKind.File } item)
        {
            return null;
        }

        BriefFile contents = new(path);

        if (contents.Id == item.Id)
        {
            return new DiskFile(contents, item);
        }

        contents.Dispose();
        return null;
    }

    private static DiskFile? OpenInUse(string path)
    {
        SafeFileHandle? handle = FileHandles.Open(path, Looking | FILE_ACCESS_RIGHTS.FILE_READ_DATA, FileHandles.ShareAll);

        if (handle is null)
        {
            return null;
        }

        try
        {
            if (Look(handle, path) is { Kind: LocalKind.File } item)
            {
                return new DiskFile(new FileStream(handle, FileAccess.Read), item);
            }

            handle.Dispose();
            return null;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public DiskItem? MakeFolder(string path)
    {
        if (PInvoke.CreateDirectory(Placeholders.LongPath(path), null))
        {
            return Find(path);
        }

        int error = Marshal.GetLastPInvokeError();
        return error == (int)WIN32_ERROR.ERROR_ALREADY_EXISTS ? null : throw FileHandles.Failure(error);
    }

    public DiskItem Move(string from, string to)
    {
        using SafeFileHandle handle = OpenToChange(from, FILE_ACCESS_RIGHTS.DELETE) ?? throw new FileNotFoundException(from);
        Rename(handle, to, replaces: false);
        return Look(handle, to);
    }

    public bool Put(string download, string path, DiskItem? replaced)
    {
        // From here to the end nobody can write to the file that is replaced.
        using SafeFileHandle? there = replaced is null ? null : OpenQuiet(path, Looking | FILE_ACCESS_RIGHTS.DELETE);

        if (replaced is not null && (there is null || Look(there, path).Stamp != replaced.Stamp))
        {
            return false;
        }

        if (there is not null)
        {
            TakeOverSecrecy(there, path, download);
        }

        using SafeFileHandle arrived = OpenToChange(download, FILE_ACCESS_RIGHTS.DELETE | FILE_ACCESS_RIGHTS.FILE_WRITE_ATTRIBUTES | FILE_ACCESS_RIGHTS.FILE_APPEND_DATA) ?? throw new FileNotFoundException(download);
        FILE_BASIC_INFO hidden = FileHandles.Get<FILE_BASIC_INFO>(arrived, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo);
        FileHandles.Set(arrived, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo, Appearance(there));

        try
        {
            Rename(arrived, path, replaces: replaced is not null);
        }
        catch (IOException e)
        {
            // It goes on waiting as if nothing had been tried, its times included, so it need not be downloaded again.
            FileHandles.Set(arrived, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo, hidden);

            if (replaced is null && FileHandles.Code(e) is (int)WIN32_ERROR.ERROR_ALREADY_EXISTS or (int)WIN32_ERROR.ERROR_FILE_EXISTS)
            {
                return false;
            }

            throw;
        }

        // What the app remembers can be on another disk. If the power failed and only that had been written down, the file
        // would look deleted at the next start.
        if (!PInvoke.FlushFileBuffers(arrived))
        {
            Logger.Info("The name of a new file could not be written down at once: {0}", Marshal.GetLastPInvokeErrorMessage());
        }

        return true;
    }

    /// <summary>
    /// Gives a download what keeps others from reading the file that it replaces: Windows' encryption, and rights that someone
    /// gave to this very file. A new file only has what comes from its folder.
    /// </summary>
    /// <exception cref="IOException">That is not possible, and then the old version stays.</exception>
    private static void TakeOverSecrecy(SafeFileHandle there, string path, string download)
    {
        if (AttributesOf(there).HasFlag(FileAttributes.Encrypted) && !File.GetAttributes(Placeholders.LongPath(download)).HasFlag(FileAttributes.Encrypted))
        {
            if (!PInvoke.EncryptFile(Placeholders.LongPath(download)))
            {
                throw FileHandles.Failure(Marshal.GetLastPInvokeError());
            }
        }

        FileSecurity rights = new FileInfo(path).GetAccessControl(AccessControlSections.Access);

        if (rights.AreAccessRulesProtected || rights.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)).Count > 0)
        {
            FileSecurity same = new();
            same.SetSecurityDescriptorSddlForm(rights.GetSecurityDescriptorSddlForm(AccessControlSections.Access), AccessControlSections.Access);
            new FileInfo(download).SetAccessControl(same);
        }
    }

    public bool Delete(string path, DiskItem item)
    {
        bool isFolder = item.Kind == LocalKind.Folder;
        FILE_ACCESS_RIGHTS access = Looking | FILE_ACCESS_RIGHTS.DELETE;
        using SafeFileHandle? handle = isFolder ? OpenToChange(path, access) : OpenQuiet(path, access);

        if (handle is null || Look(handle, path) is not { } there || there.Kind != item.Kind || (isFolder ? there.Id != item.Id : there.Stamp != item.Stamp))
        {
            return false;
        }

        FileHandles.Delete(handle);
        return true;
    }

    public DiskItem? SetDate(string path, DiskItem item, long modified)
    {
        using SafeFileHandle? handle = OpenQuiet(path, Looking | FILE_ACCESS_RIGHTS.FILE_WRITE_ATTRIBUTES);

        if (handle is null || Look(handle, path).Stamp != item.Stamp)
        {
            return null;
        }

        // Zero leaves everything else as it is.
        FileHandles.Set(handle, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo, new FILE_BASIC_INFO { LastWriteTime = FileDates.ToFileTime(modified) });
        return Look(handle, path);
    }

    /// <inheritdoc/>
    /// <remarks>This also works while a program has the file open, and then counts from the next time that one opens it.</remarks>
    public DiskItem? SetReadOnly(string path, DiskItem item, bool isReadOnly)
    {
        using SafeFileHandle? handle = OpenToChange(path, FILE_ACCESS_RIGHTS.FILE_WRITE_ATTRIBUTES);

        if (handle is null || Look(handle, path).Stamp != item.Stamp)
        {
            return null;
        }

        FileAttributes before = AttributesOf(handle);
        FileAttributes after = isReadOnly ? before | FileAttributes.ReadOnly : before & ~FileAttributes.ReadOnly;

        if (after != before)
        {
            FileHandles.Set(handle, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo, new FILE_BASIC_INFO { FileAttributes = Given(after) });
        }

        return Look(handle, path);
    }

    public Stream OpenDownload(string path)
    {
        // The person may delete the folder around it at any time.
        SafeFileHandle handle = PInvoke.CreateFile(
            Placeholders.LongPath(path),
            (uint)FILE_ACCESS_RIGHTS.FILE_GENERIC_WRITE,
            FileHandles.ShareAll,
            null,
            FILE_CREATION_DISPOSITION.OPEN_ALWAYS,
            FILE_FLAGS_AND_ATTRIBUTES.FILE_ATTRIBUTE_HIDDEN | FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT,
            null);

        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw FileHandles.Failure(error);
        }

        FileStream download = new(handle, FileAccess.Write);
        download.Seek(0, SeekOrigin.End);
        return download;
    }

    public void Secure(Stream download) => ((FileStream)download).Flush(flushToDisk: true);

    public long FreeSpace(string folder)
    {
        ulong available;

        fixed (char* path = Placeholders.LongPath(folder))
        {
            if (!PInvoke.GetDiskFreeSpaceEx(path, &available, null, null))
            {
                throw FileHandles.Failure(Marshal.GetLastPInvokeError());
            }
        }

        return (long)Math.Min(available, long.MaxValue);
    }

    /// <summary>
    /// The full path that a folder really has, without links, short names or drive letters that stand for another folder. Null
    /// when it is not there.
    /// </summary>
    public static string? RealPath(string folder)
    {
        using SafeFileHandle handle = OpenToLook(folder);
        return handle.IsInvalid ? null : RealPath(handle);
    }

    /// <summary>
    /// The same path as Windows names it in its questions about files that are online: from the root of the disk, without
    /// saying which disk. A disk can be a folder of another one, and then its letter is no start of the path.
    /// </summary>
    public static string? PathOnDisk(string folder)
    {
        using SafeFileHandle handle = OpenToLook(folder);
        return handle.IsInvalid ? null : FinalPath(handle, GETFINALPATHNAMEBYHANDLE_FLAGS.VOLUME_NAME_NONE);
    }

    private static SafeFileHandle OpenToLook(string folder) => PInvoke.CreateFile(
        Placeholders.LongPath(folder),
        (uint)Looking,
        FileHandles.ShareAll,
        null,
        FILE_CREATION_DISPOSITION.OPEN_EXISTING,
        FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS,
        null);

    /// <summary>The full path of an item that is open, or null when Windows does not say.</summary>
    public static string? RealPath(SafeFileHandle handle)
    {
        const string start = @"\\?\";

        if (FinalPath(handle, GETFINALPATHNAMEBYHANDLE_FLAGS.VOLUME_NAME_DOS) is not { } real)
        {
            return null;
        }

        return real.StartsWith(start + @"UNC\", StringComparison.Ordinal) ? @"\\" + real[(start.Length + 4)..] : real[start.Length..];
    }

    private static string? FinalPath(SafeFileHandle handle, GETFINALPATHNAMEBYHANDLE_FLAGS form)
    {
        const int longestPath = 32768;
        char[] buffer = new char[longestPath];
        uint length;

        fixed (char* path = buffer)
        {
            length = PInvoke.GetFinalPathNameByHandle((HANDLE)handle.DangerousGetHandle(), path, longestPath, GETFINALPATHNAMEBYHANDLE_FLAGS.FILE_NAME_NORMALIZED | form);
        }

        return length is 0 or >= longestPath ? null : new string(buffer, 0, (int)length);
    }

    /// <summary>Opens a file while making sure that no program has it open for writing, and keeps it so.</summary>
    /// <exception cref="FileInUseException">A program does.</exception>
    private static SafeFileHandle? OpenQuiet(string path, FILE_ACCESS_RIGHTS access)
    {
        try
        {
            // Windows only compares sharing between programs that asked for the contents, so ask for them.
            return FileHandles.Open(path, access | FILE_ACCESS_RIGHTS.FILE_READ_DATA, FileHandles.ShareReading);
        }
        catch (IOException e) when (FileHandles.IsInUse(e))
        {
            throw new FileInUseException(e.Message);
        }
    }

    private static SafeFileHandle? OpenToChange(string path, FILE_ACCESS_RIGHTS access)
    {
        try
        {
            return FileHandles.Open(path, access | Looking, FileHandles.ShareAll);
        }
        catch (IOException e) when (FileHandles.IsInUse(e))
        {
            throw new FileInUseException(e.Message);
        }
    }

    /// <summary>Gives the item that is open another name or place on the same disk, in one step.</summary>
    private static void Rename(SafeFileHandle handle, string path, bool replaces)
    {
        const uint replaceIfExists = 0x1;
        const uint evenIfOpen = 0x2;
        const uint evenIfReadOnly = 0x40;
        string target = Placeholders.LongPath(path);
        int nameLength = target.Length * sizeof(char);
        int size = sizeof(FILE_RENAME_INFO) + nameLength;
        ulong[] buffer = new ulong[(size / sizeof(ulong)) + 1];

        fixed (ulong* start = buffer)
        {
            FILE_RENAME_INFO* info = (FILE_RENAME_INFO*)start;
            info->Anonymous.Flags = replaces ? replaceIfExists | evenIfOpen | evenIfReadOnly : 0;
            info->FileNameLength = (uint)nameLength;
            target.CopyTo(new Span<char>(&info->FileName, target.Length));

            if (!PInvoke.SetFileInformationByHandle((HANDLE)handle.DangerousGetHandle(), FILE_INFO_BY_HANDLE_CLASS.FileRenameInfoEx, info, (uint)size))
            {
                throw FileHandles.Failure(Marshal.GetLastPInvokeError());
            }
        }
    }

    /// <summary>What a download is to look like once it is in place: like the file before it, or like any new file.</summary>
    private static FILE_BASIC_INFO Appearance(SafeFileHandle? replaced)
    {
        if (replaced is null)
        {
            return new FILE_BASIC_INFO { FileAttributes = (uint)FileAttributes.Archive };
        }

        FILE_BASIC_INFO there = FileHandles.Get<FILE_BASIC_INFO>(replaced, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo);
        return new FILE_BASIC_INFO { FileAttributes = Given((FileAttributes)there.FileAttributes), CreationTime = there.CreationTime };
    }

    /// <summary>Attributes in the form in which Windows takes them, where none at all would mean to leave them alone.</summary>
    private static uint Given(FileAttributes attributes) =>
        (attributes & Settable) is var settable && settable == 0 ? (uint)FileAttributes.Normal : (uint)settable;

    private static FileAttributes AttributesOf(SafeFileHandle handle) =>
        (FileAttributes)FileHandles.Get<FILE_BASIC_INFO>(handle, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo).FileAttributes;

    /// <summary>Reads what Windows says about an item that is open.</summary>
    private static DiskItem Look(SafeFileHandle handle, string path)
    {
        FILE_BASIC_INFO basic = FileHandles.Get<FILE_BASIC_INFO>(handle, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo);
        FILE_STANDARD_INFO standard = FileHandles.Get<FILE_STANDARD_INFO>(handle, FILE_INFO_BY_HANDLE_CLASS.FileStandardInfo);
        FILE_ATTRIBUTE_TAG_INFO tag = FileHandles.Get<FILE_ATTRIBUTE_TAG_INFO>(handle, FILE_INFO_BY_HANDLE_CLASS.FileAttributeTagInfo);
        FILE_ID_INFO id = FileHandles.Get<FILE_ID_INFO>(handle, FILE_INFO_BY_HANDLE_CLASS.FileIdInfo);
        FileAttributes attributes = (FileAttributes)tag.FileAttributes;

        return Describe(
            path,
            attributes,
            attributes.HasFlag(FileAttributes.ReparsePoint) ? tag.ReparseTag : 0,
            FileHandles.Name(id.FileId),
            standard.EndOfFile,
            basic.LastWriteTime,
            basic.ChangeTime);
    }

    /// <summary>Reads one part of the list of a folder.</summary>
    private static void AddItems(string folder, byte* start, List<DiskItem> items)
    {
        for (byte* current = start; ;)
        {
            FILE_ID_EXTD_DIR_INFO* info = (FILE_ID_EXTD_DIR_INFO*)current;
            string name = new((char*)&info->FileName, 0, (int)(info->FileNameLength / sizeof(char)));
            FileAttributes attributes = (FileAttributes)info->FileAttributes;

            if (name is not ("." or ".."))
            {
                items.Add(Describe(
                    Path.Combine(folder, name),
                    attributes,
                    // The field means nothing for an ordinary item.
                    attributes.HasFlag(FileAttributes.ReparsePoint) ? info->ReparsePointTag : 0,
                    FileHandles.Name(info->FileId),
                    info->EndOfFile,
                    info->LastWriteTime,
                    info->ChangeTime));
            }

            if (info->NextEntryOffset == 0)
            {
                return;
            }

            current += info->NextEntryOffset;
        }
    }

    private static DiskItem Describe(string path, FileAttributes attributes, uint tag, string id, long size, long written, long changed)
    {
        LocalKind kind = KindOf(path, attributes, tag);
        return new DiskItem(Path.GetFileName(path), kind, id, kind == LocalKind.File ? size : 0, Ticks(written), Ticks(changed));
    }

    /// <summary>
    /// What an item is to the sync. Another program's cloud folder in this one is left alone, and so is a file whose contents
    /// are not here. One that came out of a drive with all of its contents is as good as any.
    /// </summary>
    private static LocalKind KindOf(string path, FileAttributes attributes, uint tag)
    {
        LocalKind kind = ItemKinds.Of(attributes, tag);

        if ((attributes & NotHere) != 0 || (kind == LocalKind.Folder && ItemKinds.IsFromCloud(tag) && SyncRoots.IsInDrive(path)))
        {
            return LocalKind.Link;
        }

        return kind;
    }

    /// <summary>A time as Windows keeps it, in the form in which .NET counts. Impossible ones become the nearest possible.</summary>
    private static long Ticks(long fileTime) => Math.Clamp(fileTime, 0, DateTime.MaxValue.Ticks - DateTime.UnixEpoch.Ticks) + DateTime.FromFileTimeUtc(0).Ticks;

    /// <summary>
    /// Asks Windows to show what programs such as OneDrive made as what it is. To most programs it shows online files as
    /// ordinary ones, and reading those would download them.
    /// </summary>
    private static void ShowPlaceholders()
    {
        const sbyte expose = 2;
        SetPlaceholderMode(expose);
    }

    [LibraryImport("ntdll.dll", EntryPoint = "RtlSetProcessPlaceholderCompatibilityMode")]
    private static partial sbyte SetPlaceholderMode(sbyte mode);
}

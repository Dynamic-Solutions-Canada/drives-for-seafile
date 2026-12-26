using System.Runtime.InteropServices;
using SeafileSync.Folders;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>
/// Real files on this machine, for testing how ordinary folders are synced without Windows. As on Windows, names that differ
/// only in capital letters are the same name.
/// </summary>
/// <param name="top">The folder that is synced. Names above it are taken as they are.</param>
public sealed partial class LinuxDisk(string top) : IMachineDisk
{
    private const int NoFollow = 0x100;
    private const uint Everything = 0xFFF;
    private const int Here = -100;
    private const uint NoReplace = 1;

    public TimeSpan ClockStep { get; } = TimeSpan.FromMilliseconds(10);

    public IReadOnlyList<DiskItem> List(string folder) => [.. Directory.GetFileSystemEntries(Resolve(folder)).Select(Look).OfType<DiskItem>()];

    public DiskItem? Find(string path, bool whileQuiet = false) => Look(Resolve(path));

    public string? IdentityOf(string folder) => Look(Resolve(folder)) is { Kind: LocalKind.Folder } item ? item.Id : null;

    public DiskFile? Open(string path, bool whileQuiet)
    {
        string real = Resolve(path);

        return Look(real) is { Kind: LocalKind.File } item ? new DiskFile(new FileStream(real, FileMode.Open, FileAccess.Read), item) : null;
    }

    public DiskItem? MakeFolder(string path)
    {
        string real = Resolve(path);

        if (Look(real) is not null)
        {
            return null;
        }

        if (!Directory.Exists(Path.GetDirectoryName(real)))
        {
            throw new DirectoryNotFoundException(path);
        }

        Directory.CreateDirectory(real);
        return Look(real);
    }

    public DiskItem Move(string from, string to)
    {
        string source = Resolve(from);
        string there = Resolve(to);

        // Another name for the same thing is fine, as long as only its capital letters differ.
        string target = there == source ? Path.Combine(Path.GetDirectoryName(there)!, Path.GetFileName(to)) : there;

        if (source != target && RenameTo(Here, source, Here, target, NoReplace) != 0)
        {
            throw new IOException($"Moving '{from}' to '{to}' failed with error {Marshal.GetLastPInvokeError()}.");
        }

        return Look(target) ?? throw new FileNotFoundException(to);
    }

    public bool Put(string download, string path, DiskItem? replaced)
    {
        // The folder that a download waits in can have got other capitals in its name since.
        string source = Resolve(download);
        string target = Resolve(path);
        DiskItem? there = Look(target);

        if (there?.Stamp != replaced?.Stamp)
        {
            return false;
        }

        File.SetUnixFileMode(source, replaced is null ? File.GetUnixFileMode(source) : File.GetUnixFileMode(target));

        if (RenameTo(Here, source, Here, target, replaced is null ? NoReplace : 0) != 0)
        {
            throw new IOException($"Putting '{path}' in place failed with error {Marshal.GetLastPInvokeError()}.");
        }

        return true;
    }

    public bool Delete(string path, DiskItem item)
    {
        string real = Resolve(path);

        if (Look(real) is not { } there || (item.Kind == LocalKind.Folder ? there.Id != item.Id : there.Stamp != item.Stamp))
        {
            return false;
        }

        if (item.Kind == LocalKind.Folder)
        {
            Directory.Delete(real);
        }
        else
        {
            File.Delete(real);
        }

        return true;
    }

    public DiskItem? SetDate(string path, DiskItem item, long modified) =>
        Alter(path, item, real => File.SetLastWriteTimeUtc(real, DateTimeOffset.FromUnixTimeSeconds(modified).UtcDateTime));

    public DiskItem? SetReadOnly(string path, DiskItem item, bool isReadOnly) => Alter(path, item, real => RealFolder.SetWritable(real, !isReadOnly));

    public Stream OpenDownload(string path) => new FileStream(Resolve(path), FileMode.Append, FileAccess.Write);

    public void Secure(Stream download) => ((FileStream)download).Flush(flushToDisk: true);

    public long FreeSpace(string folder) => new DriveInfo(Resolve(folder)).AvailableFreeSpace;

    public void LinkAnother(string real, string name)
    {
        if (Link(real, name) != 0)
        {
            throw new IOException($"Giving '{real}' another name failed with error {Marshal.GetLastPInvokeError()}.");
        }
    }

    /// <inheritdoc/>
    /// <remarks>It looks for each name with any capital letters.</remarks>
    public string Resolve(string path)
    {
        if (path.Length <= top.Length)
        {
            return path;
        }

        string real = top;

        foreach (string name in path[(top.Length + 1)..].Split('/'))
        {
            string exact = Path.Combine(real, name);
            real = Path.Exists(exact) || !Directory.Exists(real)
                ? exact
                : Directory.GetFileSystemEntries(real).FirstOrDefault(other => Path.GetFileName(other).Equals(name, StringComparison.OrdinalIgnoreCase)) ?? exact;
        }

        return real;
    }

    public unsafe DiskItem? Look(string real)
    {
        Status status;

        if (Statx(Here, real, NoFollow, Everything, &status) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            const int notThere = 2;
            const int notAFolder = 20;
            return error is notThere or notAFolder ? null : throw new IOException($"Looking at '{real}' failed with error {error}.");
        }

        LocalKind kind = (status.Mode & 0xF000) switch
        {
            0x8000 => LocalKind.File,
            0x4000 => LocalKind.Folder,
            _ => LocalKind.Link,
        };

        return new DiskItem(
            Path.GetFileName(real),
            kind,
            $"{status.Number}-{status.Made.Ticks}",
            kind == LocalKind.File ? (long)status.Size : 0,
            status.Written.Ticks,
            status.Changed.Ticks);
    }

    private DiskItem? Alter(string path, DiskItem item, Action<string> change)
    {
        string real = Resolve(path);

        if (Look(real)?.Stamp != item.Stamp)
        {
            return null;
        }

        change(real);
        return Look(real);
    }

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial int Statx(int folder, string path, int flags, uint wanted, Status* status);

    [LibraryImport("libc", EntryPoint = "link", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Link(string existing, string name);

    [LibraryImport("libc", EntryPoint = "renameat2", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RenameTo(int fromFolder, string from, int toFolder, string to, uint flags);

    /// <summary>A time as Linux keeps it.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Time
    {
        public long Seconds;
        public uint Nanoseconds;
        public int Unused;

        public readonly long Ticks => DateTime.UnixEpoch.Ticks + (Seconds * TimeSpan.TicksPerSecond) + (Nanoseconds / 100);
    }

    /// <summary>What Linux says about a file. See "struct statx" in its documentation.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Status
    {
        [FieldOffset(28)]
        public ushort Mode;

        [FieldOffset(32)]
        public ulong Number;

        [FieldOffset(40)]
        public ulong Size;

        [FieldOffset(80)]
        public Time Made;

        [FieldOffset(96)]
        public Time Changed;

        [FieldOffset(112)]
        public Time Written;
    }
}

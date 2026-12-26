using System.ComponentModel;
using System.Runtime.InteropServices;
using CloudDrives;
using SeafileSync.Folders;

namespace SeafileSync.Tests;

/// <summary>What differs between the machines that the tests run on. The tests for Linux have one of their own.</summary>
internal static class Machine
{
    /// <summary>The machine's disk.</summary>
    /// <param name="top">The folder that is synced.</param>
    public static IMachineDisk DiskFor(string top) => new WindowsMachineDisk();
}

/// <summary>The disk as the app uses it, with what a test needs besides.</summary>
internal sealed partial class WindowsMachineDisk : IMachineDisk
{
    private readonly WindowsDisk _disk = new();

    public TimeSpan ClockStep => _disk.ClockStep;

    public string Resolve(string path) => path.Replace('/', '\\');

    public DiskItem? Look(string real) => _disk.Find(real);

    public void LinkAnother(string real, string name)
    {
        if (!CreateHardLink(name, real, 0))
        {
            throw new Win32Exception();
        }
    }

    public IReadOnlyList<DiskItem> List(string folder) => _disk.List(folder);

    public DiskItem? Find(string path, bool whileQuiet = false) => _disk.Find(path, whileQuiet);

    public string? IdentityOf(string folder) => _disk.IdentityOf(folder);

    public DiskFile? Open(string path, bool whileQuiet) => _disk.Open(path, whileQuiet);

    public DiskItem? MakeFolder(string path) => _disk.MakeFolder(path);

    public DiskItem Move(string from, string to) => _disk.Move(from, to);

    public bool Put(string download, string path, DiskItem? replaced) => _disk.Put(download, path, replaced);

    public bool Delete(string path, DiskItem item) => _disk.Delete(path, item);

    public DiskItem? SetDate(string path, DiskItem item, long modified) => _disk.SetDate(path, item, modified);

    public DiskItem? SetReadOnly(string path, DiskItem item, bool isReadOnly) => _disk.SetReadOnly(path, item, isReadOnly);

    public Stream OpenDownload(string path) => _disk.OpenDownload(path);

    public void Secure(Stream download) => _disk.Secure(download);

    public long FreeSpace(string folder) => _disk.FreeSpace(folder);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string name, string existing, nint reserved);
}

using SeafileSync.Folders;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>
/// The machine's disk as the app sees it in a test, where programs use the files at moments that the test chooses.
/// </summary>
/// <param name="disk">The disk.</param>
/// <param name="programs">Stands for the programs.</param>
public sealed class WatchedDisk(IDisk disk, IPrograms programs) : IDisk
{
    public TimeSpan ClockStep => disk.ClockStep;

    public IReadOnlyList<DiskItem> List(string folder)
    {
        programs.OnList(folder);
        return disk.List(folder);
    }

    public DiskItem? Find(string path, bool whileQuiet = false)
    {
        DiskItem? item = disk.Find(path, whileQuiet);
        ThrowIf(item is not null && whileQuiet && programs.IsInUse(path), path);
        return item;
    }

    public string? IdentityOf(string folder) => disk.IdentityOf(folder) is { } real ? programs.IdentityOf(folder, real) : null;

    public bool IsStillUsual(string? usualFolder, string folder) => programs.IsStillUsual && disk.IsStillUsual(usualFolder, folder);

    public DiskFile? Open(string path, bool whileQuiet)
    {
        if (disk.Open(path, whileQuiet) is not { } file)
        {
            return null;
        }

        if (whileQuiet && programs.IsInUse(path))
        {
            file.Dispose();
            throw new FileInUseException(path);
        }

        return file with { Contents = programs.OnOpen(path, file.Contents) };
    }

    public DiskItem? MakeFolder(string path)
    {
        programs.OnChange(path);

        lock (programs.AtOnce)
        {
            return programs.Refuses(path) ? null : disk.MakeFolder(path);
        }
    }

    public DiskItem Move(string from, string to)
    {
        programs.OnChange(from);
        ThrowIf(programs.IsInUse(from) || programs.KeepsName(from), from);

        lock (programs.AtOnce)
        {
            return disk.Move(from, to);
        }
    }

    public bool Put(string download, string path, DiskItem? replaced)
    {
        programs.OnChange(path);
        ThrowIf(programs.IsInUse(path), path);

        lock (programs.AtOnce)
        {
            return !programs.Refuses(path) && disk.Put(download, path, replaced);
        }
    }

    public bool Delete(string path, DiskItem item)
    {
        if (!DownloadNames.IsDownload(Path.GetFileName(path)))
        {
            programs.OnChange(path);
            ThrowIf(programs.IsInUse(path), path);
        }

        lock (programs.AtOnce)
        {
            return disk.Delete(path, item);
        }
    }

    public DiskItem? SetDate(string path, DiskItem item, long modified)
    {
        ThrowIf(programs.IsInUse(path), path);

        lock (programs.AtOnce)
        {
            return disk.SetDate(path, item, modified);
        }
    }

    /// <inheritdoc/>
    /// <remarks>This works also while a program has the file open.</remarks>
    public DiskItem? SetReadOnly(string path, DiskItem item, bool isReadOnly)
    {
        if (disk.SetReadOnly(path, item, isReadOnly) is not { } after)
        {
            return null;
        }

        programs.OnAccess(path, isReadOnly);
        return after;
    }

    public Stream OpenDownload(string path) => disk.OpenDownload(path);

    public void Secure(Stream download) => disk.Secure(download);

    public long FreeSpace(string folder)
    {
        long real = disk.FreeSpace(folder);
        return programs.FreeSpace ?? real;
    }

    private static void ThrowIf(bool isInUse, string path)
    {
        if (isInUse)
        {
            throw new FileInUseException(path);
        }
    }
}

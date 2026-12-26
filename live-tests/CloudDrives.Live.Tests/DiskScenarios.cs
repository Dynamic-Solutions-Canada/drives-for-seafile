using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using SeafileSync.Folders;
using SeafileSync.Sync;
using SeafileSync.Tests;
using static SeafileSync.Tests.Harness;

namespace CloudDrives.Tests;

/// <summary>What the app does to files in ordinary folders, with programs that really have them open.</summary>
internal sealed partial class DiskScenarios
{
    private readonly WindowsDisk _disk = new();

    public (string Name, Func<Task> Body)[] All =>
    [
        ("disk: a new version takes over what the person set on the file", In(KeepsAttributes)),
        ("disk: a new version is no less secret than the one it replaces", In(KeepsSecrecy)),
        ("disk: a download that cannot be put in place goes on waiting as it was", In(GoesOnWaiting)),
        ("disk: nothing is put over a file that changed or is open", In(ReplacesNothingElse)),
        ("disk: what a program has open is neither read nor deleted while it may be written to", In(LeavesOpenFiles)),
        ("disk: programs can save in every way while a file is being sent", In(LetsProgramsSave)),
        ("disk: a file that was replaced or changed is not deleted, dated or protected", In(TouchesNothingElse)),
        ("disk: links are seen and never followed", In(SeesLinks)),
        ("disk: a folder is told from another in its place, and found under its real name", In(KnowsFolders)),
        ("disk: long, odd and hidden names, and very old dates, are read as they are", In(ReadsOddities)),
        ("disk: a new date and new rights change nothing else", In(ChangesOnlyWhatWasAsked)),
        ("disk: a folder with thousands of items is listed whole", In(ListsLargeFolders)),
    ];

    private void KeepsSecrecy(string folder)
    {
        string path = Path.Combine(folder, "secret.txt");
        string plain = Path.Combine(folder, "plain.txt");
        File.WriteAllText(path, "old");
        File.WriteAllText(plain, "old");
        File.Encrypt(path);
        FileInfo file = new(path);
        FileSecurity rights = file.GetAccessControl();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rights.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
        file.SetAccessControl(rights);
        string wanted = file.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        string usual = new FileInfo(plain).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);

        Check(_disk.Put(Download(folder, "new"), path, _disk.Find(path)) && _disk.Put(Download(folder, "new"), plain, _disk.Find(plain)), "new versions to be put in place");
        Equal("new", File.ReadAllText(path), "contents");
        Check(File.GetAttributes(path).HasFlag(FileAttributes.Encrypted), "the file to be encrypted still");
        Equal(wanted, file.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access), "who may read it");
        Check(!File.GetAttributes(plain).HasFlag(FileAttributes.Encrypted), "another file not to be encrypted");
        Equal(usual, new FileInfo(plain).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access), "who may read the other");
    }

    private void KeepsAttributes(string folder)
    {
        string path = Path.Combine(folder, "a.txt");
        string download = Download(folder, "new");
        File.WriteAllText(path, "old");
        DateTime made = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        DateTime written = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetCreationTimeUtc(path, made);
        File.SetLastWriteTimeUtc(download, written);
        File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Archive);

        Check(_disk.Put(download, path, _disk.Find(path)), "the file to be replaced, although it is read-only");
        Equal("new", File.ReadAllText(path), "its contents");
        Equal(FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Archive, File.GetAttributes(path), "its attributes");
        Equal(made, File.GetCreationTimeUtc(path), "when it was made");
        Equal(written, File.GetLastWriteTimeUtc(path), "when it was changed");
        File.SetAttributes(path, FileAttributes.Normal);

        // A new file is not hidden, as the download was.
        string other = Path.Combine(folder, "b.txt");
        Check(_disk.Put(Download(folder, "b"), other, null), "a new file to be put in place");
        Equal(FileAttributes.Archive, File.GetAttributes(other), "the attributes of a new file");
        Same(["a.txt", "b.txt"], Directory.GetFiles(folder).Select(Path.GetFileName).Order()!, "the files");
    }

    private void GoesOnWaiting(string folder)
    {
        string path = Path.Combine(folder, "taken");
        string download = Download(folder, "new");
        DiskItem before = _disk.Find(download)!;
        File.WriteAllText(path, "somebody's");
        Thread.Sleep(50);
        Check(!_disk.Put(download, path, null), "a file in the place to be left alone");
        Equal(before, _disk.Find(download), "the download afterwards, its times included");

        File.Delete(path);
        Directory.CreateDirectory(path);
        Check(!_disk.Put(download, path, null), "a folder in the place to be left alone");
        Equal(before, _disk.Find(download), "the download after that");
        Equal("somebody's".Length > 0, Directory.Exists(path), "the folder to be there");
    }

    private void ReplacesNothingElse(string folder)
    {
        string path = Path.Combine(folder, "a.txt");
        string download = Download(folder, "new");
        File.WriteAllText(path, "old");
        DiskItem before = _disk.Find(path)!;
        DateTime written = File.GetLastWriteTimeUtc(path);

        // The same length and the same date, as some programs leave them.
        Thread.Sleep(50);
        File.WriteAllText(path, "OLD");
        File.SetLastWriteTimeUtc(path, written);
        Check(!_disk.Put(download, path, before), "a file that changed since to be left alone");
        Equal("OLD", File.ReadAllText(path), "its contents");

        DiskItem now = _disk.Find(path)!;

        using (FileStream open = new(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            Fails<FileInUseException>(() => _disk.Put(download, path, now), "replacing what a program is writing to");
        }

        using (FileStream open = new(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Fails<IOException>(() => _disk.Put(download, path, now), "replacing what a program keeps in place");
        }

        // A program that reads it and lets others delete it goes on reading the old one.
        using (FileStream open = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Check(_disk.Put(download, path, now), "a file to be replaced that is only read");
            Equal("OLD", new StreamReader(open).ReadToEnd(), "what that program reads");
        }

        Equal("new", File.ReadAllText(path), "the file in the end");
    }

    private void LeavesOpenFiles(string folder)
    {
        string path = Path.Combine(folder, "a.txt");
        File.WriteAllText(path, "text");
        DiskItem item = _disk.Find(path)!;

        foreach (FileShare share in new[] { FileShare.None, FileShare.Read, FileShare.ReadWrite | FileShare.Delete })
        {
            using FileStream open = new(path, FileMode.Open, FileAccess.ReadWrite, share);
            Fails<FileInUseException>(() => _disk.Open(path, whileQuiet: true)?.Dispose(), $"reading while a program writes, sharing {share}");
            Fails<FileInUseException>(() => _disk.Find(path, whileQuiet: true), $"looking at it for good, sharing {share}");
            Fails<FileInUseException>(() => _disk.Delete(path, item), $"deleting it, sharing {share}");
            Check(_disk.Find(path) is not null && _disk.List(folder).Count == 1, "it to be seen all the same");
        }

        using (DiskFile read = _disk.Open(path, whileQuiet: true)!)
        {
            // The person can save it while it is being sent, and replace or delete it.
            File.WriteAllText(path, "saved meanwhile");
            File.Move(path, path + " elsewhere");
            File.Delete(path + " elsewhere");
        }

        Check(!File.Exists(path) && _disk.Open(path, whileQuiet: true) is null && _disk.Find(path) is null, "nothing to be there");
    }

    private void LetsProgramsSave(string folder)
    {
        string path = Path.Combine(folder, "large.bin");
        string next = path + ".new";
        byte[] contents = RandomNumberGenerator.GetBytes(3_000_000);
        File.WriteAllBytes(path, contents);

        using (DiskFile whole = _disk.Open(path, whileQuiet: true)!)
        {
            Check(SHA256.HashData(whole.Contents).SequenceEqual(SHA256.HashData(contents)), "the contents to be read as they are");
            whole.Contents.Position = 1_500_000;
            Equal((int)contents[1_500_000], whole.Contents.ReadByte(), "a byte in the middle");
        }

        foreach ((string way, Action save) in new (string, Action)[]
        {
            ("by moving a new file over it", () => File.Move(next, path, overwrite: true)),
            ("by swapping it with a new one", () => File.Replace(next, path, null)),
            ("by deleting it first", () =>
            {
                File.Delete(path);
                File.Move(next, path);
            }),
            ("by writing into it", () => File.Copy(next, path, overwrite: true)),
        })
        {
            // Later than the last one by the disk's clock, as whatever a person does is.
            Thread.Sleep(_disk.ClockStep);
            File.WriteAllBytes(next, RandomNumberGenerator.GetBytes(3_000_000));
            using DiskFile sending = _disk.Open(path, whileQuiet: true)!;
            sending.Contents.ReadExactly(new byte[1000]);
            save();
            Fails<IOException>(() => sending.Contents.CopyTo(Stream.Null), $"reading on after it was saved {way}");
        }
    }

    private void TouchesNothingElse(string folder)
    {
        string path = Path.Combine(folder, "a.txt");
        File.WriteAllText(path, "old");
        DiskItem before = _disk.Find(path)!;
        Thread.Sleep(50);
        File.AppendAllText(path, " and new");
        string contents = File.ReadAllText(path);
        DateTime date = File.GetLastWriteTimeUtc(path);
        Check(!_disk.Delete(path, before), "a changed file not to be deleted");
        Check(_disk.SetDate(path, before, 1) is null, "a changed file not to get another date");
        Check(_disk.SetReadOnly(path, before, true) is null, "a changed file not to be protected");
        Equal((contents, date, FileAttributes.Archive), (File.ReadAllText(path), File.GetLastWriteTimeUtc(path), File.GetAttributes(path)), "the file");

        // A folder with something in it, and one that is another by now.
        string inner = Path.Combine(folder, "inner");
        Directory.CreateDirectory(inner);
        DiskItem empty = _disk.Find(inner)!;
        File.WriteAllText(Path.Combine(inner, "late.txt"), "late");
        Fails<IOException>(() => _disk.Delete(inner, empty), "deleting a folder that is not empty");
        File.Delete(Path.Combine(inner, "late.txt"));
        Directory.Move(inner, inner + " moved");
        Directory.CreateDirectory(inner);
        Check(!_disk.Delete(inner, empty) && Directory.Exists(inner), "another folder in the place not to be deleted");
        Check(_disk.Delete(inner + " moved", empty) && !Directory.Exists(inner + " moved"), "the folder itself to be deleted");

        File.SetAttributes(path, FileAttributes.ReadOnly);
        Check(_disk.Delete(path, _disk.Find(path)!) && !File.Exists(path), "a read-only file to be deleted when it is the right one");
    }

    private void SeesLinks(string folder)
    {
        string elsewhere = Path.Combine(folder, "Elsewhere");
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(elsewhere, "private.txt"), "private");
        string synced = Path.Combine(folder, "Synced");
        Directory.CreateDirectory(synced);

        // Junctions such as "My Music", links of both kinds, and a file that is only a shortcut.
        MakeJunction(Path.Combine(synced, "My Music"), elsewhere);
        Directory.CreateSymbolicLink(Path.Combine(synced, "folder link"), elsewhere);
        File.CreateSymbolicLink(Path.Combine(synced, "file link.txt"), Path.Combine(elsewhere, "private.txt"));
        File.CreateSymbolicLink(Path.Combine(synced, "broken.txt"), Path.Combine(folder, "nothing"));
        File.WriteAllText(Path.Combine(synced, "shortcut.lnk"), "an ordinary file");

        Same(
            ["My Music Link", "broken.txt Link", "file link.txt Link", "folder link Link", "shortcut.lnk File"],
            _disk.List(synced).Select(item => $"{item.Name} {item.Kind}").Order(StringComparer.Ordinal),
            "what is in the folder");
        Check(_disk.Open(Path.Combine(synced, "file link.txt"), whileQuiet: true) is null, "a link not to be read");
        Fails<IOException>(() => _disk.List(Path.Combine(synced, "My Music")), "listing through a link");
        Check(_disk.IdentityOf(Path.Combine(synced, "My Music")) is null, "a link to be no folder to sync");
        Equal("private", File.ReadAllText(Path.Combine(elsewhere, "private.txt")), "the file elsewhere");
        Directory.Delete(Path.Combine(synced, "My Music"));
    }

    private void KnowsFolders(string folder)
    {
        string path = Path.Combine(folder, "My Documents of mine");
        Directory.CreateDirectory(path);
        string identity = _disk.IdentityOf(path)!;
        Directory.Move(path, path + " 2");
        Equal(identity, _disk.IdentityOf(path + " 2"), "what tells it apart after it was renamed");
        Check(_disk.IdentityOf(path) is null, "nothing in its old place");
        Directory.CreateDirectory(path);
        Check(_disk.IdentityOf(path) != identity, "another folder in its old place to be another");
        Fails<DirectoryNotFoundException>(() => _disk.List(Path.Combine(folder, "none")), "listing a folder that is not there");

        MakeJunction(Path.Combine(folder, "Link"), path);
        string real = WindowsDisk.RealPath(folder)!;
        Equal(Path.Combine(real, "My Documents of mine"), WindowsDisk.RealPath(Path.Combine(folder, "Link")), "where a link leads");
        Equal(Path.Combine(real, "My Documents of mine"), WindowsDisk.RealPath(path.ToUpperInvariant()), "its name with the right capitals");
        Check(WindowsDisk.RealPath(Path.Combine(folder, "none")) is null, "a folder that is not there to have no real path");
        Directory.Delete(Path.Combine(folder, "Link"));
    }

    private void ReadsOddities(string folder)
    {
        string deep = Path.Combine([folder, .. Enumerable.Repeat(new string('d', 60), 6)]);
        Directory.CreateDirectory(deep);
        string odd = Path.Combine(deep, "Grüße \U0001F600 e\u0301.txt");
        File.WriteAllText(odd, "text");
        File.SetAttributes(odd, FileAttributes.Hidden | FileAttributes.System);
        DiskItem item = _disk.List(deep).Single();
        Equal(("Grüße \U0001F600 e\u0301.txt", LocalKind.File, 4L), (item.Name, item.Kind, item.Size), "the file");
        Equal(item, _disk.Find(odd), "the same file, looked at alone");

        File.SetLastWriteTimeUtc(odd, new DateTime(1601, 1, 1, 0, 0, 1, DateTimeKind.Utc));
        Equal(0L, _disk.Find(odd)!.Modified, "a date from before computers");
        File.SetLastWriteTimeUtc(odd, new DateTime(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc));
        Check(_disk.Find(odd)!.Modified > 0, "a date of the far future to be read");
        Check(_disk.Delete(odd, _disk.Find(odd)!), "a file with such a path to be deleted");
    }

    private void ChangesOnlyWhatWasAsked(string folder)
    {
        string path = Path.Combine(folder, "a.txt");
        File.WriteAllText(path, "text");
        File.SetAttributes(path, FileAttributes.Hidden | FileAttributes.Archive);
        DateTime made = File.GetCreationTimeUtc(path);
        DiskItem dated = _disk.SetDate(path, _disk.Find(path)!, 1_700_000_000)!;
        Equal(1_700_000_000L, dated.Modified, "the new date");
        Equal(dated, _disk.Find(path), "what is said about the file");
        Equal((made, FileAttributes.Hidden | FileAttributes.Archive), (File.GetCreationTimeUtc(path), File.GetAttributes(path)), "the rest");

        // Also while a program has it open.
        using (FileStream open = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            DiskItem guarded = _disk.SetReadOnly(path, dated, true)!;
            Check(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly), "the file to be read-only");
            Equal(dated.Written, guarded.Written, "its date after that");
        }

        Fails<UnauthorizedAccessException>(() => File.WriteAllText(path, "x"), "writing to it");
        _disk.SetReadOnly(path, _disk.Find(path)!, false);
        Equal((FileAttributes.Hidden | FileAttributes.Archive, "text"), (File.GetAttributes(path), File.ReadAllText(path)), "the file in the end");
    }

    private void ListsLargeFolders(string folder)
    {
        const int count = 5000;

        for (int i = 0; i < count; i++)
        {
            File.WriteAllText(Path.Combine(folder, $"a file with a name of ordinary length {i}.txt"), string.Empty);
        }

        Stopwatch time = Stopwatch.StartNew();
        IReadOnlyList<DiskItem> items = _disk.List(folder);
        Console.WriteLine($"  listing {count} files took {time.ElapsedMilliseconds} ms");
        Equal(count, items.Select(item => item.Id).Distinct().Count(), "different files");
        Equal(count, items.Select(item => item.Name).Distinct().Count(), "different names");
    }

    /// <summary>A finished download beside its place.</summary>
    private string Download(string folder, string contents)
    {
        string path = Path.Combine(folder, DownloadNames.Create());

        using (Stream download = _disk.OpenDownload(path))
        {
            download.Write(System.Text.Encoding.UTF8.GetBytes(contents));
            _disk.Secure(download);
        }

        Check(File.GetAttributes(path).HasFlag(FileAttributes.Hidden), "a download to be hidden");
        return path;
    }

    /// <summary>Runs a scenario with a new folder of its own.</summary>
    private static Func<Task> In(Action<string> body) => Sync(() =>
    {
        string folder = Directory.CreateTempSubdirectory("cloud-drives-disk-").FullName;
        body(folder);
        Directory.Delete(folder, recursive: true);
    });

    private static void Fails<T>(Action action, string what)
        where T : Exception => FailsAsync<T>(() => Task.Run(action), what).GetAwaiter().GetResult();

    /// <summary>Makes the kind of link that Windows itself has in people's folders. Nothing in .NET does.</summary>
    internal static void MakeJunction(string link, string target)
    {
        using Process command = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!;
        command.WaitForExit();
        Equal(0, command.ExitCode, "how making a link ended");
    }
}

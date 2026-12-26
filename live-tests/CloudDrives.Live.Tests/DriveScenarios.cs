using System.Security.Cryptography;
using SeafileSync.Local;
using SeafileSync.Tests;
using static SeafileSync.Tests.Harness;

namespace CloudDrives.Tests;

/// <summary>
/// Uses the drives as a person's own programs do, with nothing but ordinary file calls, while the server's side is
/// changed through its web interface.
/// </summary>
internal sealed class DriveScenarios(TestServer administrator, TestServer person, HostControl host) : DriveUse(host)
{
    public (string Name, Func<Task> Body)[] All =>
    [
        ("the main drive is called Seafile and is the only one at first", OnlyTheMainDrive),
        ("folders are listed when opened, and files stay online until read", ListsOnDemand),
        ("a folder with 2,500 files is listed whole", ListsALargeFolder),
        ("a large file is read whole and in pieces", ReadsALargeFile),
        ("a library that is shared to read only refuses every change", IsReadOnly),
        ("a drive that was only half made is shown, or goes", MendsHalfMadeDrives),
        ("changes on the server show up", ShowsChanges),
        ("a file that is open is changed once it is closed", WaitsForAnOpenFile),
        ("always keep downloads, and freeing up space drops the contents", KeepsAndFrees),
        ("a department's drive comes and goes", TurnsADepartmentOnAndOff),
        ("libraries come, are renamed and go", FollowsLibraries),
        ("without the server, downloaded files open and others say why not", WorksOffline),
        ("the drives return after a restart, with what changed meanwhile", SurvivesARestart),
    ];

    private async Task OnlyTheMainDrive()
    {
        await RefreshUntilAsync(() => Directory.Exists(Main), "the main drive is there");
        Same(["Seafile"], RegisteredLabels(), "drives registered with Windows");
        Same(["Seafile"], SidebarLabels(), "drives in Explorer's sidebar");
    }

    private async Task ListsOnDemand()
    {
        string library = await person.CreateLibraryAsync("On demand");
        await person.UploadAsync(library, "Été/notes.txt", "hello"u8.ToArray());
        await person.UploadAsync(library, "top.txt", "at the top"u8.ToArray());
        await person.CreateEmptyFileAsync(library, "empty.txt");
        string folder = await LibraryAsync("On demand");

        Same(["empty.txt", "Été", "top.txt"], Names(folder), "the library's contents");
        FileInfo file = new(Path.Combine(folder, "Été", "notes.txt"));
        Check(file.Attributes.HasFlag(NotFullyHere), "the file is online only");
        Equal(5, file.Length, "size shown before it is downloaded");
        Check(Math.Abs((DateTime.UtcNow - file.LastWriteTimeUtc).TotalMinutes) < 10, "the date shown is the server's");
        Equal("hello", File.ReadAllText(file.FullName), "contents");
        Check(!File.GetAttributes(file.FullName).HasFlag(NotFullyHere), "the file is downloaded once read");
        Equal(string.Empty, File.ReadAllText(Path.Combine(folder, "empty.txt")), "an empty file");
    }

    private async Task ListsALargeFolder()
    {
        const int count = 2500;
        string library = await person.CreateLibraryAsync("Many");

        // One upload makes them all: a thousand requests would take longer than the test may.
        await person.UploadManyAsync(library, "all", [.. Enumerable.Range(0, count).Select(i => $"file {i:0000}.txt")]);
        string folder = await LibraryAsync("Many");
        Equal(count, Names(Path.Combine(folder, "all")).Length, "files listed");
    }

    private async Task ReadsALargeFile()
    {
        byte[] contents = RandomNumberGenerator.GetBytes(21_000_123);
        string library = await person.CreateLibraryAsync("Large");
        await person.UploadAsync(library, "pieces.bin", contents);
        await person.UploadAsync(library, "whole.bin", contents);
        string folder = await LibraryAsync("Large");

        using (FileStream file = File.OpenRead(Path.Combine(folder, "pieces.bin")))
        {
            byte[] piece = new byte[100_000];

            foreach (int position in (int[])[20_900_123, 0, 8_388_600, 12_345_678])
            {
                file.Position = position;
                file.ReadExactly(piece);
                Check(piece.AsSpan().SequenceEqual(contents.AsSpan(position, piece.Length)), $"the right bytes at {position}");
            }
        }

        // Several programs at once, as when an antivirus program looks at a file that is being opened.
        byte[][] copies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => File.ReadAllBytes(Path.Combine(folder, "whole.bin")))));
        Check(copies.All(copy => copy.AsSpan().SequenceEqual(contents)), "every reader gets the whole file");
    }

    private async Task IsReadOnly()
    {
        string library = await administrator.CreateLibraryAsync("Protected");
        await administrator.UploadAsync(library, "folder/deep/a.txt", "a"u8.ToArray());
        await administrator.UploadAsync(library, "b.txt", "b"u8.ToArray());
        await administrator.ShareAsync(library, person, "r");
        await Host.SendAsync("on main,shared-with-me");
        string drive = Path.Combine(TestFolder.Drives, "Seafile - Shared with me");
        string folder = Path.Combine(drive, "Protected");
        await RefreshUntilAsync(() => Directory.Exists(folder), "the shared library is there");

        string deep = Path.Combine(folder, "folder", "deep");
        string outside = Path.Combine(TestFolder.Root, "outside.txt");
        File.WriteAllText(outside, "outside");

        await RefusedAsync(() => File.WriteAllText(Path.Combine(drive, "loose.txt"), "x"), "a file at the top of the drive");
        await RefusedAsync(() => Directory.CreateDirectory(Path.Combine(drive, "New")), "a folder at the top of a drive for others' libraries");
        await RefusedAsync(() => Directory.Move(folder, folder + " 2"), "renaming a library");
        await RefusedAsync(() => Directory.Delete(folder, true), "deleting a library");
        await RefusedAsync(() => File.WriteAllText(Path.Combine(deep, "new.txt"), "x"), "a new file in a folder that was never opened");
        await RefusedAsync(() => Directory.CreateDirectory(Path.Combine(folder, "New")), "a new folder");
        await RefusedAsync(() => File.WriteAllText(Path.Combine(folder, "b.txt"), "x"), "changing a file");
        await RefusedAsync(() => File.Move(Path.Combine(folder, "b.txt"), Path.Combine(folder, "c.txt")), "renaming a file");
        await RefusedAsync(() => File.Move(Path.Combine(folder, "b.txt"), Path.Combine(TestFolder.Root, "b.txt")), "moving a file out");
        await RefusedAsync(() => File.Move(outside, Path.Combine(folder, "outside.txt")), "moving a file in");
        await RefusedAsync(() => File.Copy(outside, Path.Combine(folder, "outside.txt")), "copying a file in");
        await RefusedAsync(() => File.Delete(Path.Combine(deep, "a.txt")), "deleting a file");
        await RefusedAsync(() => Directory.Delete(deep, true), "deleting a folder");

        Equal("a", File.ReadAllText(Path.Combine(deep, "a.txt")), "nothing was lost");
        Equal("b", File.ReadAllText(Path.Combine(folder, "b.txt")), "nothing was changed");

        // What the owner changes still shows, moved and renamed items included.
        await administrator.MoveFileAsync(library, "b.txt", "folder");
        await administrator.UploadAsync(library, "folder/deep/a.txt", "a, changed"u8.ToArray());
        string moved = Path.Combine(folder, "folder", "b.txt");
        await RefreshUntilAsync(() => File.Exists(moved) && new FileInfo(Path.Combine(deep, "a.txt")).Length == 10, "the owner's changes show");
        Equal("b", File.ReadAllText(moved), "the moved file");
        await RefusedAsync(() => File.WriteAllText(moved, "x"), "changing a file after it was moved");

        // The owner allows changes after all.
        await administrator.ChangeShareAsync(library, person, "rw");
        await RefreshUntilAsync(() => TryWrite(moved, "now allowed"), "the file can be changed");
        await Wait.UntilAsync(async () => await administrator.ReadAsync(library, "folder/b.txt") == "now allowed", "the owner sees the change");

        await Host.SendAsync("on main");
        await Wait.UntilAsync(() => !Directory.Exists(drive), "the drive is gone");
    }

    /// <summary>
    /// Windows refuses to list a drive that was registered again and not connected yet, to a program that has no other drive
    /// connected. The app was once stuck on that until its next start.
    /// </summary>
    private async Task MendsHalfMadeDrives()
    {
        const string name = "Seafile - Shared with me";
        const string key = "shared-with-me";
        string library = await administrator.CreateLibraryAsync("Half made");
        await administrator.UploadAsync(library, "a.txt", "a"u8.ToArray());
        await administrator.ShareAsync(library, person, "rw");
        string drive = Path.Combine(TestFolder.Drives, name);
        string folder = Path.Combine(drive, "Half made");
        string id = SyncRoots.IdFor("test", key);
        RegisteredRoot half = new(id, drive, name);

        await Host.SendAsync($"on main,{key}");
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "a.txt")), "the drive shows its library");
        Equal("a", File.ReadAllText(Path.Combine(folder, "a.txt")), "a file in it");

        // While the app is closed, something takes the drive away. The app then registers it, and is stopped right after that.
        await Host.StopAsync();
        File.WriteAllText(Path.Combine(folder, "new.txt"), "new");
        SyncRoots.Unregister(id);
        await SyncRoots.RegisterAsync(half, DriveHost.DriveIcon, CancellationToken.None);
        await RefusedAsync(() => ListedItem.In(drive), "listing a drive that is not connected");

        // Signing out takes it away all the same, and leaves what was not sent.
        using (StateDatabase state = StateDatabase.Open(TestFolder.State))
        {
            DriveRemoval.Remove("test", key, state);
        }

        Check(SyncRoots.Find(id) is null, "Windows does not have the drive any more");
        Equal("new", File.ReadAllText(Path.Combine(folder, "new.txt")), "what was not sent");

        // Otherwise the next start shows it, and sends that.
        await SyncRoots.RegisterAsync(half, DriveHost.DriveIcon, CancellationToken.None);
        await Host.StartAsync();
        await RefreshUntilAsync(async () => (await administrator.ReadAllAsync(library)).Contains("new.txt = new"), "what was not sent is on the server");
        await SettleAsync(administrator, library, folder);
        await Host.SendAsync("on main");
        await RefreshUntilAsync(() => !Directory.Exists(drive), "the drive is gone");
    }

    private async Task ShowsChanges()
    {
        string library = await person.CreateLibraryAsync("Changes");
        await person.UploadAsync(library, "edited.txt", "before"u8.ToArray());
        await person.UploadAsync(library, "renamed.txt", "same"u8.ToArray());
        await person.UploadAsync(library, "gone.txt", "gone"u8.ToArray());
        await person.UploadAsync(library, "from/moved.txt", "moved"u8.ToArray());
        await person.UploadAsync(library, "to/other.txt", "other"u8.ToArray());
        await person.UploadAsync(library, "closed/unseen.txt", "unseen"u8.ToArray());
        string folder = await LibraryAsync("Changes");
        Names(Path.Combine(folder, "from"));
        Names(Path.Combine(folder, "to"));
        Equal("before", File.ReadAllText(Path.Combine(folder, "edited.txt")), "contents before");
        Equal("same", File.ReadAllText(Path.Combine(folder, "renamed.txt")), "contents before renaming");

        int before = await person.CountChangesAsync(library);
        await person.UploadAsync(library, "edited.txt", "after, and longer"u8.ToArray());
        await person.RenameFileAsync(library, "renamed.txt", "new name.txt");
        await person.DeleteFileAsync(library, "gone.txt");
        await person.MoveFileAsync(library, "from/moved.txt", "to");
        await person.CreateFolderAsync(library, "made");
        await person.UploadAsync(library, "closed/new.txt", "new"u8.ToArray());

        await RefreshUntilAsync(() => Directory.Exists(Path.Combine(folder, "made")) && File.Exists(Path.Combine(folder, "to", "moved.txt")), "the changes show");
        await RefreshUntilAsync(() => !File.Exists(Path.Combine(folder, "gone.txt")), "the deleted file is gone");
        Same(["closed", "edited.txt", "from", "made", "new name.txt", "to"], Names(folder), "the library's contents");
        Same([], Names(Path.Combine(folder, "from")), "where the file was moved from");
        Same(["moved.txt", "other.txt"], Names(Path.Combine(folder, "to")), "where the file was moved to");
        Equal("after, and longer", File.ReadAllText(Path.Combine(folder, "edited.txt")), "the edited file");
        Equal("same", File.ReadAllText(Path.Combine(folder, "new name.txt")), "the renamed file");
        Equal("moved", File.ReadAllText(Path.Combine(folder, "to", "moved.txt")), "the moved file");
        Check(File.GetAttributes(Path.Combine(folder, "closed")).HasFlag(NotFullyHere), "a folder nobody opened is still not listed");
        Same(["new.txt", "unseen.txt"], Names(Path.Combine(folder, "closed")), "the folder nobody had opened");
        Equal(before + 6, await person.CountChangesAsync(library), "changes in the library's history, where showing them here must not add any");
    }

    private async Task WaitsForAnOpenFile()
    {
        string library = await person.CreateLibraryAsync("Open file");
        await person.UploadAsync(library, "open.txt", "first"u8.ToArray());
        string path = Path.Combine(await LibraryAsync("Open file"), "open.txt");

        using (FileStream open = File.OpenRead(path))
        {
            Equal('f', (char)open.ReadByte(), "first byte");
            await person.UploadAsync(library, "open.txt", "second"u8.ToArray());
            await Host.SendAsync("refresh");
            await Task.Delay(TimeSpan.FromSeconds(3));
            byte[] rest = new byte[4];
            open.ReadExactly(rest);
            Check(rest.AsSpan().SequenceEqual("irst"u8), "the open file still reads as it was");
        }

        await RefreshUntilAsync(() => new FileInfo(path).Length == 6, "the change shows");
        Equal("second", File.ReadAllText(path), "contents after closing it");
    }

    private async Task KeepsAndFrees()
    {
        string library = await person.CreateLibraryAsync("Kept");
        await person.UploadAsync(library, "keep/one.txt", "one"u8.ToArray());
        await person.UploadAsync(library, "keep/never opened/two.txt", "two"u8.ToArray());
        string folder = await LibraryAsync("Kept");
        string keep = Path.Combine(folder, "keep");
        string one = Path.Combine(keep, "one.txt");
        string two = Path.Combine(keep, "never opened", "two.txt");

        // What Explorer does for "Always keep on this device".
        File.SetAttributes(keep, (File.GetAttributes(keep) & ~OnlineOnly) | AlwaysKeep);
        await Wait.UntilAsync(() => IsHere(one) && IsHere(two), "everything in the folder is downloaded");

        await person.UploadAsync(library, "keep/three.txt", "three"u8.ToArray());
        await person.UploadAsync(library, "keep/one.txt", "one, changed"u8.ToArray());
        string three = Path.Combine(keep, "three.txt");
        await RefreshUntilAsync(() => IsHere(three), "a new file is downloaded too");
        await RefreshUntilAsync(() => new FileInfo(one).Length == 12, "the changed file shows its new size");
        await RefreshUntilAsync(() => IsHere(one), "the changed file is downloaded again");
        await Host.SendAsync("cut");
        Equal("one, changed", File.ReadAllText(one), "the changed file, without the server");
        await Host.SendAsync("restore");

        // What Explorer does for "Free up space": it marks everything below the folder.
        foreach (string path in (string[])[keep, one, three])
        {
            File.SetAttributes(path, (File.GetAttributes(path) & ~AlwaysKeep) | OnlineOnly);
        }

        await Wait.UntilAsync(() => !IsHere(one) && !IsHere(three), "the contents are dropped");
        Equal("three", File.ReadAllText(three), "a freed file still opens");
    }

    private async Task TurnsADepartmentOnAndOff()
    {
        // Departments outlast a run, and the server allows each name once.
        string department = "Family " + Guid.NewGuid().ToString("N")[..6];
        (int id, string library) = await administrator.CreateDepartmentAsync(department, "Family Files", person);
        await person.UploadAsync(library, "photo.txt", "photo"u8.ToArray());
        string drive = Path.Combine(TestFolder.Drives, "Seafile - " + department);
        string file = Path.Combine(drive, "Family Files", "photo.txt");

        await Host.SendAsync("refresh");
        await Task.Delay(TimeSpan.FromSeconds(2));
        Check(!Directory.Exists(drive), "a new department has no drive until it is turned on");

        await Host.SendAsync($"on main,group-{id}");
        await Wait.UntilAsync(() => File.Exists(file), "the department's drive is there");
        Same(["Seafile", "Seafile - " + department], RegisteredLabels(), "drives registered with Windows");
        Same(["Seafile", "Seafile - " + department], SidebarLabels(), "drives in Explorer's sidebar");
        Equal("photo", File.ReadAllText(file), "a file in it");
        await RefusedAsync(() => Directory.CreateDirectory(Path.Combine(drive, "New")), "a new library in a department's drive");
        File.WriteAllText(Path.Combine(drive, "Family Files", "last.txt"), "written just before");

        await Host.SendAsync("on main");
        await Wait.UntilAsync(() => !Directory.Exists(drive), "the department's drive is gone");
        Same(["Seafile"], RegisteredLabels(), "drives registered with Windows after turning it off");
        Check(Directory.Exists(Main), "the main drive is untouched");
        Equal("written just before", await person.ReadAsync(library, "last.txt"), "the last change made it to the server first");
    }

    private async Task FollowsLibraries()
    {
        string library = await person.CreateLibraryAsync("Old name");
        await person.UploadAsync(library, "folder/kept.txt", "kept"u8.ToArray());
        string folder = await LibraryAsync("Old name");
        Equal("kept", File.ReadAllText(Path.Combine(folder, "folder", "kept.txt")), "contents");

        await person.RenameLibraryAsync(library, "New name");
        string renamed = Path.Combine(Main, "New name");
        await RefreshUntilAsync(() => Directory.Exists(renamed) && !Directory.Exists(folder), "the library is renamed");
        Check(IsHere(Path.Combine(renamed, "folder", "kept.txt")), "what was downloaded is still here");
        await person.UploadAsync(library, "folder/after.txt", "after"u8.ToArray());
        await RefreshUntilAsync(() => File.Exists(Path.Combine(renamed, "folder", "after.txt")), "it still follows the server");
        File.WriteAllText(Path.Combine(renamed, "folder", "kept.txt"), "changed since");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "folder/kept.txt") == "changed since", "a change made after renaming is on the server");

        await person.DeleteLibraryAsync(library);
        await RefreshUntilAsync(() => !Directory.Exists(renamed), "the deleted library is gone");
    }

    private async Task WorksOffline()
    {
        string library = await person.CreateLibraryAsync("Offline");
        await person.UploadAsync(library, "here.txt", "here"u8.ToArray());
        await person.UploadAsync(library, "away.txt", "away"u8.ToArray());
        await person.UploadAsync(library, "closed/file.txt", "file"u8.ToArray());
        string folder = await LibraryAsync("Offline");
        Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "contents");

        await Host.SendAsync("cut");

        try
        {
            Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "a downloaded file");
            IOException reason = await FailsAsync<IOException>(Sync(() => File.ReadAllText(Path.Combine(folder, "away.txt"))), "a file that was not downloaded");
            Console.WriteLine($"  what a program is told about a file: {reason.Message}");
            // An empty answer here would be dangerous: a backup program would delete its copy of everything in it.
            // .NET and "dir" do show it as empty, so ask a program that copies folders for a living.
            Equal(16, Robocopy(Path.Combine(folder, "closed")), "robocopy's exit code for a folder that was never opened, where 16 is a fatal error");
            await Host.WaitForAsync("Offline");
            Check(Directory.Exists(folder), "the library is still shown");
        }
        finally
        {
            await Host.SendAsync("restore");
        }

        await Host.WaitForAsync("UpToDate");
        Equal("away", File.ReadAllText(Path.Combine(folder, "away.txt")), "the file once the server is back");
        Same(["file.txt"], Names(Path.Combine(folder, "closed")), "the folder once the server is back");
    }

    private async Task SurvivesARestart()
    {
        string library = await person.CreateLibraryAsync("Restart");
        await person.UploadAsync(library, "read.txt", "read"u8.ToArray());
        await person.UploadAsync(library, "unread.txt", "unread"u8.ToArray());
        await person.UploadAsync(library, "unseen/a.txt", "unseen"u8.ToArray());
        string folder = await LibraryAsync("Restart");
        Equal("read", File.ReadAllText(Path.Combine(folder, "read.txt")), "contents");

        await Host.StopAsync();
        Equal("read", File.ReadAllText(Path.Combine(folder, "read.txt")), "a downloaded file while the app is closed");
        IOException reason = await FailsAsync<IOException>(Sync(() => File.ReadAllText(Path.Combine(folder, "unread.txt"))), "another file while the app is closed");
        Console.WriteLine($"  what a program is told while the app is closed: {reason.Message}");
        Equal(16, Robocopy(Path.Combine(folder, "unseen")), "robocopy's exit code for a folder that was never opened, while the app is closed");
        await person.UploadAsync(library, "meanwhile.txt", "meanwhile"u8.ToArray());

        await Host.StartAsync();
        await Wait.UntilAsync(() => File.Exists(Path.Combine(folder, "meanwhile.txt")), "the change made meanwhile shows");
        Check(IsHere(Path.Combine(folder, "read.txt")), "what was downloaded is still here");
        Equal("unread", File.ReadAllText(Path.Combine(folder, "unread.txt")), "the other file once the app is back");
        Same(["Seafile"], RegisteredLabels(), "drives registered with Windows");
    }
}

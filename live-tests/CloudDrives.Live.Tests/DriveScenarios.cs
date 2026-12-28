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
    /// <summary>How long something may take that the server tells of by itself, in seconds. Asking takes up to 30.</summary>
    private const int Soon = 8;

    /// <summary>How long a folder at the top of the drive has to keep its name before it becomes a library.</summary>
    private static readonly TimeSpan FolderNameSettles = TimeSpan.FromSeconds(30);

    public (string Name, Func<Task> Body)[] All =>
    [
        ("the main drive is called Seafile and is the only one at first", OnlyTheMainDrive),
        ("folders are listed when opened, and files stay online until read", ListsOnDemand),
        ("a folder with 2,500 files is listed whole", ListsALargeFolder),
        ("a large file is read whole and in pieces", ReadsALargeFile),
        ("a library that is shared to read only refuses every change", IsReadOnly),
        ("what others share is in a folder for each of them", NestsShared),
        ("what a department or everyone shares is there too", NestsOtherShared),
        ("files on their way are counted", TellsOfTransfers),
        ("a drive that was only half made is shown, or goes", MendsHalfMadeDrives),
        ("changes on the server show up", ShowsChanges),
        ("changes, locks and new names on the server show within seconds without anyone asking", ShowsChangesAtOnce),
        ("a library keeps its old name while something in it is open, and goes on syncing", RenamesOnceNothingIsOpen),
        ("a file that is open is changed once it is closed", WaitsForAnOpenFile),
        ("always keep downloads, and freeing up space drops the contents", KeepsAndFrees),
        ("a department's drive comes and goes", TurnsADepartmentOnAndOff),
        ("libraries come, are renamed and go", FollowsLibraries),
        ("a new library with the name of a renamed one does not get its files", SeparatesNamesakes),
        ("a drive behind a link shows and protects everything as well", WorksBehindALink),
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
        string sharer = await SharedByAsync(administrator);
        string folder = Path.Combine(sharer, "Protected");
        await RefreshUntilAsync(() => Directory.Exists(folder), "the shared library is there");

        string deep = Path.Combine(folder, "folder", "deep");
        string outside = Path.Combine(TestFolder.Root, "outside.txt");
        File.WriteAllText(outside, "outside");

        // The folders around it hold nothing but what others share.
        foreach (string holder in new[] { Shared, sharer })
        {
            await RefusedAsync(() => File.WriteAllText(Path.Combine(holder, "loose.txt"), "x"), "a loose file");
            await RefusedAsync(() => Directory.CreateDirectory(Path.Combine(holder, "New")), "a new folder beside them");
            await RefusedAsync(() => File.Move(outside, Path.Combine(holder, "outside.txt")), "moving a file there");
            await RefusedAsync(() => Directory.Move(holder, holder + " 2"), "renaming a folder that holds libraries");
            await RefusedAsync(() => Directory.Delete(holder, true), "deleting it");
        }

        string own = await person.CreateLibraryAsync("Stays outside");
        string ownFolder = await LibraryAsync("Stays outside");
        await person.UploadAsync(own, "folder/a.txt", "a"u8.ToArray());
        await RefreshUntilAsync(() => Directory.Exists(Path.Combine(ownFolder, "folder")), "a folder in an own library");
        await RefusedAsync(() => Directory.Move(Path.Combine(ownFolder, "folder"), Path.Combine(sharer, "folder")), "moving a folder next to shared libraries");
        await RefusedAsync(() => Directory.Move(ownFolder, Path.Combine(sharer, "Stays outside")), "moving an own library there");
        await RefusedAsync(() => Directory.Move(folder, Path.Combine(Main, "Protected")), "moving a shared library out");
        Same(["folder/", "folder/a.txt = a"], await person.ReadAllAsync(own), "the own library on the server");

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

        // So does a whole folder that the owner renames.
        await administrator.RenameFolderAsync(library, "folder/deep", "deeper");
        string deeper = Path.Combine(folder, "folder", "deeper");
        await RefreshUntilAsync(() => File.Exists(Path.Combine(deeper, "a.txt")) && !Directory.Exists(deep), "the folder has its new name");
        Equal("a, changed", File.ReadAllText(Path.Combine(deeper, "a.txt")), "the file in it");
        await RefusedAsync(() => File.WriteAllText(Path.Combine(deeper, "new.txt"), "x"), "a new file in the renamed folder");

        // The owner allows changes after all.
        await administrator.ChangeShareAsync(library, person, "rw");
        await RefreshUntilAsync(() => TryWrite(moved, "now allowed"), "the file can be changed");
        await Wait.UntilAsync(async () => await administrator.ReadAsync(library, "folder/b.txt") == "now allowed", "the owner sees the change");

        await administrator.EndShareAsync(library, person);
        await RefreshUntilAsync(() => !Directory.Exists(folder), "the library is gone once it is no longer shared");
    }

    /// <summary>
    /// Several people share a library with the same name. Each is where its sharer's name says, and follows that name. None of
    /// the folders around them ever becomes a library, not even when the app finds them again in a drive that was turned off.
    /// </summary>
    private async Task NestsShared()
    {
        // Nothing else may be shared, so that the folders come and go.
        await EndSharesAsync();
        await RefreshUntilAsync(() => !Directory.Exists(Shared), "there is no folder while nothing is shared");

        await using TestServer friend = await administrator.AddPersonAsync("Bob Lee");
        (string from, string fromFriend) = (await administrator.CreateLibraryAsync("Papers"), await friend.CreateLibraryAsync("Papers"));
        string own = await person.CreateLibraryAsync("Papers");
        await administrator.UploadAsync(from, "who.txt", "administrator"u8.ToArray());
        await friend.UploadAsync(fromFriend, "who.txt", "friend"u8.ToArray());
        await person.UploadAsync(own, "who.txt", "own"u8.ToArray());
        await administrator.ShareAsync(from, person, "rw");
        await friend.ShareAsync(fromFriend, person, "rw");

        string first = Path.Combine(await SharedByAsync(administrator), "Papers");
        string second = Path.Combine(Shared, "Bob Lee", "Papers");
        string ownFolder = await LibraryAsync("Papers");
        await RefreshUntilAsync(() => Directory.Exists(first) && Directory.Exists(second), "both are there");
        Equal("administrator", File.ReadAllText(Path.Combine(first, "who.txt")), "what one shared");
        Equal("friend", File.ReadAllText(Path.Combine(second, "who.txt")), "what the other shared");
        Equal("own", File.ReadAllText(Path.Combine(ownFolder, "who.txt")), "the own one");
        Check(IsMarkedSynced(Shared) && IsMarkedSynced(Path.GetDirectoryName(second)!), "the folders around them do not look as if they wait");

        // Things can be moved between any two of them.
        File.WriteAllText(Path.Combine(ownFolder, "given.txt"), "given");
        await SettleAsync(person, own, ownFolder);
        File.Move(Path.Combine(ownFolder, "given.txt"), Path.Combine(second, "given.txt"));
        await Wait.UntilAsync(async () => await friend.ReadAsync(fromFriend, "given.txt") == "given" && await person.ReadAsync(own, "given.txt") is null, "a file moved to a shared library");
        await SettleAsync(friend, fromFriend, second);

        // The person gets another name.
        await administrator.RenamePersonAsync(friend, "Robert Lee");
        string renamed = Path.Combine(Shared, "Robert Lee", "Papers");
        await RefreshUntilAsync(() => Directory.Exists(renamed) && !Directory.Exists(Path.GetDirectoryName(second)), "the folder follows its sharer's name");
        Same(["given.txt = given", "who.txt = friend"], ReadAll(renamed), "what is in it");
        await RefusedAsync(() => Directory.CreateDirectory(Path.Combine(Shared, "New")), "a new folder after that");

        // An own library of that name goes first.
        string namesake = await person.CreateLibraryAsync("Shared with me");
        string moved = Path.Combine(Main, "Shared with me (2)", "Robert Lee", "Papers");
        await RefreshUntilAsync(() => Directory.Exists(moved), "the folder makes room for an own library");
        Equal("friend", File.ReadAllText(Path.Combine(moved, "who.txt")), "a file after that");
        await person.DeleteLibraryAsync(namesake);
        await RefreshUntilAsync(() => Directory.Exists(renamed) && !Directory.Exists(Path.Combine(Main, "Shared with me (2)")), "it has its name back");

        // Turned off with something unsent in it, the drive leaves that where it was, and finds it there again.
        try
        {
            await Host.AnswerAsync("500", "PUT /seafhttp/");
            File.WriteAllText(Path.Combine(renamed, "unsent.txt"), "unsent");
            await Task.Delay(TimeSpan.FromSeconds(3));
            await Host.SendAsync("on none");
            await Wait.UntilAsync(() => RegisteredLabels().Length == 0 && !Directory.Exists(first), "the drive is turned off", 70);
            Same(["unsent.txt = unsent"], ReadAll(renamed), "what is left here");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
            await Host.SendAsync("on main");
        }

        await RefreshUntilAsync(async () => await friend.ReadAsync(fromFriend, "unsent.txt") == "unsent", "what was left is on the server");
        await RefreshUntilAsync(() => Directory.Exists(first), "the other one is back");
        await SettleAsync(friend, fromFriend, renamed);

        // What belongs to nobody would have become a library by now.
        await Task.Delay(FolderNameSettles + WouldHaveArrived);
        Equal(null, await person.FindLibraryAsync("Shared with me"), "a library made of the folder");
        Check(await person.FindLibraryAsync("Robert Lee") is null && await administrator.FindLibraryAsync("Robert Lee") is null, "no library made of a person's folder");

        // Each goes with its last library.
        await friend.EndShareAsync(fromFriend, person);
        await RefreshUntilAsync(() => !Directory.Exists(Path.GetDirectoryName(renamed)), "a person who shares nothing has no folder");
        Equal("administrator", File.ReadAllText(Path.Combine(first, "who.txt")), "the other one's");
        await administrator.EndShareAsync(from, person);
        await RefreshUntilAsync(() => !Directory.Exists(Shared), "the folder is gone with the last library");
        Equal("own", File.ReadAllText(Path.Combine(ownFolder, "who.txt")), "the own library");
    }

    /// <summary>A department's library that is shared with one person outside it, and one that is shared with everyone.</summary>
    private async Task NestsOtherShared()
    {
        TestDepartment department = await AddDepartmentAsync(administrator, administrator, "Plans");
        await administrator.UploadAsync(department.Library, "plan.txt", "plan"u8.ToArray());
        await administrator.ShareFromDepartmentAsync(department.Id, department.Library, person, "r");
        string handbook = await administrator.CreateLibraryAsync("Handbook");
        await administrator.UploadAsync(handbook, "rules.txt", "rules"u8.ToArray());
        await administrator.ShareWithEveryoneAsync(handbook, "r");

        try
        {
            string plan = Path.Combine(Shared, department.Label["Seafile - ".Length..], "Plans", "plan.txt");
            string rules = Path.Combine(Shared, "Everyone", "Handbook", "rules.txt");
            await RefreshUntilAsync(() => File.Exists(plan) && File.Exists(rules), "both are there");
            Equal("plan", File.ReadAllText(plan), "the department's file");
            Equal("rules", File.ReadAllText(rules), "everyone's file");
            await RefusedAsync(() => File.WriteAllText(rules, "x"), "changing it");
        }
        finally
        {
            await administrator.DeleteLibraryAsync(handbook);
        }

        await RefreshUntilAsync(() => !Directory.Exists(Path.Combine(Shared, "Everyone")), "the folder for everyone's is gone again");
    }

    /// <summary>What the tray icon and its popup say while files are on their way.</summary>
    private async Task TellsOfTransfers()
    {
        string library = await person.CreateLibraryAsync("On the way");
        byte[] contents = RandomNumberGenerator.GetBytes(12 * 1024 * 1024);
        await person.UploadAsync(library, "opened.bin", contents);

        for (int file = 0; file < 5; file++)
        {
            await person.UploadAsync(library, $"kept/{file}.bin", RandomNumberGenerator.GetBytes(3 * 1024 * 1024));
        }

        string folder = await LibraryAsync("On the way");
        await RefreshUntilAsync(() => Directory.Exists(Path.Combine(folder, "kept")), "the folder is listed");
        await Wait.UntilAsync(async () => await Host.SendAsync("transfers") == "0 up, 0 down", "nothing is on its way");

        try
        {
            await Host.AnswerAsync("slow", "/block");
            Task<byte[]> opening = Task.Run(() => File.ReadAllBytes(Path.Combine(folder, "opened.bin")));
            await Wait.UntilAsync(async () => await Host.SendAsync("transfers") == "0 up, 1 down", "one file that a program opens");
            Check((await opening).AsSpan().SequenceEqual(contents), "the file's contents");

            string kept = Path.Combine(folder, "kept");
            File.SetAttributes(kept, File.GetAttributes(kept) | AlwaysKeep);
            await Wait.UntilAsync(async () => await Host.SendAsync("transfers") is "0 up, 5 down" or "0 up, 4 down", "the files of a folder that is to be kept");
            await Wait.UntilAsync(() => Enumerable.Range(0, 5).All(file => IsHere(Path.Combine(kept, $"{file}.bin"))), "all of them are here");

            for (int file = 0; file < 3; file++)
            {
                File.WriteAllBytes(Path.Combine(folder, $"new {file}.bin"), RandomNumberGenerator.GetBytes(4 * 1024 * 1024));
            }

            await Wait.UntilAsync(async () => await Host.SendAsync("transfers") is "3 up, 0 down" or "2 up, 0 down", "the files that are sent");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
        }

        await Wait.UntilAsync(async () => (await person.ListAsync(library, "")).Count == 5, "all of them are on the server");
        await Wait.UntilAsync(async () => await Host.SendAsync("transfers") == "0 up, 0 down", "nothing is on its way any more");
    }

    private async Task EndSharesAsync()
    {
        foreach (string shared in await person.ListSharedLibrariesAsync())
        {
            await administrator.EndShareAsync(shared, person);
        }
    }

    /// <summary>
    /// Windows refuses to list a drive that was registered again and not connected yet, to a program that has no other drive
    /// connected. The app was once stuck on that until its next start.
    /// </summary>
    private async Task MendsHalfMadeDrives()
    {
        TestDepartment department = await AddDepartmentAsync(administrator, person, "Half made");
        (string key, string drive, string library, string folder) = (department.Key, department.Drive, department.Library, department.Folder);
        await person.UploadAsync(library, "a.txt", "a"u8.ToArray());
        string id = SyncRoots.IdFor("test", key);
        RegisteredRoot half = new(id, drive, department.Label);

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
        await RefreshUntilAsync(async () => (await person.ReadAllAsync(library)).Contains("new.txt = new"), "what was not sent is on the server");
        await SettleAsync(person, library, folder);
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
        TestDepartment department = await AddDepartmentAsync(administrator, person, "Family Files");
        (string library, string drive) = (department.Library, department.Drive);
        await person.UploadAsync(library, "photo.txt", "photo"u8.ToArray());
        string file = Path.Combine(department.Folder, "photo.txt");

        await Host.SendAsync("refresh");
        await Task.Delay(TimeSpan.FromSeconds(2));
        Check(!Directory.Exists(drive), "a new department has no drive until it is turned on");

        await Host.SendAsync($"on main,{department.Key}");
        await Wait.UntilAsync(() => File.Exists(file), "the department's drive is there");
        Same(["Seafile", department.Label], RegisteredLabels(), "drives registered with Windows");
        Same(["Seafile", department.Label], SidebarLabels(), "drives in Explorer's sidebar");
        Equal("photo", File.ReadAllText(file), "a file in it");
        await RefusedAsync(() => Directory.CreateDirectory(Path.Combine(drive, "New")), "a new library in a department's drive");
        File.WriteAllText(Path.Combine(department.Folder, "last.txt"), "written just before");

        await Host.SendAsync("on main");
        await Wait.UntilAsync(() => !Directory.Exists(drive), "the department's drive is gone");
        Same(["Seafile"], RegisteredLabels(), "drives registered with Windows after turning it off");
        Check(Directory.Exists(Main), "the main drive is untouched");
        Equal("written just before", await person.ReadAsync(library, "last.txt"), "the last change made it to the server first");
    }

    private async Task ShowsChangesAtOnce()
    {
        string library = await person.CreateLibraryAsync("Prompt");
        await person.UploadAsync(library, "first.docx", "first"u8.ToArray());
        string folder = await LibraryAsync("Prompt");
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "first.docx")), "the folder is listed");
        Equal("first", File.ReadAllText(Path.Combine(folder, "first.docx")), "contents");

        // The drives ask by themselves after half a minute. Until then only the server's own message can tell them.
        await Task.Delay(TimeSpan.FromSeconds(3));
        await person.UploadAsync(library, "second.txt", "second"u8.ToArray());
        await Wait.UntilAsync(() => File.Exists(Path.Combine(folder, "second.txt")), "a new file is there", Soon);

        await person.ShareAsync(library, administrator, "rw");
        await administrator.SetLockAsync(library, "first.docx", true);
        await Wait.UntilAsync(() => File.GetAttributes(Path.Combine(folder, "first.docx")).HasFlag(FileAttributes.ReadOnly), "a file that someone else locked is protected", Soon);
        await administrator.SetLockAsync(library, "first.docx", false);
        await Wait.UntilAsync(() => !File.GetAttributes(Path.Combine(folder, "first.docx")).HasFlag(FileAttributes.ReadOnly), "it is free again", Soon);

        string renamed = Path.Combine(Main, "Prompt, renamed");
        await person.RenameLibraryAsync(library, "Prompt, renamed");
        await Wait.UntilAsync(() => Directory.Exists(renamed) && !Directory.Exists(folder), "the library has its new name", Soon);
        Check(IsHere(Path.Combine(renamed, "first.docx")), "what was downloaded is still here");
    }

    private async Task RenamesOnceNothingIsOpen()
    {
        string library = await person.CreateLibraryAsync("In use");
        await person.UploadAsync(library, "open.txt", "open"u8.ToArray());
        string folder = await LibraryAsync("In use");
        string renamed = Path.Combine(Main, "In use no more");

        using (FileStream open = File.OpenRead(Path.Combine(folder, "open.txt")))
        {
            open.ReadByte();
            await person.RenameLibraryAsync(library, "In use no more");
            await RefreshUntilAsync(async () => await Host.SendAsync("status") == "UpToDate", "the drives heard of it");
            File.WriteAllText(Path.Combine(folder, "made meanwhile.txt"), "meanwhile");
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "made meanwhile.txt") == "meanwhile", "a file made meanwhile is on the server");
            await person.UploadAsync(library, "sent meanwhile.txt", "sent"u8.ToArray());
            await Wait.UntilAsync(() => File.Exists(Path.Combine(folder, "sent meanwhile.txt")), "one from the server is here");
            Check(!Directory.Exists(renamed), "the old name while something is open");
        }

        await RefreshUntilAsync(() => Directory.Exists(renamed) && !Directory.Exists(folder), "the new name once nothing is open");
        Equal("meanwhile", File.ReadAllText(Path.Combine(renamed, "made meanwhile.txt")), "what was made meanwhile");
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

    private async Task SeparatesNamesakes()
    {
        string first = await person.CreateLibraryAsync("Namesake");
        await person.UploadAsync(first, "first.txt", "first"u8.ToArray());
        string folder = await LibraryAsync("Namesake");
        Equal("first", File.ReadAllText(Path.Combine(folder, "first.txt")), "contents");

        // The app hears of both at once.
        string renamed = Path.Combine(Main, "Namesake before");
        await Host.SendAsync("cut");
        await person.RenameLibraryAsync(first, "Namesake before");
        string second = await person.CreateLibraryAsync("Namesake");
        await person.UploadAsync(second, "second.txt", "second"u8.ToArray());
        await Host.SendAsync("restore");
        await RefreshUntilAsync(() => File.Exists(Path.Combine(renamed, "first.txt")) && File.Exists(Path.Combine(folder, "second.txt")), "both libraries are there");
        await Task.Delay(WouldHaveArrived);
        Same(["second.txt = second"], ReadAll(folder), "the new library here");
        Same(["first.txt = first"], ReadAll(renamed), "the renamed library here");
        Same(["second.txt = second"], await person.ReadAllAsync(second), "the new library on the server");
        Same(["first.txt = first"], await person.ReadAllAsync(first), "the renamed library on the server");
    }

    /// <summary>
    /// Windows names files by where they really are. A drive whose folder is reached by a link, or is on a disk that is a
    /// folder of another one, has another path there than the one it was made with.
    /// </summary>
    private async Task WorksBehindALink()
    {
        TestDepartment department = await AddDepartmentAsync(administrator, person, "Behind a link");
        string library = department.Library;
        await person.UploadAsync(library, "folder/deep/a.txt", "a"u8.ToArray());
        string real = TestFolder.Drives + " elsewhere";
        string link = TestFolder.Drives + " link";
        Directory.CreateDirectory(real);
        Link(link, real);

        await Host.StopAsync();
        await Host.StartAsync(link);
        await Host.SendAsync($"on main,{department.Key}");
        string drive = Path.Combine(link, department.Label);
        string folder = Path.Combine(drive, department.LibraryName);
        await RefreshUntilAsync(() => Directory.Exists(folder), "the drive is shown");

        Same(["deep"], Names(Path.Combine(folder, "folder")), "a folder that nobody opened before");
        Equal("a", File.ReadAllText(Path.Combine(folder, "folder", "deep", "a.txt")), "a file in it");
        await RefusedAsync(() => Directory.Move(folder, folder + " 2"), "renaming a library");
        string straight = Path.Combine(real, department.Label, department.LibraryName);
        await RefusedAsync(() => Directory.Move(straight, straight + " 2"), "renaming it by its real path");
        Same(["folder/", "folder/deep/", "folder/deep/a.txt = a"], await person.ReadAllAsync(library), "the server");

        File.WriteAllText(Path.Combine(folder, "folder", "new.txt"), "new");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "folder/new.txt") == "new", "a new file is on the server");
        File.Delete(Path.Combine(folder, "folder", "new.txt"));
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "folder/new.txt") is null, "a deletion is on the server");

        // A program can empty a library as it can any folder, but the library itself stays.
        await RefusedAsync(() => Directory.Delete(folder, true), "deleting a library");
        Check(Directory.Exists(folder), "the library is still there");

        await Host.SendAsync("on main");
        await RefreshUntilAsync(() => !Directory.Exists(drive), "the drive is gone");
        await Host.StopAsync();
        await Host.StartAsync();
        Directory.Delete(link);
        Directory.Delete(real);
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

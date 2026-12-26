using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SeafileSync.Tests;
using static SeafileSync.Tests.Harness;

namespace CloudDrives.Tests;

/// <summary>Syncs ordinary folders with the server the way a person's Documents are.</summary>
internal sealed partial class FolderScenarios(TestServer administrator, TestServer person, HostControl host) : DriveUse(host)
{
    /// <summary>Long enough for a change to get across when nothing holds it back.</summary>
    private static readonly TimeSpan WouldHaveArrived = TimeSpan.FromSeconds(8);

    /// <summary>Where the folders are that this test syncs, beside the drives.</summary>
    private static readonly string Around = TestFolder.Drives + " folders";

    public (string Name, Func<Task> Body)[] All =>
    [
        ("folder: what is on both sides becomes the same, and stays so", SyncsBothWays),
        ("folder: only a part of a library is synced", SyncsPart),
        ("folder: one that is away or replaced deletes nothing", StopsWhileAway),
        ("folder: one that Windows keeps elsewhere from now on stops, and deletes nothing", StopsWhenMovedByWindows),
        ("folder: once its library may only be read, it says so and lists what stays here", SaysWhenReadOnly),
        ("folder: emptying either side asks first", AsksBeforeEmptying),
        ("folder: documents are locked while they are open, and others' locks count", LocksDocuments),
        ("folder: what a program writes to a file it keeps open is sent", SendsOpenFiles),
        ("folder: a database is only sent once it is closed", SendsDatabaseOnceClosed),
        ("folder: shortcuts to programs stay on the desktop, unless they are wanted", KeepsProgramShortcuts),
        ("folder: one that is not synced any more stays as it is", StaysWhenLetGo),
        ("folder: ending the app at any moment loses nothing", SurvivesEnding),
        ("folder: links and drives in it are left alone", LeavesLinksAlone),
        ("folder: files move between it and a drive", MovesToAndFromDrives),
        ("folder: unfit folders are not offered", RefusesUnfitFolders),
        ("folder: thousands of files and a large one arrive", SyncsMany),
        ("folder: one that another program syncs is recognised", RecognisesOtherPrograms),
        ("folder: pausing stops everything and loses nothing", Pauses),
        ("folder: on a metered connection everything waits, but files still open", WaitsOnMeteredConnection),
    ];

    private async Task SyncsBothWays()
    {
        string library = await person.CreateLibraryAsync("Papers");
        await person.UploadAsync(library, "Letters/same.txt", "same"u8.ToArray());
        await person.UploadAsync(library, "Letters/there.txt", "there"u8.ToArray());
        await person.UploadAsync(library, "differs.txt", "theirs"u8.ToArray());
        string folder = NewFolder("Papers");
        Directory.CreateDirectory(Path.Combine(folder, "Letters"));
        File.WriteAllText(Path.Combine(folder, "Letters", "same.txt"), "same");
        File.WriteAllText(Path.Combine(folder, "Letters", "here.txt"), "here");
        File.WriteAllText(Path.Combine(folder, "differs.txt"), "mine");
        await PairAsync("papers", folder, library);
        IReadOnlyList<string> joined = await FolderSettlesAsync("papers", library, folder);
        Check(joined.Contains("Letters/here.txt = here") && joined.Contains("Letters/there.txt = there") && joined.Contains("differs.txt = theirs"), $"everything of both sides, not {string.Join(", ", joined)}");
        Check(joined.Count(item => item.StartsWith("differs.txt (SFConflict", StringComparison.Ordinal) && item.EndsWith("= mine", StringComparison.Ordinal)) == 1, "what was here to be kept beside it");

        // Changes here, without anybody asking for a look.
        File.WriteAllText(Path.Combine(folder, "new.txt"), "new");
        File.AppendAllText(Path.Combine(folder, "Letters", "here.txt"), " and more");
        File.Move(Path.Combine(folder, "Letters", "same.txt"), Path.Combine(folder, "renamed.txt"));
        File.Delete(Path.Combine(folder, "Letters", "there.txt"));
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "Letters/here.txt") == "here and more" && await person.ReadAsync(library, "renamed.txt") == "same", "changes here are on the server");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "new.txt") == "new" && await person.ReadAsync(library, "Letters/there.txt") is null, "so are a new and a deleted file");

        // Changes there.
        await person.UploadAsync(library, "new.txt", "newer, from elsewhere"u8.ToArray());
        await person.DeleteFileAsync(library, "renamed.txt");
        await person.RenameFolderAsync(library, "Letters", "Mail");
        await RefreshUntilAsync(() => ReadOrNothing(Path.Combine(folder, "new.txt")) == "newer, from elsewhere" && Directory.Exists(Path.Combine(folder, "Mail")), "changes on the server are here");
        await FolderSettlesAsync("papers", library, folder);
        Check(!File.Exists(Path.Combine(folder, "renamed.txt")), "a file that was deleted on the server to be gone");
        Check(ListedItem.In(folder).All(item => !item.IsPlaceholder), "only ordinary files and folders");
        Equal($"{library} 'Mail/here.txt' False True", await Host.SendAsync("item " + Path.Combine(folder, "Mail", "here.txt")), "what the app knows a file in it as");

        // Quiet from now on.
        int changes = await person.CountChangesAsync(library);
        await Task.Delay(WouldHaveArrived);
        Equal(changes, await person.CountChangesAsync(library), "changes in the library while nobody does anything");
        await UnpairAsync("papers");
    }

    private async Task SyncsPart()
    {
        string library = await person.CreateLibraryAsync("Shelf");
        await person.UploadAsync(library, "Computers/Desktop/a.txt", "a"u8.ToArray());
        await person.UploadAsync(library, "Computers/other.txt", "other"u8.ToArray());
        string folder = NewFolder("Desktop");
        File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
        File.WriteAllText(Path.Combine(folder, "desktop.ini"), "[.ShellClassInfo]");
        await PairAsync("desktop", folder, library, "Computers/Desktop");
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "a.txt")), "the server's file is here");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "Computers/Desktop/b.txt") == "b", "the file from here is there");
        Same(["Computers/", "Computers/Desktop/", "Computers/Desktop/a.txt = a", "Computers/Desktop/b.txt = b", "Computers/other.txt = other"], await person.ReadAllAsync(library), "the library");
        Same(["a.txt", "b.txt", "desktop.ini"], Names(folder), "the folder");
        Equal($"{library} 'Computers/Desktop/a.txt' False True", await Host.SendAsync("item " + Path.Combine(folder, "a.txt")), "what the app knows a file as");

        // Its place on the server goes away. Nothing is deleted here, and the app says so.
        await person.RenameFolderAsync(library, "Computers/Desktop", "Desk");
        await RefreshUntilAsync(async () => (await Host.SendAsync("folder desktop")).Contains("trouble=CloudFolderGone", StringComparison.Ordinal), "the app says that the place is gone");
        Same(["a.txt", "b.txt", "desktop.ini"], Names(folder), "the folder then");
        await person.RenameFolderAsync(library, "Computers/Desk", "Desktop");
        await RefreshUntilAsync(async () => await Host.SendAsync("folder desktop") == "fine", "it goes on once the place is back");
        Same(["a.txt", "b.txt", "desktop.ini"], Names(folder), "the folder at last");
        await UnpairAsync("desktop");
    }

    private async Task StopsWhileAway()
    {
        string library = await person.CreateLibraryAsync("Away");
        await person.UploadAsync(library, "a.txt", "a"u8.ToArray());
        string folder = NewFolder("Away");
        await PairAsync("away", folder, library);
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "a.txt")), "the file is here");

        Directory.Move(folder, folder + " moved");
        await RefreshUntilAsync(async () => (await Host.SendAsync("folder away")).Contains("trouble=FolderMissing", StringComparison.Ordinal), "the app says that the folder is missing");

        // Another one takes its place, with something in it that must neither be sent nor changed.
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "other.txt"), "another folder");
        await RefreshUntilAsync(async () => (await Host.SendAsync("folder away")).Contains("trouble=FolderReplaced", StringComparison.Ordinal), "the app says that it is another folder");
        await person.UploadAsync(library, "late.txt", "late"u8.ToArray());
        await Host.SendAsync("refresh");
        await Task.Delay(WouldHaveArrived);
        Same(["a.txt = a", "late.txt = late"], await person.ReadAllAsync(library), "the server");
        Same(["other.txt = another folder"], ReadAll(folder), "the other folder");

        // Back again, with a change that was made meanwhile.
        Directory.Delete(folder, true);
        File.WriteAllText(Path.Combine(folder + " moved", "a.txt"), "changed while away");
        Directory.Move(folder + " moved", folder);
        await RefreshUntilAsync(async () => await person.ReadAsync(library, "a.txt") == "changed while away", "the change is sent once the folder is back");
        Same(["a.txt = changed while away", "late.txt = late"], await FolderSettlesAsync("away", library, folder), "both sides");

        // Changes are noticed again too, not only looked for.
        File.WriteAllText(Path.Combine(folder, "after.txt"), "after");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "after.txt") == "after", "a change is noticed again");
        await UnpairAsync("away");
    }

    /// <summary>What OneDrive does when someone turns on its backup of a folder: it moves the files, and has Windows use its own.</summary>
    private async Task StopsWhenMovedByWindows()
    {
        string library = await person.CreateLibraryAsync("Videos");
        string usual = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string folder = NewFolder("Videos");
        string elsewhere = NewFolder("Taken over");
        await person.UploadAsync(library, "a.txt", "a"u8.ToArray());
        await person.UploadAsync(library, "b.txt", "b"u8.ToArray());

        try
        {
            KeepIn(Videos, folder);
            await PairAsync("videos", folder, library);
            await FolderSettlesAsync("videos", library, folder);
            KeepIn(Videos, elsewhere);
            File.Move(Path.Combine(folder, "a.txt"), Path.Combine(elsewhere, "a.txt"));
            await RefreshUntilAsync(async () => (await Host.SendAsync("folder videos")).Contains("trouble=FolderMoved", StringComparison.Ordinal), "the app says that Windows keeps it elsewhere");
            await Task.Delay(WouldHaveArrived);
            Same(["a.txt = a", "b.txt = b"], await person.ReadAllAsync(library), "the server");

            // Back again, as when the backup is turned off.
            File.Move(Path.Combine(elsewhere, "a.txt"), Path.Combine(folder, "a.txt"));
            KeepIn(Videos, folder);
            Same(["a.txt = a", "b.txt = b"], await FolderSettlesAsync("videos", library, folder), "both sides at last");
        }
        finally
        {
            KeepIn(Videos, usual);
        }

        await UnpairAsync("videos");
    }

    /// <summary>What Windows calls two of its folders.</summary>
    private static readonly Guid Videos = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC");
    private static readonly Guid Desktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");

    /// <summary>Has Windows use a folder as the person's Videos or the like, as OneDrive's backup does.</summary>
    private static void KeepIn(Guid usualFolder, string folder) => Marshal.ThrowExceptionForHR(SHSetKnownFolderPath(in usualFolder, 0, 0, folder));

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHSetKnownFolderPath(in Guid folder, uint flags, nint token, string path);

    private async Task SaysWhenReadOnly()
    {
        string library = await administrator.CreateLibraryAsync("Lent");
        await administrator.ShareAsync(library, person, "rw");
        await administrator.UploadAsync(library, "a.txt", "a"u8.ToArray());
        string folder = NewFolder("Lent");
        await PairAsync("lent", folder, library);
        await FolderSettlesAsync("lent", library, folder);
        await administrator.ChangeShareAsync(library, person, "r");
        await RefreshUntilAsync(async () => (await Host.SendAsync("folder lent")).Contains("read-only=True", StringComparison.Ordinal), "the app says that it may only be read");
        File.WriteAllText(Path.Combine(folder, "mine.txt"), "mine");
        await RefreshUntilAsync(async () => (await Host.SendAsync("unsent")).Contains("mine.txt Added NotAllowed", StringComparison.Ordinal), "a new file is listed as staying here");
        Same(["a.txt = a"], await administrator.ReadAllAsync(library), "the server");

        // Not shared any more at all. The files stay, and someone has to say where they belong now.
        await administrator.EndShareAsync(library, person);
        await RefreshUntilAsync(async () => (await Host.SendAsync("folder lent")).Contains("trouble=Gone", StringComparison.Ordinal), "the app says that the library is gone");
        Same(["a.txt = a", "mine.txt = mine"], ReadAll(folder), "the folder");
        await UnpairAsync("lent");
    }

    private async Task AsksBeforeEmptying()
    {
        string library = await person.CreateLibraryAsync("Emptied");
        await person.UploadAsync(library, "a.txt", "a"u8.ToArray());
        await person.UploadAsync(library, "In/b.txt", "b"u8.ToArray());
        string folder = NewFolder("Emptied");
        await PairAsync("emptied", folder, library);
        await FolderSettlesAsync("emptied", library, folder);

        // Here first, and taken back.
        File.Delete(Path.Combine(folder, "a.txt"));
        Directory.Delete(Path.Combine(folder, "In"), true);
        await RefreshUntilAsync(async () => (await Host.SendAsync("folder emptied")).Contains("held=True", StringComparison.Ordinal), "the app asks before it empties the server");
        Equal(3, (await person.ReadAllAsync(library)).Count, "items on the server until then");
        await Host.SendAsync("undo folder:emptied|" + library);
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "In", "b.txt")), "the files come back");
        Same(["In/", "In/b.txt = b", "a.txt = a"], await FolderSettlesAsync("emptied", library, folder), "both sides after that");

        // There, and kept.
        await person.DeleteFileAsync(library, "a.txt");
        await person.DeleteFolderAsync(library, "In");
        await RefreshUntilAsync(async () => (await Host.SendAsync("folder emptied")).Contains("removals=True", StringComparison.Ordinal), "the app asks before it empties the folder");
        Equal(3, ReadAll(folder).Count, "items here until then");
        await Host.SendAsync("keep-removed emptied");
        await RefreshUntilAsync(async () => (await TryReadAllAsync(person, library)).Contains("In/b.txt = b"), "the files are on the server again");
        Same(["In/", "In/b.txt = b", "a.txt = a"], await FolderSettlesAsync("emptied", library, folder), "both sides after that too");

        // There again, and agreed to.
        await person.DeleteFileAsync(library, "a.txt");
        await person.DeleteFolderAsync(library, "In");
        await RefreshUntilAsync(async () => (await Host.SendAsync("folder emptied")).Contains("removals=True", StringComparison.Ordinal), "the app asks again");
        await Host.SendAsync("allow-removals emptied");
        await RefreshUntilAsync(() => Names(folder).Length == 0, "the files go once someone agreed");
        Check(Directory.Exists(folder), "the folder itself to stay");
        await UnpairAsync("emptied");
    }

    private async Task LocksDocuments()
    {
        string library = await person.CreateLibraryAsync("Together");
        await person.ShareAsync(library, administrator, "rw");
        await person.UploadAsync(library, "Mine/plan.docx", "first"u8.ToArray());
        await person.UploadAsync(library, "Mine/theirs.docx", "theirs"u8.ToArray());
        string folder = NewFolder("Together");
        await PairAsync("together", folder, library, "Mine");
        await FolderSettlesAsync("together", library, folder, "Mine");

        using (OpenDocument document = new(folder, "plan.docx"))
        {
            await LockIsAsync(library, "Mine/plan.docx", "mine", "the document is locked while it is open");
            document.Write("second");
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "Mine/plan.docx") == "second", "what was saved is on the server", 50);
        }

        await LockIsAsync(library, "Mine/plan.docx", "free", "the lock ends");
        await administrator.SetLockAsync(library, "Mine/theirs.docx", true);
        string theirs = Path.Combine(folder, "theirs.docx");
        await RefreshUntilAsync(() => IsReadOnly(theirs), "a document that someone else locked is read-only");

        // The other person's work still arrives, and stays protected.
        await administrator.UploadAsync(library, "Mine/theirs.docx", "theirs, longer"u8.ToArray());
        await RefreshUntilAsync(() => ReadOrNothing(theirs) == "theirs, longer", "their changes arrive");
        Check(IsReadOnly(theirs), "it to be read-only still");

        // Deleted all the same, it stays on the server for as long as it is locked.
        File.SetAttributes(theirs, FileAttributes.Normal);
        File.Delete(theirs);
        await Host.SendAsync("refresh");
        await Task.Delay(WouldHaveArrived);
        Equal("theirs, longer", await person.ReadAsync(library, "Mine/theirs.docx"), "the locked document on the server");
        await administrator.SetLockAsync(library, "Mine/theirs.docx", false);
        await RefreshUntilAsync(async () => await person.ReadAsync(library, "Mine/theirs.docx") is null, "it goes once the lock is gone");

        // Let go while something is locked, nothing here may stay read-only.
        await administrator.SetLockAsync(library, "Mine/plan.docx", true);
        await RefreshUntilAsync(() => IsReadOnly(Path.Combine(folder, "plan.docx")), "the other document is read-only");
        await UnpairAsync("together");
        await Wait.UntilAsync(() => !IsReadOnly(Path.Combine(folder, "plan.docx")), "it can be written to again");
    }

    private async Task SendsOpenFiles()
    {
        string library = await person.CreateLibraryAsync("Kept open");
        string folder = NewFolder("Kept open");
        string path = Path.Combine(folder, "journal.txt");
        File.WriteAllText(path, "first");
        File.WriteAllText(Path.Combine(folder, "one name.txt"), "first");
        CreateSecondName(Path.Combine(folder, "one name.txt"), Path.Combine(folder, "another name.txt"));
        await PairAsync("open", folder, library);
        await FolderSettlesAsync("open", library, folder);

        // Windows does not bring the list of the folder up to date before the file is closed.
        using (FileStream journal = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            journal.Write("again"u8);
            journal.Flush(flushToDisk: true);
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "journal.txt") == "again", "it is sent while it is open", 60);
            journal.Write(", and more"u8);
            journal.Flush(flushToDisk: true);
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "journal.txt") == "again, and more", "so is what follows", 60);
        }

        File.WriteAllText(Path.Combine(folder, "one name.txt"), "changed");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "another name.txt") == "changed", "a change shows under the file's other name too");
        await FolderSettlesAsync("open", library, folder);
        await UnpairAsync("open");
    }

    private async Task SendsDatabaseOnceClosed()
    {
        string library = await person.CreateLibraryAsync("Databases");
        string folder = NewFolder("Databases");
        string path = Path.Combine(folder, "shop.db");
        File.WriteAllText(path, "first");
        File.WriteAllText(Path.Combine(folder, "journal.txt"), "first");
        await PairAsync("databases", folder, library);
        await FolderSettlesAsync("databases", library, folder);

        using (FileStream database = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        using (FileStream journal = new(Path.Combine(folder, "journal.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            database.Write("again"u8);
            database.Flush(flushToDisk: true);
            journal.Write("again"u8);
            journal.Flush(flushToDisk: true);

            // The other file shows that enough time went by.
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "journal.txt") == "again", "an ordinary file is sent while it is open", 60);
            await Task.Delay(WouldHaveArrived);
            Equal("first", await person.ReadAsync(library, "shop.db"), "the database on the server while it is open");
            Check((await Host.SendAsync("unsent")).Contains("shop.db Edited InUse", StringComparison.Ordinal), "it to be listed as waiting for its program");
        }

        await Wait.UntilAsync(async () => await person.ReadAsync(library, "shop.db") == "again", "it is sent once it is closed", 60);
        await FolderSettlesAsync("databases", library, folder);
        await UnpairAsync("databases");
    }

    private async Task KeepsProgramShortcuts()
    {
        string library = await person.CreateLibraryAsync("Shared desktop");
        string usual = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string folder = NewFolder("Shared desktop");
        string elsewhere = NewFolder("Beside the desktop");
        string document = Path.Combine(elsewhere, "Plan.txt");
        File.WriteAllText(document, "plan");

        MakeShortcut(Path.Combine(folder, "Notepad.lnk"), @"C:\Windows\System32\notepad.exe");
        MakeShortcut(Path.Combine(folder, "By variable.lnk"), @"%windir%\System32\cmd.exe");
        MakeShortcut(Path.Combine(folder, "Plan.lnk"), document);
        MakeShortcut(Path.Combine(folder, "Folder.lnk"), elsewhere);
        File.WriteAllText(Path.Combine(folder, "Game.url"), "[InternetShortcut]\r\nURL=steam://rungameid/1\r\n");
        File.WriteAllText(Path.Combine(folder, "Website.url"), "[InternetShortcut]\r\nURL=https://example.com/\r\n");

        string[] always = ["Folder.lnk", "Plan.lnk", "Website.url"];
        string[] all = ["By variable.lnk", "Folder.lnk", "Game.url", "Notepad.lnk", "Plan.lnk", "Website.url"];

        try
        {
            KeepIn(Desktop, folder);
            await PairAsync("shared-desktop", folder, library);
            await Wait.UntilAsync(async () => (await person.ListAsync(library, string.Empty)).Count >= always.Length, "the other shortcuts are sent");
            await Task.Delay(WouldHaveArrived);
            Same(always, (await person.ListAsync(library, string.Empty)).Order(StringComparer.Ordinal), "the server");
            Equal(string.Empty, await Host.SendAsync("unsent"), "what counts as waiting");

            await Host.SendAsync("prefer shortcuts");
            await Wait.UntilAsync(async () => (await person.ListAsync(library, string.Empty)).Count == all.Length, "the rest follows once it is wanted");
            Same(all, (await person.ListAsync(library, string.Empty)).Order(StringComparer.Ordinal), "the server then");

            await Host.SendAsync("prefer");
            await Task.Delay(WouldHaveArrived);
            Same(all, (await person.ListAsync(library, string.Empty)).Order(StringComparer.Ordinal), "the server after it was turned off again");
            Same(all, Names(folder).Where(name => !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal), "the desktop");
        }
        finally
        {
            KeepIn(Desktop, usual);
            await Host.SendAsync("prefer");
        }

        await UnpairAsync("shared-desktop");
    }

    /// <summary>Has Windows itself make a shortcut, as programs do when they are installed.</summary>
    private static void MakeShortcut(string path, string target)
    {
        Type maker = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(maker)!;
        dynamic shortcut = shell.CreateShortcut(path);
        shortcut.TargetPath = target;
        shortcut.Save();
    }

    private async Task StaysWhenLetGo()
    {
        string library = await person.CreateLibraryAsync("Let go");
        await person.UploadAsync(library, "a.txt", "a"u8.ToArray());
        string folder = NewFolder("Let go");
        await PairAsync("letting-go", folder, library);
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "a.txt")), "the file is here");
        File.WriteAllText(Path.Combine(folder, "last.txt"), "last");
        await UnpairAsync("letting-go");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "last.txt") == "last", "the last change was still sent");

        // Neither side follows the other any more.
        File.Delete(Path.Combine(folder, "a.txt"));
        await person.DeleteFileAsync(library, "last.txt");
        await Host.SendAsync("refresh");
        await Task.Delay(WouldHaveArrived);
        Same(["a.txt = a"], await person.ReadAllAsync(library), "the server");
        Same(["last.txt = last"], ReadAll(folder), "the folder");

        // Synced once more, nothing counts as deleted, since neither side knows what the other had.
        await PairAsync("again", folder, library);
        Same(["a.txt = a", "last.txt = last"], await FolderSettlesAsync("again", library, folder), "both sides");

        // Signing out takes every drive away, and leaves the folder as it is.
        await Host.LeaveAsync(keepDownloaded: false);
        Same(["a.txt = a", "last.txt = last"], ReadAll(folder), "the folder after signing out");
        await Host.StartAsync();
        await UnpairAsync("again");
    }

    private async Task SurvivesEnding()
    {
        const int large = 60_000_000;
        string library = await person.CreateLibraryAsync("Ended");
        byte[] contents = RandomNumberGenerator.GetBytes(large);
        await person.UploadAsync(library, "large.bin", contents);
        await person.UploadManyAsync(library, "Many", [.. Enumerable.Range(1, 60).Select(i => $"{i}.txt")]);
        string folder = NewFolder("Ended");

        for (int i = 0; i < 40; i++)
        {
            File.WriteAllText(Path.Combine(folder, $"mine {i}.txt"), $"mine {i}");
        }

        await PairAsync("ended", folder, library);
        Random random = new(7);

        for (int time = 0; time < 8; time++)
        {
            await Task.Delay(random.Next(200, 2500));
            await HostControl.KillAsync();
            File.WriteAllText(Path.Combine(folder, $"while closed {time}.txt"), "closed");
            File.Delete(Path.Combine(folder, $"mine {time}.txt"));

            // Whatever has the file's name is all of it.
            string path = Path.Combine(folder, "large.bin");
            Check(!File.Exists(path) || SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(SHA256.HashData(contents)), "a file never to be there in part");
            await Host.StartAsync();
        }

        await Wait.UntilAsync(async () => await Host.SendAsync("folder ended") == "fine" && File.Exists(Path.Combine(folder, "large.bin")), "everything is done", 60);
        IReadOnlyList<string> there = [];
        await RefreshUntilAsync(async () => (there = await person.ListAsync(library, string.Empty)).Count == 2 + 40 - 8 + 8 && Names(folder).SequenceEqual(there.Order(StringComparer.InvariantCultureIgnoreCase)), "both sides have the same");
        Check(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(folder, "large.bin"))).SequenceEqual(SHA256.HashData(contents)), "the large file to be whole");
        Equal(60, Names(Path.Combine(folder, "Many")).Length, "the files that were downloaded");
        await UnpairAsync("ended");
    }

    private async Task LeavesLinksAlone()
    {
        string library = await person.CreateLibraryAsync("Linked");
        await person.UploadAsync(library, "My Music/song.txt", "song"u8.ToArray());
        await person.UploadAsync(library, "a.txt", "a"u8.ToArray());
        string folder = NewFolder("Linked");
        string elsewhere = NewFolder("Elsewhere");
        File.WriteAllText(Path.Combine(elsewhere, "private.txt"), "private");
        DiskScenarios.MakeJunction(Path.Combine(folder, "My Music"), elsewhere);
        DiskScenarios.MakeJunction(Path.Combine(folder, "My Videos"), elsewhere);
        File.CreateSymbolicLink(Path.Combine(folder, "link.txt"), Path.Combine(elsewhere, "private.txt"));
        File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
        await PairAsync("linked", folder, library);
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "a.txt")), "the ordinary file is here");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "b.txt") == "b", "the ordinary file is there");
        await Task.Delay(WouldHaveArrived);
        Same(["My Music/", "My Music/song.txt = song", "a.txt = a", "b.txt = b"], await person.ReadAllAsync(library), "the server");
        Same(["private.txt = private"], ReadAll(elsewhere), "the folder that the links lead to");
        Equal("fine", await Host.SendAsync("folder linked"), "what the app has to say about it");
        Directory.Delete(Path.Combine(folder, "My Music"));
        Directory.Delete(Path.Combine(folder, "My Videos"));
        await UnpairAsync("linked");

        // Another program's cloud folder in a synced one, here the drives themselves, whose files are only online.
        string shown = await person.CreateLibraryAsync("Shown in the drive");
        await person.UploadAsync(shown, "online.txt", "online"u8.ToArray());
        string online = Path.Combine(await LibraryAsync("Shown in the drive"), "online.txt");
        await RefreshUntilAsync(() => File.Exists(online), "the file is shown in the drive");
        string around = await person.CreateLibraryAsync("Around");
        File.WriteAllText(Path.Combine(TestFolder.Drives, "beside.txt"), "beside");
        Equal("HoldsDrives", await Host.SendAsync($"pair around|{TestFolder.Drives}|{around}|"), "what the app would say about such a folder");
        await Wait.UntilAsync(async () => await person.ReadAsync(around, "beside.txt") == "beside", "what is beside the drive is sent");
        await Task.Delay(WouldHaveArrived);
        Same(["beside.txt = beside"], await person.ReadAllAsync(around), "the server, without the drive");
        Check(!IsHere(online), "a file that is only online not to be downloaded");
        await UnpairAsync("around");
        File.Delete(Path.Combine(TestFolder.Drives, "beside.txt"));
    }

    private async Task MovesToAndFromDrives()
    {
        string inDrive = await person.CreateLibraryAsync("From the drive");
        await person.UploadAsync(inDrive, "online.txt", "online"u8.ToArray());
        await person.UploadAsync(inDrive, "here.txt", "here"u8.ToArray());
        await person.UploadAsync(inDrive, "Folder/deep.txt", "deep"u8.ToArray());
        string drive = await LibraryAsync("From the drive");
        await RefreshUntilAsync(() => Names(drive).Length == 3, "everything is shown");
        Equal("here", File.ReadAllText(Path.Combine(drive, "here.txt")), "contents");
        string library = await person.CreateLibraryAsync("To the folder");
        string folder = NewFolder("To the folder");
        File.WriteAllText(Path.Combine(folder, "going.txt"), "going");
        await PairAsync("moving", folder, library);
        await FolderSettlesAsync("moving", library, folder);

        File.Move(Path.Combine(drive, "here.txt"), Path.Combine(folder, "here.txt"));
        File.Move(Path.Combine(drive, "online.txt"), Path.Combine(folder, "online.txt"));
        File.Copy(Path.Combine(drive, "Folder", "deep.txt"), Path.Combine(folder, "deep.txt"));
        File.Move(Path.Combine(folder, "going.txt"), Path.Combine(drive, "going.txt"));
        Same(["deep.txt = deep", "here.txt = here", "online.txt = online"], await FolderSettlesAsync("moving", library, folder), "the folder and its library");
        await RefreshUntilAsync(async () => (await TryReadAllAsync(person, inDrive)).SequenceEqual(["Folder/", "Folder/deep.txt = deep", "going.txt = going"]), "the library in the drive");

        // They are files like any others from then on.
        File.AppendAllText(Path.Combine(folder, "online.txt"), " and changed");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "online.txt") == "online and changed", "a change to a file from the drive is sent");
        await person.UploadAsync(library, "here.txt", "newer"u8.ToArray());
        await RefreshUntilAsync(() => ReadOrNothing(Path.Combine(folder, "here.txt")) == "newer", "a new version of one arrives");
        await UnpairAsync("moving");
    }

    private async Task RefusesUnfitFolders()
    {
        string library = await person.CreateLibraryAsync("Fit");
        string folder = NewFolder("Fit");
        Directory.CreateDirectory(Path.Combine(folder, "Inner"));
        await PairAsync("fit", folder, library);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        DiskScenarios.MakeJunction(Path.Combine(Around, "Fit link"), folder);

        foreach ((string path, string problem) in new[]
        {
            (NewFolder("Free"), "None"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "None"),
            (Path.Combine(Around, "nothing"), "Missing"),
            (folder, "AlreadySynced"),
            (Path.Combine(folder, "Inner"), "AlreadySynced"),
            (Around, "AlreadySynced"),
            (Path.Combine(Around, "Fit link", "Inner"), "AlreadySynced"),
            (Main, "InCloud"),
            (TestFolder.Drives, "HoldsDrives"),
            (profile, "NotPersonal"),
            (Path.Combine(profile, "AppData", "Local"), "NotPersonal"),
            (@"C:\", "NotPersonal"),
            (@"C:\Windows\Temp", "NotPersonal"),
            (@"\\localhost\C$\Users", "NotFixed"),
        })
        {
            Equal(problem, (await Host.SendAsync("look " + path)).Split(' ')[0], path);
        }

        Directory.Delete(Path.Combine(Around, "Fit link"));
        await UnpairAsync("fit");
    }

    private async Task RecognisesOtherPrograms()
    {
        string folder = NewFolder("Shared twice");
        string inner = Directory.CreateDirectory(Path.Combine(folder, "Inner")).FullName;
        string deep = Directory.CreateDirectory(Path.Combine(inner, "Deep")).FullName;
        Equal("(none)", await Host.SendAsync("other " + inner), "the program that syncs an ordinary folder");
        DirectoryInfo mark = Directory.CreateDirectory(Path.Combine(inner, ".stfolder"));
        mark.Attributes |= FileAttributes.Hidden;

        foreach (string path in new[] { inner, deep, folder })
        {
            Equal("Syncthing", await Host.SendAsync("other " + path), "the program that syncs " + path);
            Equal("None", (await Host.SendAsync("look " + path)).Split(' ')[0], "what keeps it from being synced");
        }

        mark.Delete();
        File.WriteAllText(Path.Combine(folder, ".sync_1a2b3c4d.db"), "n");
        Equal("Nextcloud/ownCloud", await Host.SendAsync("other " + deep), "the program that syncs a folder two levels up");
    }

    private async Task SyncsMany()
    {
        const int count = 3000;
        string library = await person.CreateLibraryAsync("Many");
        string folder = NewFolder("Many");

        for (int i = 0; i < count; i++)
        {
            string inner = Path.Combine(folder, $"Folder {i % 30}");
            Directory.CreateDirectory(inner);
            File.WriteAllText(Path.Combine(inner, $"{i}.txt"), $"file {i}");
        }

        byte[] contents = RandomNumberGenerator.GetBytes(150_000_000);
        File.WriteAllBytes(Path.Combine(folder, "large.bin"), contents);
        System.Diagnostics.Stopwatch time = System.Diagnostics.Stopwatch.StartNew();
        await PairAsync("many", folder, library);
        await Wait.UntilAsync(async () => await Host.SendAsync("folder many") == "fine" && (await person.ListAsync(library, string.Empty)).Count == 31 && await Host.SendAsync("unsent") == string.Empty, "everything is sent", 100);
        Console.WriteLine($"  sending {count} files and a large one took {time.Elapsed.TotalSeconds:0} s");
        await UnpairAsync("many");

        // The same again for a new folder, all of it downloaded.
        string second = NewFolder("Many again");
        time.Restart();
        await PairAsync("many-again", second, library);
        await Wait.UntilAsync(() => Directory.EnumerateFiles(second, "*.txt", System.IO.SearchOption.AllDirectories).Count() == count && File.Exists(Path.Combine(second, "large.bin")), "everything is downloaded", 100);
        Console.WriteLine($"  downloading them took {time.Elapsed.TotalSeconds:0} s");
        Check(SHA256.HashData(File.ReadAllBytes(Path.Combine(second, "large.bin"))).SequenceEqual(SHA256.HashData(contents)), "the large file to be whole");
        Equal("file 1234", File.ReadAllText(Path.Combine(second, $"Folder {1234 % 30}", "1234.txt")), "one of the files");
        Equal(count + 1, Directory.EnumerateFiles(second, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).Count(), "files, with no download left behind");
        await UnpairAsync("many-again");
    }

    private async Task Pauses()
    {
        string library = await person.CreateLibraryAsync("Paused folder");
        await person.UploadAsync(library, "a.txt", "a"u8.ToArray());
        string folder = NewFolder("Paused folder");
        await PairAsync("paused", folder, library);
        await FolderSettlesAsync("paused", library, folder);
        await Host.SendAsync("pause 600");
        File.WriteAllText(Path.Combine(folder, "mine.txt"), "mine");
        await person.UploadAsync(library, "theirs.txt", "theirs"u8.ToArray());
        await Host.SendAsync("refresh");
        await Task.Delay(WouldHaveArrived);
        Same(["a.txt = a", "theirs.txt = theirs"], await person.ReadAllAsync(library), "the server during the pause");
        Same(["a.txt = a", "mine.txt = mine"], ReadAll(folder), "the folder during the pause");
        Equal("Paused folder/mine.txt Added InLine", await Host.SendAsync("unsent"), "what is not on the server yet");
        await Host.SendAsync("resume");
        Same(["a.txt = a", "mine.txt = mine", "theirs.txt = theirs"], await FolderSettlesAsync("paused", library, folder), "both sides after it");
        await UnpairAsync("paused");
    }

    private async Task WaitsOnMeteredConnection()
    {
        string shown = await person.CreateLibraryAsync("Metered drive");
        await person.UploadAsync(shown, "online.txt", "online"u8.ToArray());
        string online = Path.Combine(await LibraryAsync("Metered drive"), "online.txt");
        await RefreshUntilAsync(() => File.Exists(online), "the file is shown in the drive");
        string library = await person.CreateLibraryAsync("Metered folder");
        string folder = NewFolder("Metered folder");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        await PairAsync("metered", folder, library);
        await FolderSettlesAsync("metered", library, folder);

        await Host.SendAsync("metered on");
        await Host.WaitForAsync("Metered");
        File.WriteAllText(Path.Combine(folder, "mine.txt"), "mine");
        await person.UploadAsync(library, "theirs.txt", "theirs"u8.ToArray());
        await Host.SendAsync("refresh");
        await Task.Delay(WouldHaveArrived);
        Same(["a.txt = a", "theirs.txt = theirs"], await person.ReadAllAsync(library), "the server meanwhile");
        Same(["a.txt = a", "mine.txt = mine"], ReadAll(folder), "the folder meanwhile");
        Check(!IsHere(online), "the file in the drive not to be here yet");
        Equal("online", File.ReadAllText(online), "a file that is opened in the drive");

        // The person's own pause counts first, and its end does not end this.
        await Host.SendAsync("pause 600");
        await Host.WaitForAsync("Paused");
        await Host.SendAsync("resume");
        await Host.WaitForAsync("Metered");

        // Allowed by the setting, on the same connection.
        await Host.SendAsync("prefer metered");
        await Host.WaitForAsync("UpToDate");
        Same(["a.txt = a", "mine.txt = mine", "theirs.txt = theirs"], await FolderSettlesAsync("metered", library, folder), "both sides once it is allowed");

        // Waiting again, until there is another connection.
        await Host.SendAsync("prefer");
        await Host.WaitForAsync("Metered");
        File.WriteAllText(Path.Combine(folder, "later.txt"), "later");
        await Task.Delay(WouldHaveArrived);
        Check(await person.ReadAsync(library, "later.txt") is null, "a file made then to wait");
        await Host.SendAsync("metered off");
        await Host.WaitForAsync("UpToDate");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "later.txt") == "later", "it is sent over the next connection");
        await UnpairAsync("metered");
    }

    private static void CreateSecondName(string file, string name) => new WindowsMachineDisk().LinkAnother(file, name);

    /// <summary>Makes a folder of the person's own.</summary>
    private static string NewFolder(string name) => Directory.CreateDirectory(Path.Combine(Around, name)).FullName;

    private async Task PairAsync(string name, string folder, string library, string place = "") =>
        Equal("None", await Host.SendAsync($"pair {name}|{folder}|{library}|{place}"), "what is wrong with the folder");

    private Task UnpairAsync(string name) => Host.SendAsync("unpair " + name);

    /// <summary>Waits until a folder and its library have the same.</summary>
    /// <param name="name">What the pair is called.</param>
    /// <param name="library">The library.</param>
    /// <param name="folder">The folder here.</param>
    /// <param name="place">The folder in the library. Empty for all of it.</param>
    /// <returns>What that is.</returns>
    private async Task<IReadOnlyList<string>> FolderSettlesAsync(string name, string library, string folder, string place = "")
    {
        string start = place.Length == 0 ? string.Empty : place + "/";
        IReadOnlyList<string> here = [];
        IReadOnlyList<string> there = [];

        try
        {
            await RefreshUntilAsync(
                async () =>
                {
                    there = [.. (await TryReadAllAsync(person, library)).Where(item => item.StartsWith(start, StringComparison.Ordinal)).Select(item => item[start.Length..]).Where(item => item.Length > 0)];
                    here = TryReadAll(folder);
                    return here.SequenceEqual(there) && await Host.SendAsync("folder " + name) == "fine";
                },
                "the folder and its library are the same");
        }
        catch (TimeoutException e)
        {
            throw new InvalidOperationException($"{e.Message}: {await Host.SendAsync("folder " + name)}\nonly here: {string.Join(", ", here.Except(there).Take(10))}\nonly there: {string.Join(", ", there.Except(here).Take(10))}");
        }

        return here;
    }

    private Task LockIsAsync(string library, string path, string expected, string what) =>
        Wait.UntilAsync(async () => await person.GetLockAsync(library, path) == expected, what, 40);
}

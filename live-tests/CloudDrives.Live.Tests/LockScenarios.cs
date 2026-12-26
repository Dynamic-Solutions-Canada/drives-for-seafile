using SeafileSync.Tests;
using static SeafileSync.Tests.Harness;

namespace CloudDrives.Tests;

/// <summary>
/// Opens documents the way Office does and has someone else lock files, and checks that nobody's work is ever in the way
/// of anybody else's.
/// </summary>
internal sealed class LockScenarios(TestServer administrator, TestServer person, HostControl host) : DriveUse(host)
{
    /// <summary>Long enough for the app to have noticed a change on the server or here.</summary>
    private static readonly TimeSpan WouldBeNoticed = TimeSpan.FromSeconds(7);

    public (string Name, Func<Task> Body)[] All =>
    [
        ("a document is locked while it is open and until its changes are sent", LocksOpenDocuments),
        ("a document that someone else locked can be read here and nothing else", ProtectsLockedFiles),
        ("a change made before a lock was known waits and then arrives", HoldsBackChanges),
        ("a lock that a crash left behind is ended", EndsLeftoverLocks),
        ("turning a drive off ends its locks", EndsLocksWhenTurnedOff),
        ("a folder that may only be read refuses changes, and the rest does not", ProtectsReadOnlyFolders),
        ("Explorer's menu locks files and ends that", LocksFromTheMenu),
    ];

    private async Task LocksOpenDocuments()
    {
        string library = await person.CreateLibraryAsync("Open documents");
        await person.UploadAsync(library, "Plans/report.docx", "first"u8.ToArray());
        string folder = Path.Combine(await LibraryAsync("Open documents"), "Plans");
        Names(folder);

        try
        {
            using (OpenDocument document = new(folder, "report.docx"))
            {
                await LockIsAsync(library, "Plans/report.docx", "mine", "the document is locked");
                document.Write("second");

                // Office keeps the document open while it is saved, so its changes are sent under the lock.
                await Wait.UntilAsync(async () => await person.ReadAsync(library, "Plans/report.docx") == "second", "what was saved is on the server", 50);
                Equal("mine", await person.GetLockAsync(library, "Plans/report.docx"), "the lock while it is still open");
                await Host.AnswerAsync("500", "PUT /seafhttp/");
                document.Write("third");
            }

            await Task.Delay(WouldBeNoticed);
            Equal("mine", await person.GetLockAsync(library, "Plans/report.docx"), "the lock while its last changes are not sent");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
        }

        await LockIsAsync(library, "Plans/report.docx", "free", "the lock ends");
        Equal("third", await person.ReadAsync(library, "Plans/report.docx"), "the document by then");
        Same(["Plans/", "Plans/report.docx = third"], await person.ReadAllAsync(library), "the server, without the file that says who has it open");
    }

    private async Task LocksFromTheMenu()
    {
        string library = await person.CreateLibraryAsync("From the menu");
        await person.ShareAsync(library, administrator, "rw");
        await person.UploadAsync(library, "Plans/a.txt", "a"u8.ToArray());
        await person.UploadAsync(library, "Plans/b.txt", "b"u8.ToArray());
        await person.UploadAsync(library, "Plans/theirs.txt", "theirs"u8.ToArray());
        await administrator.SetLockAsync(library, "Plans/theirs.txt", true);
        string folder = Path.Combine(await LibraryAsync("From the menu"), "Plans");
        Names(folder);
        (string a, string b, string theirs) = (Path.Combine(folder, "a.txt"), Path.Combine(folder, "b.txt"), Path.Combine(folder, "theirs.txt"));

        await RefreshUntilAsync(() => AskedMenu.TextFor(theirs) == "Wait (disabled)", "the menu knows of a lock of someone else");
        Equal("Lock", AskedMenu.TextFor(a), "for a free file");
        Equal("(hidden)", AskedMenu.TextFor(folder), "for a folder");
        Equal("(hidden)", AskedMenu.TextFor(Environment.SystemDirectory), "for something in no drive");
        Equal("(hidden)", AskedMenu.GroupTextFor(Environment.SystemDirectory), "the whole entry for something in no drive");
        Equal(DriveHost.MenuTitle, AskedMenu.GroupTextFor(a), "the entry the commands are under");
        Equal(DriveHost.MenuIcon, AskedMenu.GroupIconFor(a), "the icon of that entry");

        AskedMenu.Choose(a, b);
        await LockIsAsync(library, "Plans/a.txt", "mine", "the first is locked");
        await LockIsAsync(library, "Plans/b.txt", "mine", "the second is locked");
        await RefreshUntilAsync(() => AskedMenu.TextFor(a, b) == "Unlock", "the menu offers to end that");
        Equal("(hidden)", AskedMenu.TextFor(a, theirs), "for files that differ");

        AskedMenu.Choose(a);
        await LockIsAsync(library, "Plans/a.txt", "free", "the first lock ends");
        Equal("mine", await person.GetLockAsync(library, "Plans/b.txt"), "the other");

        // Closed, the app is not started because a menu opens, and nothing is offered.
        await Host.StopAsync();
        Equal("(hidden)", AskedMenu.TextFor(b), "while the app is closed");
        Equal("(hidden)", AskedMenu.GroupTextFor(b), "the whole entry while the app is closed");
        await Host.StartAsync();
        await RefreshUntilAsync(() => AskedMenu.TextFor(b) == "Unlock", "the menu works again");
        AskedMenu.Choose(b);
        await LockIsAsync(library, "Plans/b.txt", "free", "the second lock ends");
    }

    private async Task ProtectsLockedFiles()
    {
        string library = await person.CreateLibraryAsync("Taken");
        await person.ShareAsync(library, administrator, "rw");
        await person.UploadAsync(library, "Docs/taken.docx", "one"u8.ToArray());
        await person.UploadAsync(library, "Docs/free.docx", "free"u8.ToArray());
        string folder = Path.Combine(await LibraryAsync("Taken"), "Docs");
        string path = Path.Combine(folder, "taken.docx");
        Equal("one", File.ReadAllText(path), "contents before");

        await administrator.SetLockAsync(library, "Docs/taken.docx", true);
        await RefreshUntilAsync(() => IsReadOnly(path), "the locked file is marked as read-only");
        await RefusedAsync(() => File.WriteAllText(path, "mine"), "writing to it");
        await RefusedAsync(() => File.Move(path, Path.Combine(folder, "renamed.docx")), "renaming it");
        await RefusedAsync(() => Directory.Delete(folder, true), "deleting the folder it is in");

        // Anyone can take the mark off, and then the app itself has to refuse.
        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        await RefusedAsync(() => File.Delete(path), "deleting it");
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        Equal("one", File.ReadAllText(path), "its contents after all that");

        // What the other person saves still arrives, also in a file that is marked as read-only.
        await administrator.UploadAsync(library, "Docs/taken.docx", "two, longer"u8.ToArray());
        await RefreshUntilAsync(() => ReadOrNothing(path) == "two, longer", "the other person's changes show");
        Check(IsReadOnly(path), "it is still marked as read-only");

        await administrator.SetLockAsync(library, "Docs/taken.docx", false);
        await RefreshUntilAsync(() => !IsReadOnly(path), "the mark goes with the lock");
        File.WriteAllText(path, "mine at last");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "Docs/taken.docx") == "mine at last", "it can be changed again");

        // Someone else's lock does not keep them from deleting it, and then it goes here too.
        await administrator.SetLockAsync(library, "Docs/taken.docx", true);
        await RefreshUntilAsync(() => IsReadOnly(path), "it is marked as read-only again");
        await administrator.DeleteFileAsync(library, "Docs/taken.docx");
        await RefreshUntilAsync(() => !File.Exists(path), "a read-only file that is gone from the server goes here too");
    }

    private async Task HoldsBackChanges()
    {
        string library = await person.CreateLibraryAsync("Crossing");
        await person.ShareAsync(library, administrator, "rw");
        await person.UploadAsync(library, "crossing.docx", "before"u8.ToArray());
        await person.UploadAsync(library, "other.txt", "before"u8.ToArray());
        string folder = await LibraryAsync("Crossing");
        string path = Path.Combine(folder, "crossing.docx");
        Equal("before", File.ReadAllText(path), "contents before");
        await Host.SendAsync("cut");

        try
        {
            await administrator.SetLockAsync(library, "crossing.docx", true);
            File.WriteAllText(path, "made without a connection");
            File.WriteAllText(Path.Combine(folder, "other.txt"), "after");
        }
        finally
        {
            await Host.SendAsync("restore");
        }

        await Wait.UntilAsync(async () => await person.ReadAsync(library, "other.txt") == "after", "a change to another file is not held up");
        await Task.Delay(WouldBeNoticed);
        Equal("before", await person.ReadAsync(library, "crossing.docx"), "the locked file on the server");
        Equal("made without a connection", File.ReadAllText(path), "the changed file here");
        await administrator.SetLockAsync(library, "crossing.docx", false);
        await RefreshUntilAsync(() => person.ReadAsync(library, "crossing.docx").Result == "made without a connection", "the change arrives once the lock is gone");
        Same(["crossing.docx = made without a connection", "other.txt = after"], await SettleAsync(person, library, folder), "both sides");
    }

    private async Task EndsLeftoverLocks()
    {
        string library = await person.CreateLibraryAsync("Crash");
        await person.UploadAsync(library, "crash.docx", "first"u8.ToArray());
        string folder = await LibraryAsync("Crash");
        OpenDocument document = new(folder, "crash.docx");
        await LockIsAsync(library, "crash.docx", "mine", "the document is locked");
        await HostControl.KillAsync();

        // The program crashed with it, so nobody deletes the file that says who has the document open.
        document.Crash();
        await Host.StartAsync();
        await LockIsAsync(library, "crash.docx", "free", "the lock is ended after a new start");
        Check(File.Exists(Path.Combine(folder, "~$crash.docx")), "the leftover file is still here");
        File.Delete(Path.Combine(folder, "~$crash.docx"));
    }

    private async Task EndsLocksWhenTurnedOff()
    {
        string library = await person.CreateLibraryAsync("Turned off");
        await person.UploadAsync(library, "leaving.docx", "first"u8.ToArray());
        string folder = await LibraryAsync("Turned off");

        using (OpenDocument document = new(folder, "leaving.docx"))
        {
            await LockIsAsync(library, "leaving.docx", "mine", "the document is locked");
        }

        // Closed just now, and there is no waiting for the next look at the drives.
        await Host.SendAsync("on none");

        try
        {
            await LockIsAsync(library, "leaving.docx", "free", "the lock is ended");
        }
        finally
        {
            await Host.SendAsync("on main");
            await RefreshUntilAsync(() => Directory.Exists(folder), "the drive is back");
        }
    }

    private async Task ProtectsReadOnlyFolders()
    {
        string library = await administrator.CreateLibraryAsync("Partly fixed");
        await administrator.UploadAsync(library, "Fixed/rules.txt", "rules"u8.ToArray());
        await administrator.UploadAsync(library, "Fixed/deep/more.txt", "more"u8.ToArray());
        await administrator.UploadAsync(library, "Open/notes.txt", "notes"u8.ToArray());
        await administrator.ShareAsync(library, person, "rw");
        await administrator.SetReadOnlyFolderAsync(library, "Fixed", person, true);
        await Host.SendAsync("on main,shared-with-me");

        try
        {
            string folder = Path.Combine(TestFolder.Drives, "Seafile - Shared with me", "Partly fixed");
            string @fixed = Path.Combine(folder, "Fixed");
            await RefreshUntilAsync(() => Directory.Exists(@fixed), "the shared library is there");
            Equal("more", File.ReadAllText(Path.Combine(@fixed, "deep", "more.txt")), "a file in the read-only folder");
            await RefreshUntilAsync(() => IsRefused(() => File.WriteAllText(Path.Combine(@fixed, "probe.txt"), "probe")), "the folder refuses new files");
            await RefusedAsync(() => File.WriteAllText(Path.Combine(@fixed, "rules.txt"), "changed"), "changing a file in it");
            await RefusedAsync(() => File.WriteAllText(Path.Combine(@fixed, "deep", "more.txt"), "changed"), "changing a file further down");
            await RefusedAsync(() => File.Delete(Path.Combine(@fixed, "rules.txt")), "deleting a file in it");
            await RefusedAsync(() => File.Move(Path.Combine(folder, "Open", "notes.txt"), Path.Combine(@fixed, "notes.txt")), "moving a file into it");

            File.WriteAllText(Path.Combine(folder, "Open", "notes.txt"), "changed");
            await Wait.UntilAsync(async () => await administrator.ReadAsync(library, "Open/notes.txt") == "changed", "the rest of the library can be changed");
            await administrator.UploadAsync(library, "Fixed/rules.txt", "new rules"u8.ToArray());
            await RefreshUntilAsync(() => ReadOrNothing(Path.Combine(@fixed, "rules.txt")) == "new rules", "changes by others arrive in it");

            await administrator.SetReadOnlyFolderAsync(library, "Fixed", person, false);
            await RefreshUntilAsync(() => !IsRefused(() => File.WriteAllText(Path.Combine(@fixed, "allowed.txt"), "allowed")), "the folder takes files again");
            await Wait.UntilAsync(async () => await administrator.ReadAsync(library, "Fixed/allowed.txt") == "allowed", "a new file in it is on the server");
        }
        finally
        {
            await Host.SendAsync("on main");
        }
    }

    private Task LockIsAsync(string library, string path, string expected, string what) =>
        Wait.UntilAsync(async () => await person.GetLockAsync(library, path) == expected, what, 40);

    private static bool IsReadOnly(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly);

    private static bool IsRefused(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>A file's contents, or null while it is just being replaced.</summary>
    private static string? ReadOrNothing(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>A document as Office has it open: with a hidden file beside it, and nobody else may write to either.</summary>
    private sealed class OpenDocument : IDisposable
    {
        private readonly string _owner;
        private readonly FileStream _ownerFile;
        private readonly FileStream _document;

        public OpenDocument(string folder, string name)
        {
            _owner = Path.Combine(folder, "~$" + name);
            _ownerFile = new FileStream(_owner, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            _ownerFile.Write("person"u8);
            _ownerFile.Flush();
            File.SetAttributes(_owner, FileAttributes.Hidden);
            _document = new FileStream(Path.Combine(folder, name), FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        }

        /// <summary>Saves, and keeps the document open.</summary>
        public void Write(string contents)
        {
            _document.SetLength(0);
            _document.Write(System.Text.Encoding.UTF8.GetBytes(contents));
            _document.Flush(true);
        }

        /// <summary>Ends the way a program does that crashes.</summary>
        public void Crash()
        {
            _document.Dispose();
            _ownerFile.Dispose();
        }

        public void Dispose()
        {
            Crash();
            File.Delete(_owner);
        }
    }
}

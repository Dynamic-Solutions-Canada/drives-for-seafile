using Microsoft.VisualBasic.FileIO;
using SeafileSync.Tests;
using static SeafileSync.Tests.Harness;

namespace CloudDrives.Tests;

/// <summary>
/// Changes files in the drives the way people and their programs do, and checks what arrives on the server.
/// </summary>
internal sealed class EditingScenarios(TestServer person, HostControl host) : DriveUse(host)
{
    public (string Name, Func<Task> Body)[] All =>
    [
        ("new, changed, renamed, moved and deleted files reach the server", SendsChanges),
        ("nothing is sent for only looking at files", SendsNothingUnasked),
        ("a program that saves by swapping files keeps the file's place", KeepsSwappedFiles),
        ("a file that a program keeps open is sent as well", SendsOpenFiles),
        ("a file changed on both sides is kept twice", KeepsBothCopies),
        ("deleting very many files waits until someone agrees", HoldsManyDeletions),
        ("the recycle bin takes files and gives them back", UsesTheRecycleBin),
        ("folders nobody opened can be renamed, moved and deleted", HandlesUnseenFolders),
        ("files move between libraries and out of the drive", MovesBetweenLibraries),
        ("a new folder in the main drive becomes a library", MakesALibrary),
        ("what is changed while the app is closed is sent later", SendsAfterARestart),
        ("libraries themselves cannot be deleted or renamed", ProtectsLibraries),
    ];

    private async Task SendsChanges()
    {
        string library = await person.CreateLibraryAsync("Editing");
        await person.UploadAsync(library, "online.txt", "online"u8.ToArray());
        await person.UploadAsync(library, "read.txt", "read"u8.ToArray());
        await person.UploadAsync(library, "rename me.txt", "same"u8.ToArray());
        await person.UploadAsync(library, "move me.txt", "moved"u8.ToArray());
        await person.UploadAsync(library, "delete me.txt", "gone"u8.ToArray());
        await person.UploadAsync(library, "old folder/deep/file.txt", "deep"u8.ToArray());
        await person.UploadAsync(library, "unwanted/file.txt", "unwanted"u8.ToArray());
        string folder = await LibraryAsync("Editing");
        Equal("read", File.ReadAllText(Path.Combine(folder, "read.txt")), "contents before");
        Names(Path.Combine(folder, "old folder", "deep"));

        File.WriteAllText(Path.Combine(folder, "new.txt"), "new");
        File.WriteAllText(Path.Combine(folder, "empty.txt"), string.Empty);
        Directory.CreateDirectory(Path.Combine(folder, "Neu", "tief"));
        File.WriteAllText(Path.Combine(folder, "Neu", "tief", "Grüße.txt"), "hallo");
        File.AppendAllText(Path.Combine(folder, "online.txt"), " and more");
        File.WriteAllText(Path.Combine(folder, "read.txt"), "rewritten");
        File.Move(Path.Combine(folder, "rename me.txt"), Path.Combine(folder, "renamed.txt"));
        File.Move(Path.Combine(folder, "move me.txt"), Path.Combine(folder, "Neu", "move me.txt"));
        File.Delete(Path.Combine(folder, "delete me.txt"));
        Directory.Move(Path.Combine(folder, "old folder"), Path.Combine(folder, "new folder"));
        Directory.Delete(Path.Combine(folder, "unwanted"), true);

        string[] expected = ["Neu", "empty.txt", "new folder", "new.txt", "online.txt", "read.txt", "renamed.txt"];
        await Wait.UntilAsync(async () => expected.SequenceEqual(await person.ListAsync(library, string.Empty)), "the server has the same items");
        Equal("new", await person.ReadAsync(library, "new.txt"), "the new file");
        Equal("hallo", await person.ReadAsync(library, "Neu/tief/Grüße.txt"), "the new file in new folders");
        Equal("moved", await person.ReadAsync(library, "Neu/move me.txt"), "the moved file");
        Equal("deep", await person.ReadAsync(library, "new folder/deep/file.txt"), "the file in the renamed folder");
        Equal("same", await person.ReadAsync(library, "renamed.txt"), "the renamed file");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "online.txt") == "online and more", "the added text is there");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "read.txt") == "rewritten", "the rewritten file is there");
        Equal("Test VM", await person.GetLastDeviceAsync(library), "the computer named in the history");

        await Wait.UntilAsync(() => expected.All(name => IsMarkedSynced(Path.Combine(folder, name))), "Explorer shows everything as synced");
        Check(!IsHere(Path.Combine(folder, "renamed.txt")), "renaming does not download a file");
        Check(IsMarkedSynced(Path.Combine(folder, "Neu", "move me.txt")), "Explorer shows the moved file as synced");
    }

    private async Task SendsNothingUnasked()
    {
        string library = await person.CreateLibraryAsync("Looking");
        await person.UploadAsync(library, "folder/a.txt", "a"u8.ToArray());
        await person.UploadAsync(library, "b.txt", "b"u8.ToArray());
        int before = await person.CountChangesAsync(library);
        string folder = await LibraryAsync("Looking");

        Equal("a", File.ReadAllText(Path.Combine(folder, "folder", "a.txt")), "contents");
        Equal("b", File.ReadAllText(Path.Combine(folder, "b.txt")), "contents");
        File.SetAttributes(Path.Combine(folder, "b.txt"), File.GetAttributes(Path.Combine(folder, "b.txt")) | FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(folder, "folder", "desktop.ini"), "[.ShellClassInfo]");
        File.WriteAllText(Path.Combine(folder, "~$letter.docx"), "who has it open");

        await Task.Delay(TimeSpan.FromSeconds(6));
        Equal(before, await person.CountChangesAsync(library), "changes in the library's history");
        Check(File.Exists(Path.Combine(folder, "~$letter.docx")), "a program's own file stays");
        File.SetAttributes(Path.Combine(folder, "b.txt"), FileAttributes.Normal);
    }

    private async Task KeepsSwappedFiles()
    {
        string library = await person.CreateLibraryAsync("Office");
        await person.UploadAsync(library, "letter.docx", "first"u8.ToArray());
        await person.UploadAsync(library, "sheet.xlsx", "first"u8.ToArray());
        string folder = await LibraryAsync("Office");
        string letter = Path.Combine(folder, "letter.docx");
        string sheet = Path.Combine(folder, "sheet.xlsx");

        // What Word does: write beside it, move the old one away, move the new one in, delete the old one.
        string written = Path.Combine(folder, "~WRD0001.tmp");
        string old = Path.Combine(folder, "~WRL0002.tmp");
        File.WriteAllText(written, "second, by Word");
        File.Move(letter, old);
        File.Move(written, letter);
        File.Delete(old);

        // What many other programs do.
        File.WriteAllText(Path.Combine(folder, "sheet.new"), "second, by another");
        File.Replace(Path.Combine(folder, "sheet.new"), sheet, null);

        await Wait.UntilAsync(async () => await person.ReadAsync(library, "letter.docx") == "second, by Word", "Word's file is on the server");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "sheet.xlsx") == "second, by another", "the other file is on the server");
        await Wait.UntilAsync(async () => (await person.ListAsync(library, string.Empty)).Count == 2, "nothing else is on the server");
        await Wait.UntilAsync(() => IsMarkedSynced(letter) && IsMarkedSynced(sheet), "Explorer shows both as synced");

        // The next change on the server still finds the file.
        await person.UploadAsync(library, "letter.docx", "third, from elsewhere"u8.ToArray());
        await RefreshUntilAsync(() => File.ReadAllText(letter) == "third, from elsewhere", "the next change arrives");
        Same(["letter.docx", "sheet.xlsx"], Names(folder), "the folder's contents");
    }

    private async Task SendsOpenFiles()
    {
        string library = await person.CreateLibraryAsync("Open");
        await person.UploadAsync(library, "open.txt", "before"u8.ToArray());
        string path = Path.Combine(await LibraryAsync("Open"), "open.txt");

        await using (FileStream open = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            open.SetLength(0);
            open.Write("saved, still open"u8);
            open.Flush(flushToDisk: true);
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "open.txt") == "saved, still open", "the open file is on the server", 50);

            open.Write(", then closed"u8);
        }

        await Wait.UntilAsync(async () => await person.ReadAsync(library, "open.txt") == "saved, still open, then closed", "the closed file is on the server");
        await Wait.UntilAsync(() => IsMarkedSynced(path), "Explorer shows it as synced");
        Equal(1, (await person.ListAsync(library, string.Empty)).Count, "files on the server");
    }

    private async Task KeepsBothCopies()
    {
        string library = await person.CreateLibraryAsync("Both");
        await person.UploadAsync(library, "both.txt", "before"u8.ToArray());
        string folder = await LibraryAsync("Both");
        string path = Path.Combine(folder, "both.txt");
        Equal("before", File.ReadAllText(path), "contents before");

        await Host.SendAsync("cut");

        try
        {
            File.WriteAllText(path, "changed here");
            await person.UploadAsync(library, "both.txt", "changed there"u8.ToArray());
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
        finally
        {
            await Host.SendAsync("restore");
        }

        await RefreshUntilAsync(() => Names(folder).Length == 2, "both copies are here");
        Same(["changed here", "changed there"], Names(folder).Select(name => File.ReadAllText(Path.Combine(folder, name))).Order(StringComparer.Ordinal), "what they hold");
        await Wait.UntilAsync(async () => (await person.ListAsync(library, string.Empty)).Count == 2, "both copies are on the server");
        Check((await person.ListAsync(library, string.Empty)).Any(name => name.Contains("SFConflict", StringComparison.Ordinal)), "one is named as the second copy");
    }

    private async Task HoldsManyDeletions()
    {
        const int count = 520;
        string library = await person.CreateLibraryAsync("Many deletions");
        await person.UploadManyAsync(library, "all", [.. Enumerable.Range(0, count).Select(i => $"file {i:0000}.txt")]);
        string folder = await LibraryAsync("Many deletions");
        string all = Path.Combine(folder, "all");
        Equal(count, Names(all).Length, "files before");
        Directory.Delete(all, true);

        const string held = "held=True";
        await Wait.UntilAsync(async () => (await Host.SendAsync("library Many deletions")).Contains(held, StringComparison.Ordinal), "the deletion is held");
        Equal(count, (await person.ListAsync(library, "all")).Count, "files on the server while it is held");

        await Host.SendAsync("undo " + library);
        await RefreshUntilAsync(() => Directory.Exists(all) && Names(all).Length == count, "the files are back");
        Equal("fine", await Host.SendAsync("library Many deletions"), "what is said about it afterwards");

        Directory.Delete(all, true);
        await Wait.UntilAsync(async () => (await Host.SendAsync("library Many deletions")).Contains(held, StringComparison.Ordinal), "it is held again");
        await Host.SendAsync("allow " + library);
        await Wait.UntilAsync(async () => (await person.ListAsync(library, string.Empty)).Count == 0, "the files are gone from the server");
        await Wait.UntilAsync(async () => await Host.SendAsync("library Many deletions") == "fine", "nothing is said about it any more");
    }

    private async Task UsesTheRecycleBin()
    {
        string library = await person.CreateLibraryAsync("Recycling");
        await person.UploadAsync(library, "read.txt", "read"u8.ToArray());
        await person.UploadAsync(library, "online.txt", "online"u8.ToArray());
        await person.UploadAsync(library, "folder/inside.txt", "inside"u8.ToArray());
        string folder = await LibraryAsync("Recycling");
        Equal("read", File.ReadAllText(Path.Combine(folder, "read.txt")), "contents");

        string[] before = RecycledFiles();
        FileSystem.DeleteFile(Path.Combine(folder, "read.txt"), UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        FileSystem.DeleteFile(Path.Combine(folder, "online.txt"), UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        FileSystem.DeleteDirectory(Path.Combine(folder, "folder"), UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        Same([], Names(folder), "the folder after deleting");
        await Wait.UntilAsync(async () => (await person.ListAsync(library, string.Empty)).Count == 0, "they are gone from the server");

        // Explorer warns that what is only online does not go to the bin, so only the first file is there. It is put
        // back by hand, since only Explorer itself has a command for it.
        string[] recycled = [.. RecycledFiles().Except(before)];
        Same(["read"], recycled.Select(File.ReadAllText), "what the recycle bin holds");
        File.Move(recycled.Single(), Path.Combine(folder, "read.txt"));
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "read.txt") == "read", "the file is back on the server");
    }

    private async Task HandlesUnseenFolders()
    {
        string library = await person.CreateLibraryAsync("Unseen");
        await person.UploadAsync(library, "rename/deep/a.txt", "a"u8.ToArray());
        await person.UploadAsync(library, "move/deep/b.txt", "b"u8.ToArray());
        await person.UploadAsync(library, "delete/deep/c.txt", "c"u8.ToArray());
        await person.UploadAsync(library, "target/d.txt", "d"u8.ToArray());
        await person.UploadAsync(library, "second/e.txt", "e"u8.ToArray());
        await person.UploadAsync(library, "online.txt", "online"u8.ToArray());
        string folder = await LibraryAsync("Unseen");

        Directory.Move(Path.Combine(folder, "rename"), Path.Combine(folder, "renamed"));
        Directory.Move(Path.Combine(folder, "move"), Path.Combine(folder, "target", "moved"));
        File.Move(Path.Combine(folder, "online.txt"), Path.Combine(folder, "second", "online.txt"));

        // Windows takes a folder for empty that nobody opened, so this works. The server must not follow.
        string delete = Path.Combine(folder, "delete");
        Directory.Delete(delete, false);
        await Wait.UntilAsync(() => Directory.Exists(delete), "the folder is shown again");
        Equal("c", File.ReadAllText(Path.Combine(delete, "deep", "c.txt")), "what is in it");
        Directory.Delete(delete, true);

        await Wait.UntilAsync(async () => (await person.ListAsync(library, string.Empty)).SequenceEqual(["renamed", "second", "target"]), "the server has the same folders");
        Equal("a", await person.ReadAsync(library, "renamed/deep/a.txt"), "the file in the renamed folder");
        Equal("b", await person.ReadAsync(library, "target/moved/deep/b.txt"), "the file in the moved folder");
        Equal("online", await person.ReadAsync(library, "second/online.txt"), "the moved file");
        Equal("b", File.ReadAllText(Path.Combine(folder, "target", "moved", "deep", "b.txt")), "the same file here");
    }

    private async Task MovesBetweenLibraries()
    {
        string from = await person.CreateLibraryAsync("From");
        string to = await person.CreateLibraryAsync("To");
        await person.UploadAsync(from, "one.txt", "one"u8.ToArray());
        await person.UploadAsync(from, "folder/deep/two.txt", "two"u8.ToArray());
        await person.UploadAsync(from, "out/deep/three.txt", "three"u8.ToArray());
        string source = await LibraryAsync("From");
        string target = await LibraryAsync("To");
        string outside = Path.Combine(TestFolder.Root, "moved out");

        if (Directory.Exists(outside))
        {
            Directory.Delete(outside, true);
        }

        File.Move(Path.Combine(source, "one.txt"), Path.Combine(target, "one.txt"));
        Directory.Move(Path.Combine(source, "folder"), Path.Combine(target, "folder"));
        Directory.Move(Path.Combine(source, "out"), outside);

        Equal("three", File.ReadAllText(Path.Combine(outside, "deep", "three.txt")), "the file that was moved out");
        await Wait.UntilAsync(async () => await person.ReadAsync(to, "one.txt") == "one", "the file is in the other library");
        await Wait.UntilAsync(async () => await person.ReadAsync(to, "folder/deep/two.txt") == "two", "the folder is in the other library");
        await Wait.UntilAsync(async () => (await person.ListAsync(from, string.Empty)).Count == 0, "the first library is empty");
        await Wait.UntilAsync(() => IsMarkedSynced(Path.Combine(target, "folder", "deep", "two.txt")), "Explorer shows the moved file as synced");
        Equal("two", File.ReadAllText(Path.Combine(target, "folder", "deep", "two.txt")), "the moved file here");
    }

    private async Task MakesALibrary()
    {
        string folder = Path.Combine(Main, "Made here");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "first.txt"), "first");
        await RefusedAsync(() => File.WriteAllText(Path.Combine(Main, "loose.txt"), "x"), "a file at the top of the drive");

        string? library = null;
        await Wait.UntilAsync(async () => (library = await person.FindLibraryAsync("Made here")) is not null, "the server has a library of that name", 55);
        await Wait.UntilAsync(async () => await person.ReadAsync(library!, "first.txt") == "first", "the file is in it");
        await person.UploadAsync(library!, "second.txt", "second"u8.ToArray());
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "second.txt")), "a file from the server shows in it");
    }

    private async Task SendsAfterARestart()
    {
        string library = await person.CreateLibraryAsync("Closed");
        await person.UploadAsync(library, "edited.txt", "before"u8.ToArray());
        await person.UploadAsync(library, "deleted.txt", "deleted"u8.ToArray());
        await person.UploadAsync(library, "unseen/file.txt", "unseen"u8.ToArray());
        string folder = await LibraryAsync("Closed");
        Equal("before", File.ReadAllText(Path.Combine(folder, "edited.txt")), "contents before");
        Equal("deleted", File.ReadAllText(Path.Combine(folder, "deleted.txt")), "contents before");

        await Host.StopAsync();
        File.WriteAllText(Path.Combine(folder, "edited.txt"), "edited meanwhile");
        File.WriteAllText(Path.Combine(folder, "new.txt"), "new");
        File.Delete(Path.Combine(folder, "deleted.txt"));
        await Host.StartAsync();

        await Wait.UntilAsync(async () => (await person.ListAsync(library, string.Empty)).SequenceEqual(["edited.txt", "new.txt", "unseen"]), "the server has the same items");
        Equal("edited meanwhile", await person.ReadAsync(library, "edited.txt"), "the edited file");
        Equal("unseen", File.ReadAllText(Path.Combine(folder, "unseen", "file.txt")), "a folder nobody had opened");
    }

    private async Task ProtectsLibraries()
    {
        string library = await person.CreateLibraryAsync("Stays");
        await person.UploadAsync(library, "file.txt", "file"u8.ToArray());
        string folder = await LibraryAsync("Stays");
        await RefusedAsync(() => Directory.Move(folder, folder + " 2"), "renaming a library");
        await RefusedAsync(() => Directory.Move(folder, Path.Combine(TestFolder.Root, "Stays")), "moving a library out");
        await RefusedAsync(() => Directory.Delete(folder, false), "deleting a library");
        Equal("file", File.ReadAllText(Path.Combine(folder, "file.txt")), "its contents");
        Check((await person.ListLibrariesAsync()).Contains(library), "the library is still on the server");
    }

    /// <summary>Every file in this person's recycle bin, without the notes Windows keeps on where each came from.</summary>
    private static string[] RecycledFiles()
    {
        string own = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        EnumerationOptions everything = new() { RecurseSubdirectories = true, AttributesToSkip = 0 };
        return [.. Directory.EnumerateFiles($@"C:\$Recycle.Bin\{own}", "*.txt", everything).Where(path => !Path.GetFileName(path).StartsWith("$I", StringComparison.Ordinal))];
    }
}

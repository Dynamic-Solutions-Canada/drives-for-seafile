using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using SeafileSync.Tests;
using SeafileSync.Web;
using static SeafileSync.Tests.Harness;

namespace CloudDrives.Tests;

/// <summary>
/// Goes through the ways in which files could be lost or damaged: programs and Windows doing unusual things, the app being
/// ended in the middle of something, and a server in trouble. docs/data-safety.md lists them.
/// </summary>
internal sealed class SafetyScenarios(TestServer administrator, TestServer person, HostControl host) : DriveUse(host)
{
    /// <summary>How long a folder at the top of the drive has to keep its name before it becomes a library.</summary>
    private static readonly TimeSpan FolderNameSettles = TimeSpan.FromSeconds(30);

    public (string Name, Func<Task> Body)[] All =>
    [
        ("files that could not be sent stay when their drive is turned off", KeepsUnsentFiles),
        ("files that could not be sent stay when their library is no longer shared", KeepsUnsentFilesOfWithdrawnLibrary),
        ("files that could not be sent stay when their whole drive is lost", KeepsUnsentFilesOfLeftDepartment),
        ("a library that only the website may open is left alone", LeavesWebsiteOnlyLibraries),
        ("a new library that the server refuses to make keeps its files", KeepsRefusedLibrary),
        ("a file moved to another library stays on the server until it is there", KeepsUntilMoved),
        ("a folder moved to the top becomes a library with everything in it", MakesALibraryOfAMovedFolder),
        ("moving folders while the app is ended loses nothing", SurvivesEndingWhileMoving),
        ("ending the app at any moment loses nothing", SurvivesEndingAnytime),
        ("a new version of a file that is only partly here is not mixed with the old", ReplacesHalfHereFiles),
        ("changes that hide themselves are sent", FindsHiddenChanges),
        ("freeing up space never drops what was not sent", KeepsUnsentContents),
        ("another date is sent without downloading the file", SendsDates),
        ("capital letters in names can be changed", ChangesCapitals),
        ("links to other places are never followed", LeavesLinksAlone),
        ("awkward files arrive as they are", SendsAwkwardFiles),
        ("thousands of new files all arrive", SendsThousands),
        ("a file of more than 4 GB arrives and opens again", SendsVeryLargeFile),
        ("a server in trouble takes nothing away here", SurvivesServerTrouble),
        ("a server that lost all libraries takes nothing away here", SurvivesALostServer),
        ("a library folder that vanished while the app was closed comes back", RestoresALostFolder),
        ("a drive that something else took away comes back", RestoresALostDrive),
        ("a folder in the drive that cannot be opened holds nothing else up", IgnoresLockedFolders),
        ("a full disk loses and damages nothing", SurvivesAFullDisk),
        ("a folder left by an earlier installation is never taken over", RefusesFolderInTheWay),
        ("taking all drives away keeps downloaded files when asked to", TakesDrivesAway),
        ("taking all drives away puts downloaded files into the recycle bin", RecyclesDrives),
        ("a folder that changed is told from one that did not", TellsChangedFolders),
        ("the drives are not put where they cannot work", ChecksPlaces),
    ];

    private async Task RefusesFolderInTheWay()
    {
        TestDepartment department = await AddDepartmentAsync(administrator, person, "In the way");
        (string library, string drive) = (department.Library, department.Drive);
        await person.UploadAsync(library, "file.txt", "server"u8.ToArray());
        Directory.CreateDirectory(Path.Combine(drive, "In the way"));
        File.WriteAllText(Path.Combine(drive, "In the way", "file.txt"), "from before");

        await Host.SendAsync($"on main,{department.Key}");
        await RefreshUntilAsync(async () => await Host.SendAsync($"obstacle {department.Key}") == drive, "the app says which folder is in the way");
        await Task.Delay(WouldHaveArrived);
        Same(["Seafile"], RegisteredLabels(), "the drives");
        Same(["In the way/", "In the way/file.txt = from before"], ReadAll(drive), "the old folder");
        Same(["file.txt = server"], await person.ReadAllAsync(library), "the server");

        // Moved away, the drive appears.
        Directory.Move(drive, drive + " before");
        await RefreshUntilAsync(() => File.Exists(Path.Combine(drive, "In the way", "file.txt")), "the drive is shown");
        Equal(string.Empty, await Host.SendAsync($"obstacle {department.Key}"), "what is in the way now");
        Equal("server", File.ReadAllText(Path.Combine(drive, "In the way", "file.txt")), "the file in the drive");
        await Host.SendAsync("on main");
        await RefreshUntilAsync(() => !Directory.Exists(drive), "the drive is gone");
        Directory.Delete(drive + " before", true);
    }

    private async Task TakesDrivesAway()
    {
        string library = await person.CreateLibraryAsync("Taken away");
        await person.UploadAsync(library, "here.txt", "here"u8.ToArray());
        await person.UploadAsync(library, "online.txt", "online"u8.ToArray());
        await person.UploadAsync(library, "folder/deep/here.txt", "deep"u8.ToArray());
        await person.UploadAsync(library, "unopened/online.txt", "unopened"u8.ToArray());
        string folder = await LibraryAsync("Taken away");
        await RefreshUntilAsync(() => Names(folder).Length == 4, "everything is there");
        Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "contents");
        Equal("deep", File.ReadAllText(Path.Combine(folder, "folder", "deep", "here.txt")), "contents below");
        IReadOnlyList<string> before = await person.ReadAllAsync(library);

        // Kept: what was downloaded and what could not be sent, both as ordinary files.
        await Host.AnswerAsync("500", "PUT /seafhttp/");
        File.WriteAllText(Path.Combine(folder, "unsent.txt"), "unsent");
        await Host.LeaveAsync(DownloadedFiles.Keep);
        Same([], RegisteredLabels(), "drives");
        Same(["folder/", "folder/deep/", "folder/deep/here.txt = deep", "here.txt = here", "unsent.txt = unsent"], ReadAll(folder), "what stayed");
        File.WriteAllText(Path.Combine(folder, "here.txt"), "changed later");
        File.WriteAllText(Path.Combine(Main, "loose.txt"), "an ordinary folder");
        Same(before, await person.ReadAllAsync(library), "the server");

        // As after a new installation: nothing is remembered, and the folder is in the way.
        foreach (string file in Directory.GetFiles(TestFolder.Root, "state.db*"))
        {
            File.Delete(file);
        }

        await Host.StartAsync();
        await RefreshUntilAsync(async () => await Host.SendAsync("obstacle main") == Main, "the app says that the folder is in the way");
        Equal("changed later", File.ReadAllText(Path.Combine(folder, "here.txt")), "the file that stayed");
        Directory.Delete(Main, true);
        await RefreshUntilAsync(() => Directory.Exists(folder) && Names(folder).Length == 4, "the drive is shown again");
        Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "contents again");

        // Not kept: nothing stays.
        await Host.LeaveAsync(DownloadedFiles.Delete);
        Same([], RegisteredLabels(), "drives");
        Check(!Directory.Exists(Main), "the drive's folder is gone");
        Same(before, await person.ReadAllAsync(library), "the server again");
        await Host.StartAsync();
        await RefreshUntilAsync(() => Directory.Exists(folder), "the drive is back");
    }

    private async Task RecyclesDrives()
    {
        string whole = await person.CreateLibraryAsync("Recycled whole");
        await person.UploadAsync(whole, "whole here.txt", "whole"u8.ToArray());
        await person.UploadAsync(whole, "in/deep/whole deep.txt", "deep"u8.ToArray());
        await person.UploadAsync(whole, "online.txt", "online"u8.ToArray());
        string mixed = await person.CreateLibraryAsync("Recycled in part");
        await person.UploadAsync(mixed, "beside/mixed here.txt", "mixed"u8.ToArray());
        await person.UploadAsync(mixed, "clean/mixed deep.txt", "clean"u8.ToArray());
        string shut = await person.CreateLibraryAsync("Recycled, not readable");
        await person.UploadAsync(shut, "closed/shut here.txt", "shut"u8.ToArray());
        string wholeFolder = await LibraryAsync("Recycled whole");
        string mixedFolder = await LibraryAsync("Recycled in part");
        string shutFolder = await LibraryAsync("Recycled, not readable");
        await RefreshUntilAsync(() => Names(wholeFolder).Length == 3 && Names(mixedFolder).Length == 2 && Names(shutFolder).Length == 1, "everything is there");

        foreach (string file in new[] { @"whole here.txt", @"in\deep\whole deep.txt" })
        {
            File.ReadAllText(Path.Combine(wholeFolder, file));
        }

        foreach (string file in new[] { @"beside\mixed here.txt", @"clean\mixed deep.txt" })
        {
            File.ReadAllText(Path.Combine(mixedFolder, file));
        }

        IReadOnlyList<string> before = [.. await person.ReadAllAsync(whole), .. await person.ReadAllAsync(mixed)];
        string[] recycledBefore = RecycledFiles();
        await Host.AnswerAsync("500", "PUT /seafhttp/");
        File.WriteAllText(Path.Combine(mixedFolder, "beside", "unsent.txt"), "unsent");
        Equal("shut", File.ReadAllText(Path.Combine(shutFolder, "closed", "shut here.txt")), "contents before");
        FileSystemAccessRule noLooking = new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        DirectoryInfo closed = new(Path.Combine(shutFolder, "closed"));
        DirectorySecurity rights = closed.GetAccessControl();
        rights.AddAccessRule(noLooking);
        closed.SetAccessControl(rights);
        await Host.LeaveAsync(DownloadedFiles.Recycle);

        // One library that cannot be looked through stays as it is, and does not keep the others.
        rights = closed.GetAccessControl();
        rights.RemoveAccessRuleSpecific(noLooking);
        closed.SetAccessControl(rights);
        Same(["closed/", "closed/shut here.txt = shut"], ReadAll(shutFolder), "the library that nobody could look through");

        // What never reached the server stays in its place, and is not in the bin.
        Same([], RegisteredLabels(), "drives");
        Check(!Directory.Exists(wholeFolder), "the library with nothing unsent is gone");
        Same(["beside/", "beside/unsent.txt = unsent"], ReadAll(mixedFolder), "what stayed");
        string[] recycled = [.. RecycledFiles().Except(recycledBefore)];
        Same(["clean", "deep", "mixed", "whole"], recycled.Select(File.ReadAllText).Order(StringComparer.Ordinal), "what the recycle bin holds");
        Equal(TopInBin(recycled.Single(path => path.EndsWith("whole here.txt", StringComparison.Ordinal))), TopInBin(recycled.Single(path => path.EndsWith("whole deep.txt", StringComparison.Ordinal))), "the item that holds both files of the whole library");
        Same(before, [.. await person.ReadAllAsync(whole), .. await person.ReadAllAsync(mixed)], "the server");

        // The drive takes its folder back and sends what stayed.
        await Host.StartAsync();
        await Wait.UntilAsync(async () => await person.ReadAsync(mixed, "beside/unsent.txt") == "unsent", "what stayed reaches the server");
        await RefreshUntilAsync(() => Directory.Exists(wholeFolder) && Names(wholeFolder).Length == 3, "the library is back");
    }

    /// <summary>What decides, at the last moment, whether something may still go to the recycle bin.</summary>
    private static Task TellsChangedFolders()
    {
        string folder = Directory.CreateTempSubdirectory("contents").FullName;
        string inside = Path.Combine(folder, "in", "deep");
        string file = Path.Combine(inside, "file.txt");

        try
        {
            Directory.CreateDirectory(inside);
            File.WriteAllText(file, "one");
            DateTime date = File.GetLastWriteTimeUtc(file);
            FolderContents before = FolderContents.Of(folder);

            bool IsSame() => FolderContents.Of(folder).IsSameAs(before) && FolderContents.Of(file).IsSameAs(before.Below(file));

            Check(IsSame(), "nothing changed");
            File.WriteAllText(file, "longer");
            File.SetLastWriteTimeUtc(file, date);
            Check(!IsSame(), "another size is noticed");
            File.WriteAllText(file, "two");
            File.SetLastWriteTimeUtc(file, date.AddSeconds(2));
            Check(!IsSame(), "another date is noticed");
            File.WriteAllText(file, "one");
            File.SetLastWriteTimeUtc(file, date);
            Check(IsSame(), "it is as before again");
            Directory.CreateDirectory(Path.Combine(folder, "in", "new"));
            Check(!IsSame(), "a new folder is noticed");
            Directory.Delete(Path.Combine(folder, "in", "new"));
            File.WriteAllText(Path.Combine(folder, "new.txt"), "new");
            Check(!FolderContents.Of(folder).IsSameAs(before), "a new file is noticed");
            Check(FolderContents.Of(inside).IsSameAs(before.Below(inside)), "a folder beside it is as before");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        return Task.CompletedTask;
    }

    /// <summary>The item in the recycle bin that a file belongs to: itself, or the folder that was deleted with it.</summary>
    private static string TopInBin(string path) => path.Split('\\')[3];

    private Task ChecksPlaces()
    {
        Equal(PlaceProblem.None, DrivePlace.FindProblem(TestFolder.Drives, []), "an ordinary folder");
        Equal(PlaceProblem.Missing, DrivePlace.FindProblem(Path.Combine(TestFolder.Drives, "not there"), []), "a missing folder");
        Equal(PlaceProblem.NotFixed, DrivePlace.FindProblem(@"\\localhost\C$\Users", []), "a network folder");
        Equal(PlaceProblem.InOtherCloud, DrivePlace.FindProblem(Main, []), "a folder in a drive");
        Equal(PlaceProblem.InSyncedFolder, DrivePlace.FindProblem(TestFolder.Drives, [Path.GetDirectoryName(TestFolder.Drives)!]), "a folder in a synced one");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Fills the disk, which only a throwaway Windows is good for. The app can then neither download anything nor remember
    /// what it did, and nothing may end up cut short.
    /// </summary>
    private async Task SurvivesAFullDisk()
    {
        const int large = 6_000_000;
        string library = await person.CreateLibraryAsync("Full disk");
        await person.UploadAsync(library, "online.txt", Encoding.ASCII.GetBytes(new string('o', large)));
        await person.UploadAsync(library, "here.txt", "before"u8.ToArray());
        await person.UploadAsync(library, "mine.txt", "before"u8.ToArray());
        string folder = await LibraryAsync("Full disk");
        await SettleAsync(person, library, folder);
        string[] late = [.. Enumerable.Range(1, 5).Select(i => $"late{i}.txt")];

        foreach (string name in late)
        {
            await person.UploadAsync(library, name, Encoding.ASCII.GetBytes(new string('l', large)));
        }

        await RefreshUntilAsync(() => late.All(name => File.Exists(Path.Combine(folder, name))), "the files to download are shown");

        // Too large for the few hundred MB that Windows keeps back from other programs and lets downloads have.
        byte[] contents = new byte[700_000_000];
        new Random(5).NextBytes(contents);
        string hugeLibrary = await person.CreateLibraryAsync("Fuller disk");
        await person.UploadAsync(hugeLibrary, "huge.bin", contents);
        string huge = Path.Combine(await LibraryAsync("Fuller disk"), "huge.bin");
        await RefreshUntilAsync(() => File.Exists(huge), "the huge file is shown");
        byte[] hash = SHA256.HashData(contents);

        string filler = Path.Combine(TestFolder.Root, "filler.bin");

        try
        {
            FillDisk(filler);

            // Both sides change while nothing fits any more.
            await person.UploadAsync(library, "here.txt", Encoding.ASCII.GetBytes(new string('h', large)));
            await person.UploadManyAsync(library, "Many", [.. Enumerable.Range(1, 50).Select(i => $"{i}.txt")]);
            bool isSaved = TryWrite(Path.Combine(folder, "mine.txt"), "mine");

            foreach (string name in late)
            {
                CheckWholeOrRefused(Path.Combine(folder, name), large);
            }

            await RefusedAsync(() => HashOf(huge), "downloading what does not fit");
            Equal("True", await Host.SendAsync("short"), "whether the app says that the disk is full");

            for (int i = 0; i < 8; i++)
            {
                await Host.SendAsync("refresh");
                await Task.Delay(1000);
            }

            Console.WriteLine($"  the disk had {new DriveInfo(filler).AvailableFreeSpace / 1024} KB left, and a small file {(isSaved ? "could" : "could not")} be saved");
            File.Delete(filler);

            // What a program was told is saved has to arrive. Everything else is as the server has it.
            IReadOnlyList<string> all = await SettleAsync(person, library, folder);
            Check(late.All(name => all.Contains($"{name} = {new string('l', large)}")), "what was downloaded late is whole");
            Check(all.Contains("here.txt = " + new string('h', large)), "the new version is here whole");
            Check(!all.Any(item => item.Contains("SFConflict", StringComparison.Ordinal)), "no second copy of what only changed on the server");
            Check(!isSaved || all.Contains("mine.txt = mine"), "what was saved here is there");
            await DownloadsAgainAsync(huge, hash, filler);
            Equal(50, all.Count(item => item.StartsWith("Many/", StringComparison.Ordinal) && !item.EndsWith('/')), "the new files");
        }
        finally
        {
            File.Delete(filler);
        }
    }

    private async Task KeepsUnsentFiles()
    {
        TestDepartment department = await AddDepartmentAsync(administrator, person, "Unsent");
        (string library, string drive, string folder) = (department.Library, department.Drive, department.Folder);
        await person.UploadAsync(library, "old.txt", "old"u8.ToArray());
        await person.UploadAsync(library, "edited.txt", "before"u8.ToArray());
        await person.UploadAsync(library, "folder/online.txt", "online"u8.ToArray());
        await Host.SendAsync($"on main,{department.Key}");
        await Wait.UntilAsync(() => Directory.Exists(folder), "the library is there");
        Equal("old", File.ReadAllText(Path.Combine(folder, "old.txt")), "contents before");
        Equal("before", File.ReadAllText(Path.Combine(folder, "edited.txt")), "contents before");
        Names(Path.Combine(folder, "folder"));

        try
        {
            await Host.AnswerAsync("500", "PUT /seafhttp/");
            File.WriteAllText(Path.Combine(folder, "edited.txt"), "edited");
            File.WriteAllText(Path.Combine(folder, "folder", "new.txt"), "new");
            await Task.Delay(TimeSpan.FromSeconds(3));
            await Host.SendAsync("on main");
            await Wait.UntilAsync(() => RegisteredLabels().Length == 1, "the drive is turned off", 70);
            await Wait.UntilAsync(() => Names(folder).Length == 2, "the rest is gone");
            Same(["edited.txt = edited", "folder/", "folder/new.txt = new"], ReadAll(folder), "what is left here");
            await Wait.UntilAsync(async () => await Host.SendAsync($"left {department.Key}") == drive, "the app says where they are");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
        }

        Same(["edited.txt = before", "folder/", "folder/online.txt = online", "old.txt = old"], await person.ReadAllAsync(library), "the server");

        // Turned on again, the drive has the same folder and sends them. What was edited here meanwhile counts as a second
        // version, because it is not known any more which one it was made from.
        await Host.SendAsync($"on main,{department.Key}");
        await RefreshUntilAsync(async () => (await person.ReadAllAsync(library)).Count == 6, "what was left is on the server");
        IReadOnlyList<string> all = await person.ReadAllAsync(library);
        Check(all.Contains("edited.txt = before") && all.Contains("folder/new.txt = new") && all.Any(item => item.Contains("SFConflict", StringComparison.Ordinal) && item.EndsWith(" = edited", StringComparison.Ordinal)), $"both versions and the new file: {string.Join(", ", all)}");
        Check(!Directory.Exists(drive + " (2)"), "the drive has its old folder");
        Equal(string.Empty, await Host.SendAsync($"left {department.Key}"), "what the app says is left");
        await Host.SendAsync("on main");
        await RefreshUntilAsync(() => !Directory.Exists(drive), "nothing is left once everything was sent");
    }

    /// <summary>
    /// A library with a folder that is hidden from someone can be opened on the website only. It is left out without
    /// holding up the others, and comes once that ends.
    /// </summary>
    /// <summary>Reads a file. Windows may refuse that, but must not hand out one that is cut short or has other contents.</summary>
    private static void CheckWholeOrRefused(string path, int length)
    {
        try
        {
            Check(File.ReadAllText(path) == new string('l', length), "a file that opens on a full disk is whole");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Refused, which is fine: a program can tell that from an empty file.
        }
    }

    /// <summary>Checks that a file which was refused for lack of space opens again, and says how long that took.</summary>
    private static async Task DownloadsAgainAsync(string path, byte[] hash, string onDisk)
    {
        Stopwatch waited = Stopwatch.StartNew();
        string last = "at once";

        await Wait.UntilAsync(
            () =>
            {
                try
                {
                    Check(HashOf(path).AsSpan().SequenceEqual(hash), "the huge file is whole");
                    return true;
                }
                catch (IOException e)
                {
                    last = $"after {waited.Elapsed.TotalSeconds:0} s of 0x{e.HResult:X8} with {new DriveInfo(onDisk).AvailableFreeSpace >> 20} MB free";
                    return false;
                }
            },
            "the huge file downloads now that there is space",
            110);
        Console.WriteLine($"  the huge file downloaded {last}");
    }

    private static bool CanOpen(string path)
    {
        try
        {
            File.OpenRead(path).Dispose();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static byte[] HashOf(string path)
    {
        using FileStream file = File.OpenRead(path);
        return SHA256.HashData(file);
    }

    /// <summary>Makes a file so large that 1 MB is left. Windows sets the space aside without writing to it, so this takes no time.</summary>
    private static void FillDisk(string filler)
    {
        using FileStream file = File.Open(filler, FileMode.OpenOrCreate);

        for (long free = new DriveInfo(filler).AvailableFreeSpace; free > 2_000_000; free = new DriveInfo(filler).AvailableFreeSpace)
        {
            file.SetLength(file.Length + free - 1_000_000);
        }
    }

    private async Task KeepsUnsentFilesOfWithdrawnLibrary()
    {
        // Without another library it would look as if the server had lost them all.
        await person.CreateLibraryAsync("Not withdrawn");
        await LibraryAsync("Not withdrawn");

        // The folder goes with its last library, so nothing else may be shared with this person yet.
        foreach (string shared in await person.ListSharedLibrariesAsync())
        {
            await administrator.EndShareAsync(shared, person);
        }

        await RefreshUntilAsync(() => !Directory.Exists(Shared), "nothing is shared");
        const string name = "Withdrawn";
        string sharer = await SharedByAsync(administrator);
        string library = await administrator.CreateLibraryAsync(name);
        await administrator.ShareAsync(library, person, "rw");
        await KeepsUnsentFilesAsync(
            administrator,
            library,
            Path.Combine(sharer, name),
            withdraw: async () =>
            {
                await administrator.EndShareAsync(library, person);
                await RefreshUntilAsync(async () => (await Host.SendAsync("library " + name)).Contains("trouble=LeftBehind", StringComparison.Ordinal), "the app says that something is left");
                await SeparatesFromNamesakeAsync(sharer, name);
                Same(["deep/", "deep/online.txt = online", "edited.txt = before", "same.txt = same"], await administrator.ReadAllAsync(library), "the server");
            },
            giveBack: () => administrator.ShareAsync(library, person, "rw"));
        await administrator.EndShareAsync(library, person);
        await RefreshUntilAsync(() => !Directory.Exists(Shared), "nothing is left once everything was sent");
    }

    /// <summary>The same with a whole drive, which goes when the person leaves the department it is for.</summary>
    private async Task KeepsUnsentFilesOfLeftDepartment()
    {
        await person.CreateLibraryAsync("Not left");
        await LibraryAsync("Not left");
        TestDepartment department = await AddDepartmentAsync(administrator, person, "Left");
        await Host.SendAsync($"on main,{department.Key}");
        await KeepsUnsentFilesAsync(
            person,
            department.Library,
            department.Folder,
            withdraw: async () =>
            {
                await administrator.LeaveDepartmentAsync(department.Id, person);
                await RefreshUntilAsync(async () => await Host.SendAsync("left-over") == department.Drive, "the app says where something is left");
                Same(["Seafile"], RegisteredLabels(), "the drives");
            },
            giveBack: () => administrator.JoinDepartmentAsync(department.Id, person));
        await Host.SendAsync("on main");
        await RefreshUntilAsync(() => !Directory.Exists(department.Drive), "the drive is gone");
    }

    /// <summary>Has a library withdrawn while something in it could not be sent, and then given back.</summary>
    /// <param name="owner">Who puts files into it on the server.</param>
    /// <param name="library">The library, which is empty.</param>
    /// <param name="folder">Where it is here.</param>
    /// <param name="withdraw">Takes it from the person, and waits until the app shows that.</param>
    /// <param name="giveBack">Lets the person have it again.</param>
    private async Task KeepsUnsentFilesAsync(TestServer owner, string library, string folder, Func<Task> withdraw, Func<Task> giveBack)
    {
        await owner.UploadAsync(library, "same.txt", "same"u8.ToArray());
        await owner.UploadAsync(library, "edited.txt", "before"u8.ToArray());
        await owner.UploadAsync(library, "deep/online.txt", "online"u8.ToArray());
        await RefreshUntilAsync(() => Directory.Exists(Path.Combine(folder, "deep")), "the library is there");
        Equal("same", File.ReadAllText(Path.Combine(folder, "same.txt")), "contents before");
        Equal("before", File.ReadAllText(Path.Combine(folder, "edited.txt")), "contents before");
        Names(Path.Combine(folder, "deep"));

        try
        {
            await Host.AnswerAsync("500", "PUT /seafhttp/");
            File.WriteAllText(Path.Combine(folder, "edited.txt"), "edited");
            File.WriteAllText(Path.Combine(folder, "deep", "new.txt"), "new");
            await Task.Delay(TimeSpan.FromSeconds(3));
            await withdraw();
            Same(["deep/", "deep/new.txt = new", "edited.txt = edited"], ReadAll(folder), "what is left here");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
        }

        // Given back, it has the same folder and sends them.
        await giveBack();
        await RefreshUntilAsync(async () => (await TryReadAllAsync(owner, library)).Count == 6, "what was left is on the server");
        IReadOnlyList<string> all = await owner.ReadAllAsync(library);
        Check(all.Contains("edited.txt = before") && all.Contains("deep/new.txt = new"), $"what was there and the new file: {string.Join(", ", all)}");
        Equal(string.Empty, await Host.SendAsync("left-over"), "what is left now");
    }

    /// <summary>Shares another library with the name of the one that left files here. It must not get them.</summary>
    private async Task SeparatesFromNamesakeAsync(string drive, string name)
    {
        await Host.AnswerAsUsualAsync();
        string other = await administrator.CreateLibraryAsync(name);
        await administrator.UploadAsync(other, "other.txt", "other"u8.ToArray());
        await administrator.ShareAsync(other, person, "rw");
        string folder = Path.Combine(drive, $"{name} ({other[..4]})");
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "other.txt")), "the other library has a folder of its own");
        await Task.Delay(WouldHaveArrived);
        Same(["other.txt = other"], await administrator.ReadAllAsync(other), "the other library on the server");
        Same(["deep/", "deep/new.txt = new", "edited.txt = edited"], ReadAll(Path.Combine(drive, name)), "what is still left here");
        await administrator.EndShareAsync(other, person);
        await RefreshUntilAsync(() => !Directory.Exists(folder), "the other library is gone");
    }

    private async Task KeepsRefusedLibrary()
    {
        string library = await person.CreateLibraryAsync("Goes on");
        string other = await LibraryAsync("Goes on");
        string folder = Path.Combine(Main, "Refused");

        try
        {
            await Host.AnswerAsync("403", "POST /api2/repos/");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "mine.txt"), "mine");
            await Task.Delay(FolderNameSettles + WouldHaveArrived);
            Equal("mine", File.ReadAllText(Path.Combine(folder, "mine.txt")), "the file in the refused folder");
            Equal(null, await person.FindLibraryAsync("Refused"), "a library of that name");
            Check(await Host.SendAsync("library Refused") != "fine", "the app says that it could not be made");
            File.WriteAllText(Path.Combine(other, "a.txt"), "a");
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "a.txt") == "a", "the other library goes on");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
        }

        string? made = null;
        await Wait.UntilAsync(async () => (made = await person.FindLibraryAsync("Refused")) is not null, "the library is made once it may be", 90);
        await Wait.UntilAsync(async () => await person.ReadAsync(made!, "mine.txt") == "mine", "the file is in it");
    }

    /// <summary>
    /// Sizes and places past 2 and 4 GB are where numbers run over. All but a few bytes are zeros, which the server stores
    /// once, so this needs little of its space.
    /// </summary>
    private async Task SendsVeryLargeFile()
    {
        const long size = (4L << 30) + 5_000_000;
        long[] places = [0, (2L << 30) - 50, (4L << 30) - 50, size - 100];
        string library = await person.CreateLibraryAsync("Very large");
        string path = Path.Combine(await LibraryAsync("Very large"), "large.bin");

        using (FileStream file = File.Create(path))
        {
            file.SetLength(size);

            foreach (long place in places)
            {
                file.Position = place;
                file.Write(Mark(place));
            }
        }

        await Wait.UntilAsync(async () => (await person.ListAsync(library, "")).Contains("large.bin") && await Host.SendAsync("library Very large") == "fine", "it is on the server", 110);
        await Wait.UntilAsync(() => IsMarkedSynced(path), "it counts as sent");
        File.SetAttributes(path, File.GetAttributes(path) | OnlineOnly);
        await Wait.UntilAsync(() => !IsHere(path), "the contents are dropped");
        Equal(size, new FileInfo(path).Length, "size");

        // For a moment longer the app has it to itself.
        await Wait.UntilAsync(() => CanOpen(path), "it can be opened");

        using (FileStream file = File.OpenRead(path))
        {
            foreach (long place in places)
            {
                byte[] read = new byte[100];
                file.Position = place;
                file.ReadExactly(read);
                Check(read.AsSpan().SequenceEqual(Mark(place)), $"what is at {place}");
            }
        }

        File.Delete(path);

        static byte[] Mark(long place) => Encoding.ASCII.GetBytes($"this is at {place}".PadRight(100, '.'));
    }

    private async Task LeavesWebsiteOnlyLibraries()
    {
        string library = await administrator.CreateLibraryAsync("Partly hidden");
        await administrator.UploadAsync(library, "Hidden/secret.txt", "secret"u8.ToArray());
        await administrator.UploadAsync(library, "seen.txt", "seen"u8.ToArray());
        await administrator.SetHiddenFolderAsync(library, "Hidden", person, true);
        await administrator.ShareAsync(library, person, "rw");
        string other = await administrator.CreateLibraryAsync("Beside it");
        await administrator.ShareAsync(other, person, "rw");
        string drive = await SharedByAsync(administrator);
        await RefreshUntilAsync(() => Directory.Exists(Path.Combine(drive, "Beside it")), "the other library is there");
        Check(!Directory.Exists(Path.Combine(drive, "Partly hidden")), "the hidden one is not");

        await administrator.SetHiddenFolderAsync(library, "Hidden", person, false);
        string folder = Path.Combine(drive, "Partly hidden");
        await RefreshUntilAsync(() => Directory.Exists(folder), "it is there once nothing is hidden");
        Equal("seen", File.ReadAllText(Path.Combine(folder, "seen.txt")), "contents");

        // Hidden again while it is shown: nothing that is here goes away.
        await administrator.SetHiddenFolderAsync(library, "Hidden", person, true);
        await Host.StopAsync();
        await Host.StartAsync();
        File.WriteAllText(Path.Combine(folder, "mine.txt"), "mine");
        await RefreshUntilAsync(async () => (await Host.SendAsync("library Partly hidden")).Contains("trouble=WebsiteOnly", StringComparison.Ordinal), "the app says why it does not sync");
        Equal("seen", File.ReadAllText(Path.Combine(folder, "seen.txt")), "contents that are here already");

        await administrator.SetHiddenFolderAsync(library, "Hidden", person, false);
        await RefreshUntilAsync(async () => await administrator.ReadAsync(library, "mine.txt") == "mine", "the change arrives once it may");
    }

    private async Task KeepsUntilMoved()
    {
        string from = await person.CreateLibraryAsync("Leaving");
        string to = await person.CreateLibraryAsync("Arriving");
        await person.UploadAsync(from, "a.txt", "a"u8.ToArray());
        await person.UploadAsync(from, "folder/b.txt", "b"u8.ToArray());
        await person.UploadAsync(from, "stays.txt", "stays"u8.ToArray());
        string source = await LibraryAsync("Leaving");
        string target = await LibraryAsync("Arriving");

        try
        {
            await Host.AnswerAsync("500", $"PUT /seafhttp/repo/{to}/");
            File.Move(Path.Combine(source, "a.txt"), Path.Combine(target, "a.txt"));
            Directory.Move(Path.Combine(source, "folder"), Path.Combine(target, "folder"));
            File.WriteAllText(Path.Combine(source, "other.txt"), "other");
            await Wait.UntilAsync(async () => await person.ReadAsync(from, "other.txt") == "other", "another change to the first library is on the server");
            await Task.Delay(WouldHaveArrived);
            Same(["a.txt = a", "folder/", "folder/b.txt = b", "other.txt = other", "stays.txt = stays"], await person.ReadAllAsync(from), "the first library meanwhile");

            // What waits there can be renamed, and still is the only copy.
            File.Move(Path.Combine(target, "a.txt"), Path.Combine(target, "renamed.txt"));
            File.WriteAllText(Path.Combine(source, "other.txt"), "other again");
            await Wait.UntilAsync(async () => await person.ReadAsync(from, "other.txt") == "other again", "one more change to the first library is on the server");
            await Host.SendAsync("refresh");
            await Task.Delay(WouldHaveArrived);
            Same(["a.txt = a", "folder/", "folder/b.txt = b", "other.txt = other again", "stays.txt = stays"], await person.ReadAllAsync(from), "the first library after a rename in the second");

            // It is also found again by an app that was not there when it was moved.
            await HostControl.KillAsync();
            await Host.StartAsync();
            await Host.AnswerAsync("500", $"PUT /seafhttp/repo/{to}/");
            await Task.Delay(WouldHaveArrived);
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
        }

        Same(["folder/", "folder/b.txt = b", "renamed.txt = a"], await SettleAsync(person, to, target), "the second library");
        Same(["other.txt = other again", "stays.txt = stays"], await SettleAsync(person, from, source), "the first library");
    }

    private async Task MakesALibraryOfAMovedFolder()
    {
        string from = await person.CreateLibraryAsync("Crowded");
        await person.UploadAsync(from, "Project/plan.txt", "plan"u8.ToArray());
        await person.UploadAsync(from, "Project/deep/notes.txt", "notes"u8.ToArray());
        await person.UploadAsync(from, "stays.txt", "stays"u8.ToArray());
        string source = await LibraryAsync("Crowded");
        string target = Path.Combine(Main, "Project");

        try
        {
            await Host.AnswerAsync("500", "POST /api2/repos/");
            Directory.Move(Path.Combine(source, "Project"), target);
            await Task.Delay(FolderNameSettles + WouldHaveArrived);
            Same(["Project/", "Project/deep/", "Project/deep/notes.txt = notes", "Project/plan.txt = plan", "stays.txt = stays"], await person.ReadAllAsync(from), "the first library meanwhile");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
        }

        string? library = null;
        await RefreshUntilAsync(() => (library = person.FindLibraryAsync("Project").Result) is not null, "the server has a library of that name");
        Same(["deep/", "deep/notes.txt = notes", "plan.txt = plan"], await SettleAsync(person, library!, target), "the new library");
        Same(["stays.txt = stays"], await SettleAsync(person, from, source), "the first library");
    }

    private async Task SurvivesEndingWhileMoving()
    {
        string from = await person.CreateLibraryAsync("Old place");
        string to = await person.CreateLibraryAsync("New place");

        for (int i = 0; i < 4; i++)
        {
            await person.UploadAsync(from, $"folder {i}/deep/{i}.txt", [(byte)('0' + i)]);
        }

        string source = await LibraryAsync("Old place");
        string target = await LibraryAsync("New place");

        // None of the folders was ever opened, so what is in them is known to the server alone.
        for (int i = 0; i < 4; i++)
        {
            Directory.Move(Path.Combine(source, $"folder {i}"), Path.Combine(target, $"folder {i}"));
            await Task.Delay(i * 120);
            await HostControl.KillAsync();
            await Host.StartAsync();
        }

        // Each folder is in one of the two places as a whole, and both sides agree on which.
        IReadOnlyList<string> all = [.. await SettleAsync(person, from, source), .. await SettleAsync(person, to, target)];
        Same(Enumerable.Range(0, 4).Select(i => $"folder {i}/deep/{i}.txt = {i}"), all.Where(line => line.Contains('=')).Order(StringComparer.Ordinal), "the files in both places");
    }

    private async Task SurvivesEndingAnytime()
    {
        const int rounds = 6;
        string library = await person.CreateLibraryAsync("Ending");
        await person.UploadManyAsync(library, "there", [.. Enumerable.Range(0, 30).Select(i => $"{i}.txt")]);
        string folder = await LibraryAsync("Ending");
        SortedDictionary<string, string> expected = new(StringComparer.Ordinal);

        for (int i = 0; i < 30; i++)
        {
            expected[$"there/{i}.txt"] = $"{i}.txt";
        }

        await Host.AnswerAsync("slow", "/seafhttp/repo/");

        for (int round = 0; round < rounds; round++)
        {
            for (int i = 0; i < 5; i++)
            {
                Write(folder, expected, $"new {round}/{i}.txt", $"new {round} {i}");
            }

            Write(folder, expected, $"there/{round}.txt", $"changed in round {round}");
            File.Delete(Path.Combine(folder, "there", $"{10 + round}.txt"));
            expected.Remove($"there/{10 + round}.txt");
            File.Move(Path.Combine(folder, "there", $"{20 + round}.txt"), Path.Combine(folder, $"moved {round}.txt"));
            expected.Remove($"there/{20 + round}.txt");
            expected[$"moved {round}.txt"] = $"{20 + round}.txt";
            await person.UploadAsync(library, $"elsewhere {round}.txt", "e"u8.ToArray());
            expected[$"elsewhere {round}.txt"] = "e";

            // Changes are sent two seconds after the last one, and each request then takes half a second.
            await Task.Delay(TimeSpan.FromSeconds(1.8 + (round * 0.55)));
            await HostControl.KillAsync();
            await Host.StartAsync();
            await Host.AnswerAsync("slow", "/seafhttp/repo/");
        }

        await Host.AnswerAsUsualAsync();
        IReadOnlyList<string> both = await SettleAsync(person, library, folder);
        Same(expected.Select(file => $"{file.Key} = {file.Value}"), both.Where(line => line.Contains('=')), "the files");
    }

    private async Task ReplacesHalfHereFiles()
    {
        const int size = 48 * 1024 * 1024;
        string library = await person.CreateLibraryAsync("Halves");
        await person.UploadAsync(library, "large.bin", Fill(size, 1));
        string path = Path.Combine(await LibraryAsync("Halves"), "large.bin");
        byte[] start = new byte[64 * 1024];

        await using (FileStream file = File.OpenRead(path))
        {
            await file.ReadExactlyAsync(start);
            Check(start.All(value => value == 1), "the old version at first");
        }

        await person.UploadAsync(library, "large.bin", Fill(size + 1, 2));
        await RefreshUntilAsync(() => new FileInfo(path).Length == size + 1, "the new version shows");
        byte[] now = await File.ReadAllBytesAsync(path);
        Check(now.Length == size + 1 && now.AsSpan().IndexOfAnyExcept((byte)2) < 0, "nothing of the old version in the new one");
    }

    private async Task FindsHiddenChanges()
    {
        string library = await person.CreateLibraryAsync("Hidden");

        foreach (string name in new[] { "dated.txt", "mapped.txt", "closed.txt", "closed mapped.txt" })
        {
            await person.UploadAsync(library, name, "before"u8.ToArray());
        }

        string folder = await LibraryAsync("Hidden");
        Check(ReadAll(folder).Count == 4, "all four files are here");
        await SettleAsync(person, library, folder);

        // The same size and the old date, as some programs leave them.
        ChangeQuietly(Path.Combine(folder, "dated.txt"), path => File.WriteAllText(path, "behind"));
        ChangeQuietly(Path.Combine(folder, "mapped.txt"), WriteMapped);
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "dated.txt") == "behind", "the file with its old date is on the server");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "mapped.txt") == "behind", "the file changed in memory is on the server");

        await Host.StopAsync();
        ChangeQuietly(Path.Combine(folder, "closed.txt"), path => File.WriteAllText(path, "behind"));
        ChangeQuietly(Path.Combine(folder, "closed mapped.txt"), WriteMapped);
        await Host.StartAsync();
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "closed.txt") == "behind", "the file changed while the app was closed is on the server");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "closed mapped.txt") == "behind", "the one changed in memory too");
    }

    private async Task KeepsUnsentContents()
    {
        string library = await person.CreateLibraryAsync("Freeing");
        await person.UploadAsync(library, "sent.txt", "before"u8.ToArray());
        string folder = await LibraryAsync("Freeing");
        string sent = Path.Combine(folder, "sent.txt");
        string added = Path.Combine(folder, "added.txt");
        Equal("before", File.ReadAllText(sent), "contents before");

        try
        {
            await Host.AnswerAsync("500", "PUT /seafhttp/");
            File.WriteAllText(sent, "edited");
            File.WriteAllText(added, "added");
            File.SetAttributes(sent, File.GetAttributes(sent) | OnlineOnly);
            File.SetAttributes(added, File.GetAttributes(added) | OnlineOnly);
            await Task.Delay(WouldHaveArrived);
            Equal("edited", File.ReadAllText(sent), "the edited file");
            Equal("added", File.ReadAllText(added), "the new file");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
        }

        Same(["added.txt = added", "sent.txt = edited"], await SettleAsync(person, library, folder), "both sides");
    }

    private async Task SendsDates()
    {
        string library = await person.CreateLibraryAsync("Dates");
        await person.UploadAsync(library, "online.txt", "online"u8.ToArray());
        string path = Path.Combine(await LibraryAsync("Dates"), "online.txt");
        DateTimeOffset date = new(2020, 5, 17, 9, 30, 0, TimeSpan.Zero);
        File.SetLastWriteTimeUtc(path, date.UtcDateTime);
        await Wait.UntilAsync(async () => await person.GetDateAsync(library, "online.txt") == date.ToUnixTimeSeconds(), "the date is on the server");
        Check(!IsHere(path), "the file was not downloaded for it");
        await Wait.UntilAsync(() => IsMarkedSynced(path), "Explorer shows it as synced");
        Equal("online", File.ReadAllText(path), "its contents");
        Equal(date.UtcDateTime, File.GetLastWriteTimeUtc(path), "its date afterwards");
    }

    private async Task ChangesCapitals()
    {
        string library = await person.CreateLibraryAsync("Capitals");
        await person.UploadAsync(library, "folder/file.txt", "a"u8.ToArray());
        await person.UploadAsync(library, "seen/file.txt", "b"u8.ToArray());
        await person.UploadAsync(library, "file.txt", "c"u8.ToArray());
        string folder = await LibraryAsync("Capitals");
        Names(Path.Combine(folder, "seen"));
        Directory.Move(Path.Combine(folder, "folder"), Path.Combine(folder, "FOLDER"));
        Directory.Move(Path.Combine(folder, "seen"), Path.Combine(folder, "Seen"));
        File.Move(Path.Combine(folder, "file.txt"), Path.Combine(folder, "File.TXT"));
        string[] expected = ["FOLDER/", "FOLDER/file.txt = a", "File.TXT = c", "Seen/", "Seen/file.txt = b"];
        await Wait.UntilAsync(async () => expected.SequenceEqual(await TryReadAllAsync(person, library)), "the server has the same names");
        Same(expected, await SettleAsync(person, library, folder), "both sides");

        // The other way round.
        await person.RenameFileAsync(library, "File.TXT", "FILE.txt");
        await RefreshUntilAsync(() => Names(folder).Contains("FILE.txt"), "the server's new name shows");
    }

    private async Task LeavesLinksAlone()
    {
        string library = await person.CreateLibraryAsync("Links");
        await person.UploadAsync(library, "real.txt", "real"u8.ToArray());
        string folder = await LibraryAsync("Links");
        string outside = Path.Combine(TestFolder.Root, "outside " + Path.GetFileName(TestFolder.Drives));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "private.txt"), "private");

        // A link elsewhere, like "My Music" in Documents, and one that leads back to where it is.
        Link(Path.Combine(folder, "elsewhere"), outside);
        Link(Path.Combine(folder, "round"), folder);
        File.WriteAllText(Path.Combine(folder, "after.txt"), "after");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "after.txt") == "after", "a file made after them is on the server");
        await person.UploadAsync(library, "later.txt", "later"u8.ToArray());
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "later.txt")), "a file from the server arrives");
        Same(["after.txt = after", "later.txt = later", "real.txt = real"], await person.ReadAllAsync(library), "the server");
        Equal("fine", await Host.SendAsync("library Links"), "what is said about the library");

        Directory.Delete(Path.Combine(folder, "elsewhere"));
        Directory.Delete(Path.Combine(folder, "round"));
        File.WriteAllText(Path.Combine(folder, "last.txt"), "last");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "last.txt") == "last", "a file made after removing them is on the server");
        Equal(4, (await person.ReadAllAsync(library)).Count, "files on the server");
        Equal("private", File.ReadAllText(Path.Combine(outside, "private.txt")), "the file the link led to");
        Directory.Delete(outside, true);
    }

    private async Task SendsAwkwardFiles()
    {
        string library = await person.CreateLibraryAsync("Awkward");
        await person.UploadAsync(library, "read only.txt", "before"u8.ToArray());
        string folder = await LibraryAsync("Awkward");

        // Deeper than the 260 characters old programs can handle.
        string deep = folder;

        for (int i = 0; i < 6; i++)
        {
            deep = Path.Combine(deep, new string((char)('a' + i), 60));
        }

        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep, "deep.txt"), "deep");
        File.WriteAllText(Path.Combine(folder, "\U0001F600 café ñ 日本.txt"), "names");
        File.WriteAllText(Path.Combine(folder, new string('x', 200) + ".txt"), "long");
        File.WriteAllText(Path.Combine(folder, "hidden.txt"), "hidden");
        File.SetAttributes(Path.Combine(folder, "hidden.txt"), FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(folder, "downloaded.txt"), "from the web");
        File.WriteAllText(Path.Combine(folder, "downloaded.txt:Zone.Identifier"), "[ZoneTransfer]");
        Equal("before", File.ReadAllText(Path.Combine(folder, "read only.txt")), "contents before");
        File.WriteAllText(Path.Combine(folder, "read only.txt"), "protected");
        File.SetAttributes(Path.Combine(folder, "read only.txt"), FileAttributes.ReadOnly);
        File.WriteAllText(Path.Combine(folder, "busy.txt"), "busy");

        await using (FileStream busy = new(Path.Combine(folder, "busy.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            // Everything else goes ahead while nobody may read this one.
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "hidden.txt") == "hidden", "the others are on the server");
        }

        IReadOnlyList<string> both = await SettleAsync(person, library, folder);
        Equal(7, both.Count(line => line.Contains('=')), "files on both sides");

        // The same the other way round: new files and folders that deep, from the server.
        string inner = Path.GetRelativePath(folder, deep).Replace('\\', '/');
        await person.UploadAsync(library, inner + "/from the server.txt", "deep too"u8.ToArray());
        await person.UploadAsync(library, inner + "/deeper/" + new string('z', 100) + ".txt", "deeper"u8.ToArray());
        await RefreshUntilAsync(() => ReadOrNothing(Path.Combine(deep, "from the server.txt")) == "deep too", "a new file that deep is shown");
        await RefreshUntilAsync(() => ReadOrNothing(Path.Combine(deep, "deeper", new string('z', 100) + ".txt")) == "deeper", "so is one in a new folder");
        Check(both.Contains("read only.txt = protected") && both.Contains("busy.txt = busy"), "the protected and the busy file are there");

        // A file with the read-only mark is changed and deleted from elsewhere like any other.
        await person.UploadAsync(library, "read only.txt", "changed elsewhere"u8.ToArray());
        await RefreshUntilAsync(() => File.ReadAllText(Path.Combine(folder, "read only.txt")) == "changed elsewhere", "the change arrives");
        await person.DeleteFileAsync(library, "read only.txt");
        await RefreshUntilAsync(() => !File.Exists(Path.Combine(folder, "read only.txt")), "the deletion arrives");
    }

    private async Task SendsThousands()
    {
        const int count = 3000;
        string library = await person.CreateLibraryAsync("Thousands");
        string folder = await LibraryAsync("Thousands");
        Stopwatch time = Stopwatch.StartNew();

        Parallel.For(0, count, i =>
        {
            string inner = Path.Combine(folder, $"folder {i % 30}");
            Directory.CreateDirectory(inner);
            File.WriteAllText(Path.Combine(inner, $"{i}.txt"), $"file {i}");
        });

        await Wait.UntilAsync(async () => await Host.SendAsync("library Thousands") == "fine" && await CountAsync(library) == count, "all of them are on the server", 120);
        Console.WriteLine($"  {count} files took {time.Elapsed.TotalSeconds:0} seconds");
        Equal($"file {count - 1}", await person.ReadAsync(library, $"folder {(count - 1) % 30}/{count - 1}.txt"), "the last file");
    }

    private async Task SurvivesServerTrouble()
    {
        string library = await person.CreateLibraryAsync("Trouble");
        await person.UploadAsync(library, "here.txt", "here"u8.ToArray());
        await person.UploadAsync(library, "online.txt", "online"u8.ToArray());
        await person.UploadAsync(library, "never opened/file.txt", "file"u8.ToArray());
        string folder = await LibraryAsync("Trouble");
        Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "contents before");
        string[] libraries = Names(Main);

        foreach (string kind in new[] { "500", "502", "404", "403", "401", "200", "broken" })
        {
            File.WriteAllText(Path.Combine(folder, "during.txt"), "during " + kind);
            await Host.AnswerAsync(kind, "/", "<html>A page put up in the server's place</html>");

            for (int i = 0; i < 6; i++)
            {
                await Host.SendAsync("refresh");
                await Task.Delay(1000);
            }

            Same(libraries, Names(Main), $"the libraries while everything is answered with {kind}");
            Same(["during.txt", "here.txt", "never opened", "online.txt"], Names(folder), $"the files while everything is answered with {kind}");
            Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "a downloaded file");
            await Host.AnswerAsUsualAsync();
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "during.txt") == "during " + kind, $"the file made meanwhile is on the server after {kind}");
            await Host.WaitForAsync("UpToDate");
        }

        Same(["during.txt = during broken", "here.txt = here", "never opened/", "never opened/file.txt = file", "online.txt = online"], await SettleAsync(person, library, folder), "both sides in the end");
    }

    private async Task SurvivesALostServer()
    {
        string library = await person.CreateLibraryAsync("Lost server");
        await person.UploadAsync(library, "here.txt", "here"u8.ToArray());
        string folder = await LibraryAsync("Lost server");
        Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "contents before");
        string[] libraries = Names(Main);

        try
        {
            // What a server says that was set up anew.
            await Host.AnswerAsync("200", "GET /api2/repos/", "[]");
            await Host.AnswerAsync("404", "/api2/repo-tokens/");
            await Host.AnswerAsync("200", "/seafhttp/repo/head-commits-multi", "{}");
            await Host.AnswerAsync("404", "/seafhttp/repo/");

            for (int i = 0; i < 10; i++)
            {
                await Host.SendAsync("refresh");
                await Task.Delay(1000);
            }

            Check((await Host.SendAsync("library Lost server")).Contains("trouble=Gone", StringComparison.Ordinal), "the app says that something is wrong");
            Same(libraries, Names(Main), "the libraries meanwhile");
            Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "a downloaded file meanwhile");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
        }

        Same(["here.txt = here"], await SettleAsync(person, library, folder), "both sides once the server is back");
    }

    private async Task RestoresALostFolder()
    {
        string lost = await person.CreateLibraryAsync("Lost folder");
        string replaced = await person.CreateLibraryAsync("Replaced folder");

        foreach (string library in new[] { lost, replaced })
        {
            await person.UploadAsync(library, "a.txt", "a"u8.ToArray());
            await person.UploadAsync(library, "folder/b.txt", "b"u8.ToArray());
        }

        string lostFolder = await LibraryAsync("Lost folder");
        string replacedFolder = await LibraryAsync("Replaced folder");
        ReadAll(lostFolder);
        ReadAll(replacedFolder);
        await SettleAsync(person, lost, lostFolder);
        await SettleAsync(person, replaced, replacedFolder);

        await Host.StopAsync();
        Directory.Delete(lostFolder, true);
        Directory.Delete(replacedFolder, true);

        // What a backup program puts back: ordinary files, one of them older.
        Directory.CreateDirectory(replacedFolder);
        File.WriteAllText(Path.Combine(replacedFolder, "a.txt"), "older a");
        await Host.StartAsync();

        Same(["a.txt = a", "folder/", "folder/b.txt = b"], await SettleAsync(person, lost, lostFolder), "the library whose folder vanished");
        IReadOnlyList<string> both = await SettleAsync(person, replaced, replacedFolder);
        Check(both.Contains("a.txt = a") && both.Contains("folder/b.txt = b"), "everything on the server is still there");
        Check(both.Any(line => line.EndsWith("= older a", StringComparison.Ordinal)), "the file from the backup is there as well");
    }

    /// <summary>Takes a drive away from Windows the way another program would.</summary>
    /// <exception cref="IOException">Windows refused.</exception>
    private static void Unregister(string driveKey)
    {
        try
        {
            SyncRoots.Unregister(SyncRoots.IdFor("test", driveKey));
        }
        catch (COMException e)
        {
            throw new IOException(e.Message, e);
        }
    }

    /// <summary>
    /// Two folders that belong to no library: one that is open in a program that lets nobody delete it, as a terminal does with the
    /// folder it is in, and one that nobody may look into.
    /// </summary>
    private async Task IgnoresLockedFolders()
    {
        string library = await person.CreateLibraryAsync("Beside locked ones");
        await person.UploadAsync(library, "a.txt", "a"u8.ToArray());
        string folder = await LibraryAsync("Beside locked ones");
        string open = Path.Combine(Main, "Open in a terminal");
        string closed = Path.Combine(Main, "Nobody may look");
        await Host.StopAsync();
        Directory.CreateDirectory(open);
        Directory.CreateDirectory(closed);
        using Process terminal = Process.Start(new ProcessStartInfo("cmd.exe", "/c pause") { WorkingDirectory = open, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;
        DirectoryInfo shut = new(closed);
        DirectorySecurity refused = shut.GetAccessControl();
        refused.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory | FileSystemRights.Delete, AccessControlType.Deny));
        shut.SetAccessControl(refused);

        try
        {
            await Host.StartAsync();
            await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "a.txt")), "the drive is shown");
            File.WriteAllText(Path.Combine(folder, "b.txt"), "b");
            await person.UploadAsync(library, "c.txt", "c"u8.ToArray());
            Same(["a.txt = a", "b.txt = b", "c.txt = c"], await SettleAsync(person, library, folder), "the library beside them");
            Check(Directory.Exists(open) && Directory.Exists(closed), "both folders are still there");
        }
        finally
        {
            terminal.Kill();
            await terminal.WaitForExitAsync();
            refused.RemoveAccessRuleAll(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
            shut.SetAccessControl(refused);
            Directory.Delete(open);
            Directory.Delete(closed);
        }
    }

    private async Task RestoresALostDrive()
    {
        string library = await person.CreateLibraryAsync("Lost drive");
        await person.UploadAsync(library, "here.txt", "here"u8.ToArray());
        await person.UploadAsync(library, "online.txt", "online"u8.ToArray());
        string folder = await LibraryAsync("Lost drive");
        Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "contents before");

        // What a clean-up program does, and the uninstallers of some cloud programs did to others. While the app shows a
        // drive, Windows refuses that, so there is no moment at which files disappear under it.
        File.WriteAllText(Path.Combine(folder, "new.txt"), "new");
        await RefusedAsync(() => Unregister("main"), "taking the drive away while the app shows it");
        await SettleAsync(person, library, folder);

        // Without the app it works, and takes along what is only online.
        await person.UploadAsync(library, "unread.txt", "unread"u8.ToArray());
        await RefreshUntilAsync(() => File.Exists(Path.Combine(folder, "unread.txt")), "a file is there that nobody opened");
        await Host.StopAsync();
        File.WriteAllText(Path.Combine(folder, "newer.txt"), "newer");
        Unregister("main");
        Check(!File.Exists(Path.Combine(folder, "unread.txt")), "what was only online disappeared with the drive");
        await Host.StartAsync();
        await RefreshUntilAsync(() => RegisteredLabels().SequenceEqual(["Seafile"]) && Directory.Exists(folder), "the drive is back");
        Same(["here.txt = here", "new.txt = new", "newer.txt = newer", "online.txt = online", "unread.txt = unread"], await SettleAsync(person, library, folder), "both sides");

        // The same with the drive's whole folder gone.
        int before = (await person.ListLibrariesAsync()).Count;
        await Host.StopAsync();
        Unregister("main");
        Directory.Delete(Main, true);
        await Host.StartAsync();
        await RefreshUntilAsync(() => Directory.Exists(folder), "the drive is back again");
        Same(["here.txt = here", "new.txt = new", "newer.txt = newer", "online.txt = online", "unread.txt = unread"], await SettleAsync(person, library, folder), "both sides again");
        Equal(before, (await person.ListLibrariesAsync()).Count, "libraries on the server");
    }

    private static void Write(string folder, SortedDictionary<string, string> expected, string relative, string contents)
    {
        string path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        expected[relative] = contents;
    }

    /// <summary>Changes a file and gives it its old date back.</summary>
    private static void ChangeQuietly(string path, Action<string> change)
    {
        DateTime date = File.GetLastWriteTimeUtc(path);
        change(path);
        File.SetLastWriteTimeUtc(path, date);
    }

    /// <summary>Changes a file the way databases and some editors do, which Windows writes to the disk later.</summary>
    private static void WriteMapped(string path)
    {
        using MemoryMappedFile file = MemoryMappedFile.CreateFromFile(path, FileMode.Open);
        using MemoryMappedViewAccessor view = file.CreateViewAccessor();
        view.WriteArray(0, "behind"u8.ToArray(), 0, 6);
    }

    private static byte[] Fill(int size, byte value)
    {
        byte[] contents = new byte[size];
        Array.Fill(contents, value);
        return contents;
    }

    private async Task<int> CountAsync(string library)
    {
        int count = 0;

        foreach (string folder in await person.ListAsync(library, string.Empty))
        {
            count += (await person.ListAsync(library, folder)).Count;
        }

        return count;
    }
}

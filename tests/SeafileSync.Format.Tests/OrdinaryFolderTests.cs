using SeafileSync.Folders;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>What can only happen to an ordinary folder, such as Documents, which was there before the app and stays after it.</summary>
internal static class OrdinaryFolderTests
{
    /// <summary>What a game puts on the desktop.</summary>
    private const string GameAddress = "[InternetShortcut]\nURL=steam://rungameid/10";

    /// <summary>For a folder that is synced with a whole library or with a part of one.</summary>
    public static (string Name, Func<Task> Body)[] All { get; } =
    [
        ("a folder that is on both sides already is joined, and nothing of either is lost", JoinsBothSides),
        ("a copy of the same files is recognised without sending or downloading them", RecognisesSameFiles),
        ("what the library says to leave out stays here and only here", LeavesOutIgnored),
        ("the list of what to leave out counts before it was sent", ReadsListFromHere),
        ("many deletions on the server wait until someone agrees", HoldsManyRemovals),
        ("held deletions of the server can be taken back", KeepsWhatServerDeleted),
        ("a folder emptied on the server is not emptied here without asking", AsksBeforeEmptyingHere),
        ("a folder emptied here does not empty the server without asking", AsksBeforeEmptyingThere),
        ("deleting more than half of a folder here waits until someone agrees", AsksBeforeDeletingMostThere),
        ("deleting more than half of a folder in small steps waits as well", AsksBeforeDeletingMostInSteps),
        ("more than half of a folder deleted on the server stays here until someone agrees", AsksBeforeDeletingMostHere),
        ("a folder that is missing deletes nothing, and goes on once it is back", StopsWhileMissing),
        ("a folder that the system replaces by another while it is synced deletes nothing on the server", StopsWhenMovedByTheSystem),
        ("another folder in the place of the one that was chosen is left alone", LeavesReplacedFolder),
        ("a full disk stops downloads and damages nothing", StopsAtFullDisk),
        ("downloads that were cut short are cleared away and made again", ClearsCutShortDownloads),
        ("a file that is open and may have changed is not deleted because it was deleted on the server", KeepsWhatCannotBeCompared),
        ("a download that arrives damaged is never put in place", RefusesDamagedDownload),
        ("a file whose download failed once is asked for again at once, and after that is left alone", AsksForAnotherRoundOnce),
        ("a file arrives although its folder was deleted and made again during the download", DownloadsIntoFolderMadeAgain),
        ("a file that changes just before a new version arrives is kept", KeepsChangeBeforeReplacing),
        ("one file under two names stays one file and is sent once each", FollowsHardLinks),
        ("nothing is put into the folder that a link leads to", NeverWritesThroughLinks),
        ("a locked file stays protected when a new version arrives", ProtectsNewVersion),
        ("a file moved to where someone made a folder and put it in ends up there", GoesIntoFolderInItsPlace),
        ("a file that the list leaves out, but that the server has, survives being saved", KeepsSyncingIgnoredFile),
        ("shortcuts to programs stay on the desktop they are on until someone asks for them", LeavesOutProgramShortcuts),
        ("what another sync program keeps in the folder for itself is not sent", LeavesOutOtherPrograms),
        ("shortcuts to programs are sent from any other folder", SendsShortcutsElsewhere),
        ("a list of what to leave out that is edited here counts at once", FollowsEditedList),
        ("a large folder that both sides have already is joined in one go", JoinsManyAtOnce),
        ("a new name or date sends no contents", SendsNoContentsForNames),
        ("opening the folder again after a restart sends and downloads nothing", RestsAfterRestart),
    ];

    /// <summary>For a folder that is synced with a part of a library only.</summary>
    public static (string Name, Func<Task> Body)[] InPart { get; } =
    [
        ("what is around the folder on the server is never touched", LeavesSurroundings),
        ("a folder that is gone from the server deletes nothing here", StopsWithoutCloudFolder),
        ("changes around the folder at the moment of saving stay", KeepsChangesAround),
    ];

    /// <summary>Most programs save by writing a new file and giving it the old one's name.</summary>
    private static async Task KeepsSyncingIgnoredFile()
    {
        using Computer pc = new();
        pc.Server.EditOutside(all => all[IgnoreRules.FileName] = "*.iso\n");
        pc.Server.Edit(all => (all["a.txt"], all["old.iso"], all["F/half.part"]) = ("a", "there already", "h"));
        await pc.OpenAllAsync();
        pc.Folder.Replace("old.iso", "changed");
        pc.Folder.Replace("F/half.part", "h2");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Equal("changed", pc.Server.Contents["old.iso"], "the file on the server");
        Harness.Equal("h2", pc.Server.Contents["F/half.part"], "a file that would not be sent because of its name");
    }

    private static async Task LeavesOutProgramShortcuts()
    {
        using Computer pc = new(usualFolder: "DesktopDirectory");
        pc.Server.Edit(all => (all["Old.url"], all["F/a.txt"]) = (GameAddress, "a"));
        await pc.OpenAllAsync();
        pc.Folder.Write("Game.url", GameAddress);
        pc.Folder.Write("F/Game.url", GameAddress);
        pc.Folder.Write("News.url", "[InternetShortcut]\nURL=https://example.com/");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["F", "F/a.txt", "News.url", "Old.url"], pc.Server.Contents.Keys, "the server");
        Harness.Same([], await pc.Sync.FindUnsentAsync(TimeSpan.FromSeconds(5)), "what is said to wait");

        // Another computer sends one of the same name. Neither replaces the other.
        pc.Server.Edit(all => all["Game.url"] = "theirs");
        await pc.SyncAsync();
        Harness.Equal(GameAddress, pc.Folder.Files["Game.url"].Contents, "the shortcut here");
        Harness.Equal("theirs", pc.Server.Contents["Game.url"], "the shortcut there");
        pc.Server.Edit(all => all.Remove("Game.url"));
        await pc.SyncAsync();
        Harness.Equal(GameAddress, pc.Folder.Files["Game.url"].Contents, "the shortcut here after that");

        // One that leads to something else by now is like any other file.
        pc.Folder.Write("F/Game.url", "[InternetShortcut]\nURL=https://example.com/game");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Check(pc.Server.Contents.ContainsKey("F/Game.url") && !pc.Server.Contents.ContainsKey("Game.url"), "only the changed one to be sent");

        pc.Sync.Choices = new SyncChoices(SendsProgramShortcuts: true);
        await pc.SyncUntilCompleteAsync([]);
        Harness.Check(pc.Server.Contents.ContainsKey("Game.url"), "it to be sent once someone asked for it");
        await pc.CheckSameAsync();
    }

    private static async Task LeavesOutOtherPrograms()
    {
        using Computer pc = new();
        await pc.OpenAllAsync();
        pc.Folder.MakeFolder(".stfolder");
        pc.Folder.Write(".stfolder/syncthing-folder-1.txt", "s");
        pc.Folder.Write(".sync_1a2b3c.db", "n");
        pc.Folder.Write("a.txt", "a");
        Harness.Check((await pc.SyncAsync()).IsComplete, "nothing left waiting");
        Harness.Same(["a.txt = a"], pc.Server.Shown, "the server");
    }

    private static async Task SendsShortcutsElsewhere()
    {
        using Computer pc = new(usualFolder: "MyDocuments");
        await pc.OpenAllAsync();
        pc.Folder.Write("Game.url", GameAddress);
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same([$"Game.url = {GameAddress}"], pc.Server.Shown, "the server");
    }

    /// <summary>What is added to the list here counts at once, and what is taken out of it once the server has the new list.</summary>
    private static async Task FollowsEditedList()
    {
        using Computer pc = new();

        if (pc.Server.Place.Length > 0)
        {
            return;
        }

        pc.Server.Edit(all => (all[IgnoreRules.FileName], all["a.txt"]) = ("*.iso", "a"));
        await pc.OpenAllAsync();
        pc.Folder.MakeFolder("F");
        pc.Folder.Write("F/disc.iso", "large");
        pc.Folder.Write("F/x.log", "secret");
        pc.Folder.Write(IgnoreRules.FileName, "*.log");

        // Only the folders that Windows named, so that the rest has to be found because the list is another one.
        pc.Sync.Notice(string.Empty);
        pc.Sync.Notice("F");

        for (int round = 0; round < 10 && pc.Sync.HasWork; round++)
        {
            await pc.OrdinaryFolder.RunAsync();
            Harness.Check(!pc.Server.Contents.ContainsKey("F/x.log"), "what the new list leaves out not to be sent");
        }

        Harness.Equal("large", pc.Server.Contents["F/disc.iso"], "what is no longer left out");
        Harness.Equal("secret", pc.Folder.Files["F/x.log"].Contents, "the file that stays here");
    }

    /// <summary>As when a folder that has everything already is synced for the first time.</summary>
    private static async Task JoinsManyAtOnce()
    {
        using Computer pc = new();
        const int count = 700;

        Enumerable.Range(0, 7).ToList().ForEach(i => pc.Folder.MakeFolder($"F{i}"));

        for (int i = 0; i < count; i++)
        {
            pc.Folder.Write($"F{i % 7}/{i}.txt", $"{i}");
        }

        pc.Server.Edit(all => Enumerable.Range(0, count).ToList().ForEach(i => all[$"F{i % 7}/{i}.txt"] = $"{i}"));
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result is { HasMore: false, IsComplete: true }, $"one round to be enough, not {result}");
        Harness.Equal(0L, pc.Server.BytesReceived, "bytes sent");
        await pc.CheckSameAsync();
    }

    private static async Task GoesIntoFolderInItsPlace()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"]) = ("a", "b"));
        await pc.OpenAllAsync();

        // Both give the name "Place" to something, and on the server the file goes into that.
        pc.Folder.MoveTo("a.txt", "Place");
        pc.Server.Edit(all =>
        {
            all.Remove("a.txt");
            all["Place/Deep/a.txt"] = "a";
        });
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Same(["Place = folder", "Place/Deep = folder", "Place/Deep/a.txt = a", "b.txt = b"], pc.Server.Shown, "the server");
    }

    private static async Task JoinsBothSides()
    {
        using Computer pc = new();
        pc.Folder.MakeFolder("Letters");
        pc.Folder.Write("Letters/same.txt", "same");
        pc.Folder.Write("Letters/differs.txt", "mine");
        pc.Folder.Write("Letters/here.txt", "h");
        pc.Server.Edit(all => (all["Letters/same.txt"], all["Letters/differs.txt"], all["Letters/there.txt"], all["Other/deep/x.txt"]) = ("same", "theirs", "t", "x"));
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Same(
            [
                "Letters = folder",
                $"Letters/differs.txt (SFConflict Test PC {Computer.TimeInNames}).txt = mine",
                "Letters/differs.txt = theirs",
                "Letters/here.txt = h",
                "Letters/same.txt = same",
                "Letters/there.txt = t",
                "Other = folder",
                "Other/deep = folder",
                "Other/deep/x.txt = x",
            ],
            pc.Server.Shown.Order(StringComparer.Ordinal),
            "both sides");
    }

    private static async Task RecognisesSameFiles()
    {
        using Computer pc = new();
        string[] names = [.. Enumerable.Range(0, 30).Select(i => $"F{i % 3}/{i}.txt")];
        pc.Server.Edit(all => names.ToList().ForEach(name => all[name] = "contents of " + name));

        foreach (string name in names)
        {
            string folder = name[..name.IndexOf('/')];

            if (!pc.Folder.Exists(folder))
            {
                pc.Folder.MakeFolder(folder);
            }

            pc.Folder.Write(name, "contents of " + name);
        }

        int downloads = CountDownloads(pc);
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Equal(0L, pc.Server.BytesReceived, "bytes sent");
        Harness.Equal(downloads, CountDownloads(pc), "downloads");
        Harness.Equal(names.Length, pc.Folder.Files.Count, "files, so without second copies");
    }

    private static async Task LeavesOutIgnored()
    {
        using Computer pc = new();
        string prefix = pc.Server.Place.Length == 0 ? string.Empty : pc.Server.Place + "/";
        pc.Server.EditOutside(all => all[IgnoreRules.FileName] = $"# what stays\n*.iso\n{prefix}Cache/\n");
        pc.Server.Edit(all => (all["a.txt"], all["Project/b.txt"], all["Project/old.iso"]) = ("a", "b", "there already"));
        await pc.OpenAllAsync();
        Harness.Equal("there already", pc.Folder.Files["Project/old.iso"].Contents, "what was on the server already");

        pc.Folder.Write("disc.iso", "large");
        pc.Folder.Write("Project/disc.iso", "large");
        pc.Folder.MakeFolder("Cache");
        pc.Folder.Write("Cache/x.txt", "x");
        pc.Folder.Write("c.txt", "c");
        pc.Folder.Write("Project/old.iso", "changed");
        Harness.Check((await pc.SyncAsync()).IsComplete, "nothing to wait for");
        string[] sent = ["Project = folder", "Project/b.txt = b", "Project/old.iso = changed", "a.txt = a", "c.txt = c"];
        Harness.Same(sent, Without(pc.Server.Shown), "the server");

        // Somebody else sends something of the same name, which must not replace what is here.
        pc.Server.Edit(all => (all["disc.iso"], all["Cache/y.txt"]) = ("theirs", "y"));
        await pc.SyncAsync();
        Harness.Equal("large", pc.Folder.Files["disc.iso"].Contents, "the file that is left out");
        Harness.Equal("x", pc.Folder.Files["Cache/x.txt"].Contents, "a file in the folder that is left out");
        Harness.Equal("theirs", pc.Server.Contents["disc.iso"], "the other file on the server");

        // The folder around one goes away on the server. What is left out is all that remains of it.
        pc.Server.Edit(all => all.Keys.Where(path => path.StartsWith("Project", StringComparison.Ordinal)).ToList().ForEach(path => all.Remove(path)));
        await pc.SyncAsync();
        Harness.Equal("large", pc.Folder.Files["Project/disc.iso"].Contents, "a file that is left out of a folder deleted on the server");
        Harness.Check(!pc.Folder.Exists("Project/b.txt"), "the rest of that folder to be gone");
        Harness.Check(!pc.Server.Contents.ContainsKey("Project/disc.iso"), "it not to be sent now either");

        static IEnumerable<string> Without(IEnumerable<string> shown) => shown.Where(line => !line.StartsWith(IgnoreRules.FileName, StringComparison.Ordinal));
    }

    private static async Task ReadsListFromHere()
    {
        using Computer pc = new();

        // In a part of a library the file does not count, because it belongs at the top.
        bool isTop = pc.Server.Place.Length == 0;
        pc.Folder.Write(IgnoreRules.FileName, "*.iso");
        pc.Folder.Write("disc.iso", "large");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Equal(!isTop, pc.Server.Contents.ContainsKey("disc.iso"), "whether the file was sent");
        Harness.Check(pc.Server.Contents.ContainsKey(IgnoreRules.FileName), "the list itself to be sent");
    }

    private static async Task HoldsManyRemovals()
    {
        using Computer pc = await WithManyFilesAsync();
        pc.Server.Edit(all => RemoveAll(all, "Many"));
        pc.Server.Edit(all => all["new.txt"] = "n");
        SyncResult result = await RoundsAsync(pc);
        Harness.Equal(LibrarySync.MostDeletions + 1, result.HeldRemovals, "deletions held");
        Harness.Check(!result.IsComplete, "it not to count as done");
        Harness.Check(pc.Folder.Files.Count == LibrarySync.MostDeletions + 3 && pc.Folder.Exists("new.txt"), "everything still here, and what is new too");
        Harness.Equal(0, pc.Server.Saves, "saves, which would bring the files back on the server");

        // Also after a restart it is not forgotten that nobody agreed.
        pc.Restart();
        Harness.Equal(LibrarySync.MostDeletions + 1, (await RoundsAsync(pc)).HeldRemovals, "deletions held after a restart");
        pc.Sync.AllowRemovals();
        Harness.Check((await RoundsAsync(pc)).IsComplete, "it to be done once someone agreed");
        await pc.CheckSameAsync();
        Harness.Same(["keep.txt = k", "new.txt = n"], pc.Folder.Shown, "what is left here");
    }

    private static async Task KeepsWhatServerDeleted()
    {
        using Computer pc = await WithManyFilesAsync();
        pc.Server.Edit(all => RemoveAll(all, "Many"));
        Harness.Check((await RoundsAsync(pc)).HeldRemovals > 0, "the deletions to be held");
        await pc.Sync.KeepRemovedAsync();
        SyncResult result = await RoundsAsync(pc);

        for (int i = 0; i < 10 && !result.IsComplete; i++)
        {
            result = await RoundsAsync(pc);
        }

        Harness.Check(result is { IsComplete: true, HeldRemovals: 0 }, $"it to be done, not {result}");
        await pc.CheckSameAsync();
        Harness.Equal(LibrarySync.MostDeletions + 2, pc.Server.Contents.Values.OfType<string>().Count(), "files on the server again");
    }

    private static async Task AsksBeforeEmptyingHere()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("b.txt", "b"));
        pc.Server.Edit(all => all.Clear());
        SyncResult result = await RoundsAsync(pc);
        Harness.Equal(2, result.HeldRemovals, "deletions held although there are few");
        Harness.Same(["F = folder", "F/a.txt = a", "b.txt = b"], pc.Folder.Shown, "this computer");
        pc.Server.Edit(all => all["new.txt"] = "n");
        Harness.Equal(2, (await RoundsAsync(pc)).HeldRemovals, "deletions held once there is a file again");
        pc.Restart();
        Harness.Equal(2, (await RoundsAsync(pc)).HeldRemovals, "deletions held after a restart");
        await pc.Sync.KeepRemovedAsync();
        await RoundsAsync(pc);
        Harness.Check((await RoundsAsync(pc)).IsComplete, "it to be done");
        Harness.Same(["F = folder", "F/a.txt = a", "b.txt = b", "new.txt = n"], pc.Server.Shown, "the server");
    }

    private static async Task AsksBeforeEmptyingThere()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("b.txt", "b"));
        pc.Folder.Delete("F");
        pc.Folder.Delete("b.txt");
        Harness.Equal(2, (await RoundsAsync(pc)).HeldDeletions, "deletions held although there are few");
        Harness.Same(["F = folder", "F/a.txt = a", "b.txt = b"], pc.Server.Shown, "the server");

        // Something new comes in, as it soon does on a desktop. That is no answer.
        pc.Folder.Write("new.txt", "n");
        Harness.Equal(2, (await RoundsAsync(pc)).HeldDeletions, "deletions held once there is a file again");
        pc.Restart();
        Harness.Equal(2, (await RoundsAsync(pc)).HeldDeletions, "deletions held after a restart");

        // Nor is a moment in which another folder cannot be read.
        pc.Folder.MakeFolder("G");
        await RoundsAsync(pc);
        pc.Folder.Unlistable.Add("G");
        await RoundsAsync(pc);
        pc.Folder.Unlistable.Clear();
        Harness.Equal(2, (await RoundsAsync(pc)).HeldDeletions, "deletions held once everything can be read again");
        await pc.Sync.UndoDeletionsAsync();
        await RoundsAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["F = folder", "F/a.txt = a", "G = folder", "b.txt = b", "new.txt = n"], pc.Folder.Shown, "this computer");
    }

    private static async Task AsksBeforeDeletingMostThere()
    {
        // Up to half goes without a question, and so do 19 files out of a folder that hardly has more.
        await DeletesAsync(of: 40, delete: 20, isAsked: false);
        await DeletesAsync(of: 40, delete: 21, isAsked: true);
        await DeletesAsync(of: 22, delete: 19, isAsked: false);
        await DeletesAsync(of: 22, delete: 20, isAsked: true);

        static async Task DeletesAsync(int of, int delete, bool isAsked)
        {
            using Computer pc = await WithNumberedFilesAsync(of);
            DeleteNumbered(pc, 0, delete);
            SyncResult result = await RoundsAsync(pc);
            Harness.Equal(isAsked, result.HeldDeletions > 0, $"whether deleting {delete} of {of} files is asked about");
            Harness.Equal(isAsked ? of : of - delete, pc.Server.Contents.Count, "files on the server then");

            if (isAsked)
            {
                pc.Sync.AllowDeletions();
                await RoundsAsync(pc);
                Harness.Equal(of - delete, pc.Server.Contents.Count, "files on the server once someone agreed");
            }
        }
    }

    /// <summary>What was deleted a moment ago counts too, and what was deleted long ago does not.</summary>
    private static async Task AsksBeforeDeletingMostInSteps()
    {
        using Computer pc = await WithNumberedFilesAsync(60);
        DeleteNumbered(pc, 0, 15);
        await RoundsAsync(pc);
        DeleteNumbered(pc, 15, 15);
        await RoundsAsync(pc);
        Harness.Equal(30, pc.Server.Contents.Count, "files on the server after half of them were deleted");
        DeleteNumbered(pc, 30, 1);
        Harness.Equal(1, (await RoundsAsync(pc)).HeldDeletions, "deletions held once it is more than half");
        await pc.Sync.UndoDeletionsAsync();
        await RoundsAsync(pc);

        pc.Wait(TimeSpan.FromMinutes(11));
        DeleteNumbered(pc, 30, 15);
        Harness.Equal(0, (await RoundsAsync(pc)).HeldDeletions, "deletions held a while later, when it is half of what is left");
        Harness.Equal(15, pc.Server.Contents.Count, "files on the server at last");
    }

    private static async Task AsksBeforeDeletingMostHere()
    {
        using Computer pc = await WithNumberedFilesAsync(40);
        pc.Server.Edit(all => Remove(all, 0, 20));
        Harness.Equal(0, (await RoundsAsync(pc)).HeldRemovals, "deletions held when it is half");
        Harness.Equal(20, pc.Folder.Files.Count, "files here then");
        pc.Server.Edit(all => Remove(all, 20, 1));
        Harness.Equal(1, (await RoundsAsync(pc)).HeldRemovals, "deletions held once it is more than half");
        Harness.Equal(20, pc.Folder.Files.Count, "files here while someone is asked");
        pc.Sync.AllowRemovals();
        Harness.Check((await RoundsAsync(pc)).IsComplete, "it to be done once someone agreed");
        await pc.CheckSameAsync();
        Harness.Equal(19, pc.Folder.Files.Count, "files here at last");

        static void Remove(SortedDictionary<string, string?> all, int first, int count) =>
            Enumerable.Range(first, count).ToList().ForEach(i => all.Remove($"{i}.txt"));
    }

    private static Task<Computer> WithNumberedFilesAsync(int count) =>
        WithFilesAsync([.. Enumerable.Range(0, count).Select(i => ($"{i}.txt", $"{i}"))]);

    private static void DeleteNumbered(Computer pc, int first, int count) =>
        Enumerable.Range(first, count).ToList().ForEach(i => pc.Folder.Delete($"{i}.txt"));

    /// <summary>As when OneDrive takes over the person's documents and moves them, at the worst moment.</summary>
    private static async Task StopsWhenMovedByTheSystem()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("b.txt", "b"), ("c.txt", "c"));
        pc.Folder.Write("new.txt", "n");
        pc.Server.BeforeNextBlock = () =>
        {
            pc.Real.IsStillUsual = false;
            pc.Folder.Delete("a.txt");
        };
        await Harness.FailsAsync<FolderLostException>(() => RoundsAsync(pc), "a round in which the folder's files are moved away");
        Harness.Check(pc.Server.Shown.Contains("a.txt = a"), "what was moved away to be on the server still");
    }

    /// <summary>As when the disk it is on is not connected.</summary>
    private static async Task StopsWhileMissing()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("b.txt", "b"));
        string away = pc.Real.FullPath + " away";
        Directory.Move(pc.Real.FullPath, away);
        pc.Server.Edit(all => (all["b.txt"], all["c.txt"]) = ("b2", "c"));
        await Harness.FailsAsync<IOException>(() => RoundsAsync(pc), "a round without the folder");
        Harness.Check(!pc.OrdinaryFolder.IsIntact && !Directory.Exists(pc.Real.FullPath), "no folder to be made in its place");
        Harness.Equal(0, pc.Server.Saves, "saves");
        Directory.Move(away, pc.Real.FullPath);
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Same(["F = folder", "F/a.txt = a", "b.txt = b2", "c.txt = c"], pc.Server.Shown, "the server");
    }

    /// <summary>
    /// A new empty folder, or an older copy from a backup, says nothing about what someone deleted or changed.
    /// </summary>
    private static async Task LeavesReplacedFolder()
    {
        foreach (bool isCopy in new[] { false, true })
        {
            using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("b.txt", "b"));
            Directory.Move(pc.Real.FullPath, pc.Real.FullPath + " away");
            Directory.CreateDirectory(pc.Real.FullPath);

            if (isCopy)
            {
                pc.Folder.MakeFolder("F");
                pc.Folder.Write("F/a.txt", "older");
                pc.Folder.Write("b.txt", "b");
            }

            string[] before = [.. pc.Folder.Shown];
            await Harness.FailsAsync<FolderLostException>(() => RoundsAsync(pc), "a round with another folder");
            pc.Server.Edit(all => all["c.txt"] = "c");
            await Harness.FailsAsync<FolderLostException>(() => RoundsAsync(pc), "a round after a change on the server");
            Harness.Same(before, pc.Folder.Shown, "the folder in its place");
            Harness.Same(["F = folder", "F/a.txt = a", "b.txt = b", "c.txt = c"], pc.Server.Shown, "the server");
        }
    }

    private static async Task StopsAtFullDisk()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("b.txt", "b"));
        pc.Real.FreeSpace = FileDownloads.RoomKept;
        pc.Server.Edit(all => (all["a.txt"], all["new.txt"]) = ("a2", "n"));
        pc.Folder.Write("b.txt", "b2");
        SyncResult result = await RoundsAsync(pc);
        Harness.Check(result is { IsComplete: false, Coming: > 0 } && pc.OrdinaryFolder.Downloads.IsShortOfRoom, $"it to wait for room, not {result}");
        Harness.Same(["a.txt = a", "b.txt = b2"], pc.Folder.Shown, "this computer, with the old version still whole");
        Harness.Equal("b2", pc.Server.Contents["b.txt"], "a change here, which needs no room");
        pc.Real.FreeSpace = long.MaxValue;
        await pc.SyncUntilCompleteAsync([]);
        Harness.Check(!pc.OrdinaryFolder.Downloads.IsShortOfRoom, "the trouble to be over");
        await pc.CheckSameAsync();
    }

    private static async Task ClearsCutShortDownloads()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"));
        pc.Server.Edit(all => (all["F/b.txt"], all["F/c.txt"]) = ("b", "c"));
        await pc.OrdinaryFolder.RunAsync();
        await pc.OrdinaryFolder.Downloads.WhenIdleAsync();
        string[] waiting = [.. pc.Real.Downloads];
        Harness.Equal(2, waiting.Length, "downloads that wait to be put in place");

        // The app stops without having tidied up, and somebody has a file of their own with almost such a name.
        string[] copies = [.. waiting.Select(path => pc.Real.Real(path) + " copy")];
        waiting.Zip(copies).ToList().ForEach(pair => File.Copy(pc.Real.Real(pair.First), pair.Second));
        pc.Restart();
        waiting.Zip(copies).ToList().ForEach(pair => File.Move(pair.Second, Path.Combine(pc.Real.FullPath, pair.First)));
        pc.Folder.Write("~seafile-notes.txt", "mine");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["~seafile-notes.txt"], pc.Real.Downloads, "files with such a name, of which one is somebody's own");
        Harness.Equal("mine", pc.Server.Contents["~seafile-notes.txt"], "that file on the server");
        pc.Folder.Delete("~seafile-notes.txt");
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
    }

    /// <summary>
    /// Another name is a change to the disk, also when the file has its old one again. What is in it tells that nothing
    /// changed, but not while a program keeps others from reading it. Then it stays, on both sides.
    /// </summary>
    private static async Task KeepsWhatCannotBeCompared()
    {
        foreach (bool isOpen in new[] { false, true })
        {
            using Computer pc = await WithFilesAsync(("a.txt", "a"), ("b.txt", "b"));
            pc.Folder.MoveTo("a.txt", "A.txt");
            pc.Folder.MoveTo("A.txt", "a.txt");
            pc.Server.Edit(all => all.Remove("a.txt"));

            if (isOpen)
            {
                pc.Folder.InUse.Add("a.txt");
            }

            await pc.SyncAsync();
            pc.Folder.InUse.Clear();
            await pc.SyncUntilCompleteAsync([]);
            await pc.CheckSameAsync();
            Harness.Same(isOpen ? ["a.txt = a", "b.txt = b"] : ["b.txt = b"], pc.Server.Shown, $"the server, with the file {(isOpen ? "open" : "closed")}");
        }
    }

    private static async Task RefusesDamagedDownload()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Server.DamagesBlocks = true;
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"]) = ("a2", "b"));
        SyncResult result = await RoundsAsync(pc);
        Harness.Equal(2, result.Coming, "files that are still wanted");
        Harness.Equal(2, pc.OrdinaryFolder.Downloads.Failed, "files that could not be had");
        Harness.Same(["a.txt = a"], pc.Folder.Shown, "this computer");
        Harness.Equal(0, pc.Server.Saves, "saves");
        pc.Server.DamagesBlocks = false;
        await RoundsAsync(pc);
        Harness.Same(["a.txt = a"], pc.Folder.Shown, "this computer, before it is tried again");
        pc.Wait(TimeSpan.FromMinutes(11));
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
    }

    /// <summary>With nothing else arriving, only the failed file itself can bring about the round that tries it again.</summary>
    private static async Task AsksForAnotherRoundOnce()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Server.DamagesBlocks = true;
        pc.Server.Edit(all => all["b.txt"] = "b");
        int asked = 0;
        pc.OrdinaryFolder.Downloads.Arrived += () => asked++;

        for (int round = 1; round <= 5; round++)
        {
            // In between, the server is in trouble for a while, but only once files are asked for.
            bool isInTrouble = round is 2 or 3;
            bool wasInTrouble = false;
            pc.Server.BeforeContents = () => wasInTrouble = pc.Server.IsOffline = isInTrouble;
            await pc.SyncOnceAsync();
            await pc.OrdinaryFolder.Downloads.WhenIdleAsync();
            pc.Server.IsOffline = false;
            Harness.Equal(isInTrouble, wasInTrouble, $"trouble in round {round}");
            Harness.Equal(1, asked, $"rounds asked for after round {round}");
        }

        Harness.Equal(1, pc.OrdinaryFolder.Downloads.Failed, "files that are left alone");
    }

    private static async Task DownloadsIntoFolderMadeAgain()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("b.txt", "b"));
        pc.Server.Edit(all => all["F/new.txt"] = "n");
        pc.Server.BeforeContents = () =>
        {
            // The folder goes away once a part of the file could be in it.
            if (pc.Real.Downloads.Count > 0)
            {
                pc.Server.BeforeContents = null;
                pc.Folder.Delete("F");
                pc.Folder.MakeFolder("F");
                pc.Folder.Write("F/a.txt", "a");
            }
        };
        await RoundsAsync(pc);
        Harness.Check(pc.Server.BeforeContents is null, "the folder to have been made again during the download");
        Harness.Equal(0, pc.OrdinaryFolder.Downloads.Failed, "files that are left alone for a while");
        pc.Server.BeforeContents = null;
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["F = folder", "F/a.txt = a", "F/new.txt = n", "b.txt = b"], pc.Folder.Shown, "this computer");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsChangeBeforeReplacing()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Server.Edit(all => all["a.txt"] = "theirs");
        pc.Folder.BeforeChange = () =>
        {
            pc.Folder.BeforeChange = null;
            pc.Folder.Write("a.txt", "mine");
        };
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Same(["mine", "theirs"], pc.Server.Contents.Values.OfType<string>().Order(StringComparer.Ordinal), "both versions");
    }

    private static async Task FollowsHardLinks()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Real.LinkAnother("a.txt", "b.txt");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["a.txt = a", "b.txt = a"], pc.Server.Shown, "the server");

        for (int i = 0; i < 3; i++)
        {
            int saves = pc.Server.Saves;
            Harness.Check((await pc.SyncAsync()).IsComplete, "nothing left to do");
            Harness.Equal(saves, pc.Server.Saves, "saves without a change");
        }

        pc.Folder.Write("a.txt", "changed");
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Same(["a.txt = changed", "b.txt = changed"], pc.Server.Shown, "the server after a change");
        pc.Folder.Delete("a.txt");
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Same(["b.txt = changed"], pc.Server.Shown, "the server after one name was deleted");
    }

    private static async Task NeverWritesThroughLinks()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Folder.MakeLink("My Music");
        pc.Server.Edit(all => (all["My Music/private.txt"], all["My Music/Deep/new.mp3"], all["b.txt"]) = ("theirs", "new", "b"));
        await pc.SyncAsync();
        pc.Server.Edit(all => RemoveAll(all, "My Music"));
        Harness.Check((await pc.SyncAsync()).IsComplete, "nothing to wait for");
        string elsewhere = Path.Combine(Path.GetDirectoryName(pc.Real.FullPath)!, "Elsewhere");
        Harness.Same(["private.txt"], Directory.GetFileSystemEntries(elsewhere).Select(Path.GetFileName), "what the link leads to");
        Harness.Equal("private", File.ReadAllText(Path.Combine(elsewhere, "private.txt")), "the file there");
        Harness.Same(["a.txt = a", "b.txt = b"], pc.Server.Shown, "the server");
    }

    private static async Task ProtectsNewVersion()
    {
        using Computer pc = await WithFilesAsync(("plan.docx", "1"));
        pc.Server.Locked.Add("plan.docx");
        await pc.CheckAsync();
        Harness.Check(pc.Real.IsReadOnly("plan.docx"), "the file to be protected");
        pc.Server.Locked.Clear();
        pc.Server.Edit(all => all["plan.docx"] = "2");
        pc.Server.Locked.Add("plan.docx");
        await pc.CheckAsync();
        Harness.Equal("2", pc.Folder.Files["plan.docx"].Contents, "the new version");
        Harness.Check(pc.Real.IsReadOnly("plan.docx"), "the new version to be protected too");
        Harness.Equal(0, pc.Server.Saves, "saves because of the protection");
        pc.Server.Locked.Clear();
        await pc.CheckAsync();
        Harness.Check(!pc.Real.IsReadOnly("plan.docx"), "it to be free again");
        Harness.Equal(0, pc.Server.Saves, "saves because it ended");
    }

    private static async Task SendsNoContentsForNames()
    {
        using Computer pc = await WithFilesAsync(("Pictures/a.jpg", "a picture"), ("Pictures/b.jpg", "another"), ("c.txt", "c"));
        long before = pc.Server.BytesReceived;
        int downloads = CountDownloads(pc);
        pc.Folder.MoveTo("Pictures", "Photos");
        pc.Folder.MoveTo("Photos/a.jpg", "Photos/first.jpg");
        pc.Folder.SetDate("c.txt", 1_650_000_000);
        await pc.SyncUntilCompleteAsync([]);
        pc.Server.Edit(all => RandomChanges.Move(all, "Photos", "Album"));
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Equal(before, pc.Server.BytesReceived, "bytes sent");
        Harness.Equal(downloads, CountDownloads(pc), "downloads");
        Harness.Same(["Album = folder", "Album/b.jpg = another", "Album/first.jpg = a picture", "c.txt = c"], pc.Server.Shown, "the server");
    }

    private static async Task RestsAfterRestart()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("b.txt", "b"));
        long before = pc.Server.BytesReceived;
        int downloads = CountDownloads(pc);
        pc.Restart();
        Harness.Check((await pc.SyncAsync()) is { IsComplete: true, Received: 0, Saved: 0 }, "nothing to do");
        Harness.Equal(before, pc.Server.BytesReceived, "bytes sent");
        Harness.Equal(downloads, CountDownloads(pc), "downloads");
        Harness.Equal(0, pc.Server.Saves, "saves");
    }

    private static async Task LeavesSurroundings()
    {
        using Computer pc = new();
        string beside = pc.Server.Place + " too/x.txt";
        pc.Server.EditOutside(all => (all["top.txt"], all[beside], all["Work/other.txt"]) = ("top", "x", "o"));
        string[] before = [.. pc.Server.ShownOutside];
        pc.Server.Edit(all => (all["F/a.txt"], all["b.txt"]) = ("a", "b"));
        await pc.OpenAllAsync();
        Harness.Same(["F = folder", "F/a.txt = a", "b.txt = b"], pc.Folder.Shown, "only the folder itself here");
        pc.Folder.Write("c.txt", "c");
        pc.Folder.Delete("F");
        pc.Folder.MoveTo("b.txt", "top.txt");
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Same(before, pc.Server.ShownOutside, "what is around it");
    }

    private static async Task StopsWithoutCloudFolder()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("b.txt", "b"));
        string renamed = pc.Server.Place + " renamed";
        pc.Folder.Write("b.txt", "mine");
        pc.Server.EditOutside(all => RandomChanges.Move(all, pc.Server.Place, renamed));
        await Harness.FailsAsync<CloudFolderGoneException>(() => RoundsAsync(pc), "a round without the folder on the server");
        Harness.Same(["F = folder", "F/a.txt = a", "b.txt = mine"], pc.Folder.Shown, "this computer");
        Harness.Equal(0, pc.Server.Saves, "saves");
        pc.Server.EditOutside(all => RandomChanges.Move(all, renamed, pc.Server.Place));
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Equal("mine", pc.Server.Contents["b.txt"], "the change made meanwhile");
    }

    private static async Task KeepsChangesAround()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Folder.Write("a.txt", "a2");
        pc.Server.BeforeNextSave = () => pc.Server.EditOutside(all => all["Work/quick.txt"] = "q");
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Equal("a2", pc.Server.Contents["a.txt"], "the change here");
        Harness.Check(pc.Server.ShownOutside.Contains("Work/quick.txt = q"), "the change around it to stay");
    }

    private static async Task<Computer> WithFilesAsync(params (string Path, string Contents)[] files)
    {
        Computer pc = new();
        pc.Server.Edit(all => files.ToList().ForEach(file => all[file.Path] = file.Contents));
        await pc.OpenAllAsync();
        return pc;
    }

    /// <summary>One file more than may be deleted without asking, and one beside them.</summary>
    private static Task<Computer> WithManyFilesAsync() =>
        WithFilesAsync([("keep.txt", "k"), .. Enumerable.Range(0, LibrarySync.MostDeletions + 1).Select(i => ($"Many/{i}.txt", $"{i}"))]);

    /// <summary>Rounds until nothing more arrives, without anyone agreeing to anything.</summary>
    private static async Task<SyncResult> RoundsAsync(Computer pc)
    {
        int coming = int.MaxValue;

        while (true)
        {
            pc.Sync.Notice(null);
            SyncResult result = await pc.OrdinaryFolder.RunAsync();
            await pc.OrdinaryFolder.Downloads.WhenIdleAsync();

            if (result.Coming == 0 || result.Coming >= coming)
            {
                return result;
            }

            coming = result.Coming;
        }
    }

    private static void RemoveAll(SortedDictionary<string, string?> all, string folder) =>
        all.Keys.Where(path => path == folder || path.StartsWith(folder + "/", StringComparison.Ordinal)).ToList().ForEach(path => all.Remove(path));

    private static int CountDownloads(Computer pc) => pc.Server.BlocksGiven;
}

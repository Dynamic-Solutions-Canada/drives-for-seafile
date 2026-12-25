using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>Keeping a folder on this computer and a library the same, with changes on both sides.</summary>
internal static class SyncTests
{
    /// <summary>How many failed searches are told in full.</summary>
    private const int MostShown = 2;

    public static readonly (string, Func<Task>)[] All =
    [
        ("every kind of change here reaches the server", SendsEveryChange),
        ("every kind of change on the server is made here", ReceivesEveryChange),
        ("changes to different files on both sides all stay", KeepsIndependentChanges),
        ("a file changed on both sides is kept twice", KeepsBothCopies),
        ("a file added on both sides is kept twice, unless it is the same", KeepsBothAdditions),
        ("a file deleted on one side and changed on the other stays", KeepsChangedOverDeleted),
        ("a folder deleted here keeps what was added to it on the server", KeepsAdditionsInDeletedFolder),
        ("a folder deleted on the server keeps what was changed in it here", KeepsChangesInDeletedFolder),
        ("a folder renamed on the server takes changes made in it here along", FollowsRenamedFolder),
        ("a folder moved here takes additions made to it on the server along", MovesFolderWithAdditions),
        ("a folder that was never opened can be moved", MovesUnopenedFolder),
        ("a folder that is gone without having been opened comes back", PutsBackUnopenedFolder),
        ("a file saved the way Word does it is a change, not a deletion", RecognisesReplacedFile),
        ("a changed file is not mixed up with one that got its name elsewhere", KeepsFilesApart),
        ("names swapped on either side end up swapped on both", SwapsNames),
        ("different things moved to the same name on both sides both stay", SettlesCrossedMoves),
        ("folders moved into each other on both sides end up somewhere", SettlesFoldersMovedIntoEachOther),
        ("a folder named like a file on the server is kept once", KeepsFolderNamedLikeFile),
        ("the second copy of an open file is renamed once it is closed", RenamesCopyLater),
        ("a second copy can take the name of a deleted one that is still open here", ReplacesOldCopy),
        ("what cannot be shown here is not taken for deleted", KeepsRefusedItems),
        ("a file that cannot be read holds nothing else up", PassesOverUnreadableFile),
        ("a file that is open is saved once it is closed", WaitsForOpenFile),
        ("deleting very much waits for someone to agree", HoldsLargeDeletion),
        ("a held deletion can be taken back", UndoesLargeDeletion),
        ("a large deletion is judged once it is over", WaitsForWholeDeletion),
        ("small deletions add up for a while", AddsUpDeletions),
        ("a program that never stops deleting holds nothing up", GoesOnDespiteDeletions),
        ("what takes the place of held files waits for them", WaitsForHeldPlace),
        ("a folder nobody opened is deleted when someone meant it", DeletesUnopenedFolder),
        ("rounds wait while a folder moves to another library", WaitsForMove),
        ("changes to a file someone else has locked wait and hold nothing up", WaitsForLock),
        ("a file changed here and by the person who had it locked is kept twice", KeepsBothAfterLock),
        ("changes in a folder that may only be read hold nothing up", LeavesReadOnlyFolder),
        ("a refusal nobody announced holds nothing else up", LearnsFromRefusal),
        ("links are not followed, sent or taken for deletions", LeavesLinksAlone),
        ("temporary files and those of one computer stay here", LeavesOutTemporaryFiles),
        ("a file whose name cannot be sent outlives its folder", KeepsUnsendableFile),
        ("names that cannot be shown here are not lost", KeepsHiddenNames),
        ("losing the connection just after saving does no harm", SurvivesLostAnswer),
        ("someone who may only read changes nothing", ReaderSendsNothing),
        ("losing the remembered state deletes nothing", SurvivesLostState),
        ("a large copy is saved in portions", SavesInPortions),
        ("random changes on both sides lose nothing and end up the same", SurvivesRandomChanges),
        ("the same with files in use, restarts and lost connections", SurvivesTrouble),
        ("random changes at every moment of a round lose nothing", SurvivesChangesAnytime),
    ];

    private static async Task SendsEveryChange()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"], all["Folder/c.txt"], all["Old/d.txt"]) = ("a", "b", "c", "d"));
        await pc.OpenAllAsync();
        pc.Folder.Write("a.txt", "a2");
        pc.Folder.Delete("b.txt");
        pc.Folder.MoveTo("Folder/c.txt", "c moved.txt");
        pc.Folder.Delete("Old");
        pc.Folder.MakeFolder("New");
        pc.Folder.MakeFolder("New/Empty");
        pc.Folder.Write("New/e.txt", "e");
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result.IsComplete, $"everything saved, not {result}");
        Harness.Equal(1, pc.Server.Saves, "saves");
        Harness.Same(["Folder = folder", "New = folder", "New/Empty = folder", "New/e.txt = e", "a.txt = a2", "c moved.txt = c"], pc.Server.Shown, "the server");
        Harness.Equal(
            "Added \"e.txt\".\nAdded directory \"New\" and 1 more directories.\nModified \"a.txt\".\nMoved \"c.txt\".\nDeleted \"b.txt\".\nRemoved directory \"Old\".".Replace("Moved \"c.txt\"", "Moved \"c moved.txt\"", StringComparison.Ordinal),
            pc.Server.LastDescription,
            "the history");
        await pc.CheckSameAsync();
        Harness.Equal(new SyncResult(0, 0, 0, 0, false), await pc.SyncAsync(), "the next round");
    }

    private static async Task ReceivesEveryChange()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"], all["Folder/c.txt"], all["Old/d.txt"], all["Closed/x.txt"]) = ("a", "b", "c", "d", "x"));
        await pc.OpenAllAsync("Folder", "Old");
        pc.Server.Edit(all =>
        {
            all["a.txt"] = "a2";
            all.Remove("b.txt");
            all.Remove("Folder/c.txt");
            all["c moved.txt"] = "c";
            all.Remove("Old");
            all.Remove("Old/d.txt");
            all["New/e.txt"] = "e";
            all["Closed/y.txt"] = "y";
        });
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result is { IsComplete: true, Saved: 0 }, $"nothing to save, not {result}");
        Harness.Equal(0, pc.Server.Saves, "saves");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsIndependentChanges()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/a.txt"], all["F/b.txt"], all["F/c.txt"]) = ("a", "b", "c"));
        await pc.OpenAllAsync();
        pc.Folder.Write("F/a.txt", "mine");
        pc.Folder.Write("F/new here.txt", "n1");
        pc.Server.Edit(all =>
        {
            all["F/b.txt"] = "theirs";
            all["F/new there.txt"] = "n2";
            all.Remove("F/c.txt");
        });
        await pc.SyncAsync();
        Harness.Same(["F = folder", "F/a.txt = mine", "F/b.txt = theirs", "F/new here.txt = n1", "F/new there.txt = n2"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsBothCopies()
    {
        using Computer pc = new();
        pc.Server.Edit(all => all["plan.docx"] = "old");
        await pc.OpenAllAsync();
        pc.Folder.Write("plan.docx", "mine");
        pc.Server.Edit(all => all["plan.docx"] = "theirs");
        await pc.SyncAsync();
        Harness.Same(["plan.docx = theirs", $"plan.docx (SFConflict Test PC {Computer.TimeInNames}).docx = mine"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsBothAdditions()
    {
        using Computer pc = new();
        await pc.OpenAllAsync();
        pc.Folder.Write("same.txt", "same");
        pc.Folder.Write("other.txt", "mine");
        pc.Folder.MakeFolder("Both");
        pc.Folder.Write("Both/mine.txt", "m");
        pc.Server.Edit(all => (all["same.txt"], all["other.txt"], all["Both/theirs.txt"]) = ("same", "theirs", "t"));
        await pc.SyncAsync();
        Harness.Same(
            ["Both = folder", "Both/mine.txt = m", "Both/theirs.txt = t", "other.txt = theirs", $"other.txt (SFConflict Test PC {Computer.TimeInNames}).txt = mine", "same.txt = same"],
            pc.Server.Shown,
            "the server");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsChangedOverDeleted()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"]) = ("a", "b"));
        await pc.OpenAllAsync();
        pc.Folder.Delete("a.txt");
        pc.Folder.Write("b.txt", "mine");
        pc.Server.Edit(all =>
        {
            all["a.txt"] = "theirs";
            all.Remove("b.txt");
        });
        await pc.SyncAsync();
        Harness.Same(["a.txt = theirs", "b.txt = mine"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsAdditionsInDeletedFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/a.txt"], all["F/Sub/b.txt"], all["Same/c.txt"]) = ("a", "b", "c"));
        await pc.OpenAllAsync();
        pc.Folder.Delete("F");
        pc.Folder.Delete("Same");
        pc.Server.Edit(all => all["F/Sub/new.txt"] = "n1");
        await pc.SyncAsync();
        Harness.Same(["F = folder", "F/Sub = folder", "F/Sub/new.txt = n1"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsChangesInDeletedFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/a.txt"], all["F/b.txt"], all["F/c.txt"]) = ("a", "b", "c"));
        await pc.OpenAllAsync();
        pc.Folder.Write("F/a.txt", "mine");
        pc.Folder.Write("F/new.txt", "new");
        pc.Folder.MoveTo("F/c.txt", "saved.txt");
        pc.Server.Edit(all => new[] { "F", "F/a.txt", "F/b.txt", "F/c.txt" }.ToList().ForEach(path => all.Remove(path)));
        await pc.SyncAsync();
        Harness.Same(["F = folder", "F/a.txt = mine", "F/new.txt = new", "saved.txt = c"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task FollowsRenamedFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/a.txt"], all["F/b.txt"]) = ("a", "b"));
        await pc.OpenAllAsync();
        pc.Folder.Write("F/a.txt", "mine");
        pc.Folder.Write("F/new.txt", "new");
        pc.Server.Edit(all =>
        {
            new[] { "F", "F/a.txt", "F/b.txt" }.ToList().ForEach(path => all.Remove(path));
            (all["G/a.txt"], all["G/b.txt"]) = ("a", "b");
        });
        await pc.SyncAsync();
        Harness.Same(["G = folder", "G/a.txt = mine", "G/b.txt = b", "G/new.txt = new"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task MovesFolderWithAdditions()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/a.txt"], all["F/Sub/b.txt"], all["Target/x.txt"]) = ("a", "b", "x"));
        await pc.OpenAllAsync();
        pc.Folder.MoveTo("F", "Target/G");
        pc.Folder.Write("Target/G/Sub/b.txt", "mine");
        pc.Server.Edit(all => all["F/theirs.txt"] = "t");
        await pc.SyncAsync();
        Harness.Same(
            ["Target = folder", "Target/G = folder", "Target/G/Sub = folder", "Target/G/Sub/b.txt = mine", "Target/G/a.txt = a", "Target/G/theirs.txt = t", "Target/x.txt = x"],
            pc.Server.Shown,
            "the server");
        await pc.CheckSameAsync();
    }

    private static async Task MovesUnopenedFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["Move me/Deep/a.txt"], all["To/x.txt"]) = ("a", "x"));
        await pc.OpenAllAsync("To");
        pc.Folder.MoveTo("Move me", "To/Moved");
        await pc.SyncAsync();
        Harness.Same(["To = folder", "To/Moved = folder", "To/Moved/Deep = folder", "To/Moved/Deep/a.txt = a", "To/x.txt = x"], pc.Server.Shown, "the server");
        Harness.Equal(0, pc.Server.BytesReceived, "contents sent");
        await pc.CheckSameAsync();
    }

    private static async Task PutsBackUnopenedFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["Gone/a.txt"], all["Seen/Unseen/b.txt"], all["Seen/c.txt"], all["Deleted/d.txt"]) = ("a", "b", "c", "d"));
        await pc.OpenAllAsync("Seen", "Deleted");
        IReadOnlyList<string> before = pc.Server.Shown;
        pc.Folder.Delete("Gone");
        pc.Folder.Delete("Seen");
        pc.Folder.Delete("Deleted");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(before.Where(item => !item.StartsWith("Deleted", StringComparison.Ordinal)), pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsFilesApart()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["Two/a"], all["Two/c"]) = ("a", "c"));
        await pc.OpenAllAsync();
        pc.Folder.MoveTo("Two/c", "a");
        pc.Folder.Write("Two/a", "a2");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["Two = folder", "Two/a = a2", "a = c"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task RecognisesReplacedFile()
    {
        using Computer pc = new();
        pc.Server.Edit(all => all["a.txt"] = "a");
        await pc.OpenAllAsync();
        pc.Folder.Replace("a.txt", "a2");
        await pc.SyncAsync();
        Harness.Equal("Modified \"a.txt\".", pc.Server.LastDescription, "the history");
        await pc.CheckSameAsync();
    }

    private static async Task SwapsNames()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"], all["One/1.txt"], all["Two/2.txt"]) = ("a", "b", "1", "2"));
        await pc.OpenAllAsync();
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"]) = ("b", "a"));
        await pc.SyncAsync();
        await pc.CheckSameAsync();
        pc.Folder.MoveTo("One", "Three");
        pc.Folder.MoveTo("Two", "One");
        pc.Folder.MoveTo("Three", "Two");
        await pc.SyncAsync();
        Harness.Same(["One = folder", "One/2.txt = 2", "Two = folder", "Two/1.txt = 1", "a.txt = b", "b.txt = a"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task SettlesCrossedMoves()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["One/Deep/a.txt"], all["One/Deep/b.txt"], all["Two/Deep/c.txt"], all["Two/d.txt"]) = ("a", "b", "c", "d"));
        await pc.OpenAllAsync();
        pc.Folder.MoveTo("One/Deep/a.txt", "One/x");
        pc.Folder.MoveTo("Two/Deep", "y");
        pc.Server.Edit(all =>
        {
            RandomChanges.Move(all, "One/Deep", "One/x");
            RandomChanges.Move(all, "Two", "y");
        });
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(
            ["One = folder", "One/x = folder", $"One/x (SFConflict Test PC {Computer.TimeInNames}) = a", "One/x/b.txt = b", "y = folder", $"y (SFConflict Test PC {Computer.TimeInNames}) = folder", $"y (SFConflict Test PC {Computer.TimeInNames})/c.txt = c", "y/d.txt = d"],
            pc.Server.Shown,
            "the server");
        await pc.CheckSameAsync();
    }

    private static async Task SettlesFoldersMovedIntoEachOther()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["One/a.txt"], all["Two/Deep/b.txt"], all["c.txt"]) = ("a", "b", "c"));
        await pc.OpenAllAsync();
        pc.Folder.MoveTo("Two", "One/Two");
        pc.Folder.Write("One/Two/Deep/b.txt", "b2");
        pc.Server.Edit(all => RandomChanges.Move(all, "One", "Two/Deep/One"));
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["Two = folder", "Two/Deep = folder", "Two/Deep/One = folder", "Two/Deep/One/a.txt = a", "Two/Deep/b.txt = b2", "c.txt = c"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsFolderNamedLikeFile()
    {
        using Computer pc = new();
        pc.Server.Edit(all => all["From/a.txt"] = "a");
        await pc.OpenAllAsync();
        pc.Folder.MakeFolder("b");
        pc.Folder.MoveTo("From/a.txt", "b/b");
        pc.Folder.Write("b/b", "a2");
        pc.Server.Edit(all => RandomChanges.Move(all, "From/a.txt", "b"));
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["From = folder", "b = a2", $"b (SFConflict Test PC {Computer.TimeInNames}) = folder"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task RenamesCopyLater()
    {
        using Computer pc = new();
        pc.Server.Edit(all => all["plan.docx"] = "old");
        await pc.OpenAllAsync();
        pc.Folder.Write("plan.docx", "mine");
        pc.Folder.KeepsName.Add("plan.docx");
        pc.Server.Edit(all => all["plan.docx"] = "theirs");
        string[] saved = ["plan.docx = theirs", $"plan.docx (SFConflict Test PC {Computer.TimeInNames}).docx = mine"];

        for (int i = 0; i < 3; i++)
        {
            Harness.Check(!(await pc.SyncAsync()).IsComplete, "the new name to be waiting");
            Harness.Same(saved, pc.Server.Shown, "the server while the file is open");
        }

        Harness.Equal(1, pc.Server.Saves, "saves while the file is open");
        pc.Folder.Write("plan.docx", "mine 2");
        await pc.SyncAsync();
        pc.Folder.KeepsName.Clear();
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["plan.docx = theirs", $"plan.docx (SFConflict Test PC {Computer.TimeInNames}).docx = mine 2"], pc.Server.Shown, "the server once it is closed");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsRefusedItems()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/a.txt"], all["F/b.txt"]) = ("a", "b"));
        pc.Folder.Refused.Add("b.txt");
        await pc.OpenAllAsync();
        pc.Folder.Write("F/a.txt", "a2");
        Harness.Equal(1, (await pc.SyncAsync()).Waiting, "waiting items");
        Harness.Same(["F = folder", "F/a.txt = a2", "F/b.txt = b"], pc.Server.Shown, "the server");
        pc.Folder.Refused.Clear();
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
    }

    private static async Task PassesOverUnreadableFile()
    {
        using Computer pc = new();
        await pc.OpenAllAsync();
        pc.Folder.Write("a.txt", "a");
        pc.Folder.Write("b.txt", "b");
        pc.Folder.Unreadable.Add("a.txt");
        Harness.Equal(1, (await pc.SyncAsync()).Waiting, "waiting items");
        Harness.Same(["b.txt = b"], pc.Server.Shown, "the server");
        pc.Folder.Unreadable.Clear();
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
    }

    private static async Task ReplacesOldCopy()
    {
        using Computer pc = new();
        string copy = $"a (SFConflict Test PC {Computer.TimeInNames})";
        pc.Server.Edit(all => (all["a"], all[copy]) = ("old", "old copy"));
        await pc.OpenAllAsync();
        pc.Folder.Write("a", "mine");
        pc.Folder.InUse.Add(copy);
        pc.Server.Edit(all =>
        {
            all["a"] = "theirs";
            all.Remove(copy);
        });
        Harness.Check(!(await pc.SyncAsync()).IsComplete, "the deletion to be waiting");
        pc.Folder.InUse.Clear();
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["a = theirs", $"{copy} = mine"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task WaitsForOpenFile()
    {
        using Computer pc = new();
        await pc.OpenAllAsync();
        pc.Folder.Write("open.txt", "1");
        pc.Folder.Write("closed.txt", "2");
        pc.Folder.InUse.Add("open.txt");
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result is { IsComplete: false, Waiting: > 0 } && pc.Sync.HasWork, $"something to wait for, not {result}");
        Harness.Same(["closed.txt = 2"], pc.Server.Shown, "the server while the file is open");
        pc.Folder.InUse.Clear();
        Harness.Check((await pc.SyncAsync()).IsComplete && !pc.Sync.HasWork, "nothing left to do");
        await pc.CheckSameAsync();
    }

    private static async Task HoldsLargeDeletion()
    {
        using Computer pc = await WithLargeDeletionAsync();
        Harness.Equal(LibrarySync.MostDeletions + 3, pc.Server.Contents.Count, "items while the deletion is held");
        Harness.Equal("n", pc.Server.Contents["new.txt"], "a file added in the meantime");
        pc.Sync.AllowDeletions();
        Harness.Equal(0, (await pc.SyncAsync()).HeldDeletions, "held once agreed to");
        Harness.Same(["new.txt = n"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task UndoesLargeDeletion()
    {
        using Computer pc = await WithLargeDeletionAsync();
        await pc.Sync.UndoDeletionsAsync();
        Harness.Check((await pc.SyncAsync()).IsComplete, "nothing held any more");
        Harness.Equal(LibrarySync.MostDeletions + 3, pc.Server.Contents.Count, "items on the server");
        await pc.CheckSameAsync();
    }

    private static async Task WaitsForWholeDeletion()
    {
        const int count = LibrarySync.MostDeletions + 20;
        using Computer pc = await WithFilesAsync(count);

        for (int i = 0; i < count; i++)
        {
            pc.Delete($"Many/{i}.txt");

            if (i == count / 2)
            {
                SyncResult early = await pc.SyncAsync();
                Harness.Check(early is { Saved: 0, HeldDeletions: 0, IsComplete: false } && pc.Sync.HasWork, $"to wait in the middle of it, not {early}");
            }
        }

        pc.Wait(TimeSpan.FromSeconds(2));
        Harness.Check((await pc.SyncAsync()).HeldDeletions > 0, "it to be held once it is over");
        Harness.Equal(count + 1, pc.Server.Contents.Count, "items on the server");
    }

    private static async Task AddsUpDeletions()
    {
        const int half = (LibrarySync.MostDeletions / 2) + 1;
        using Computer pc = await WithFilesAsync(half * 4);

        async Task<bool> IsHeldAsync(int part)
        {
            Enumerable.Range(part * half, half).ToList().ForEach(i => pc.Delete($"Many/{i}.txt"));
            pc.Wait(TimeSpan.FromSeconds(5));
            return (await pc.SyncAsync()).HeldDeletions > 0;
        }

        Harness.Check(!await IsHeldAsync(0), "the first part to be saved");
        Harness.Check(await IsHeldAsync(1), "the second part to be held");
        pc.Sync.AllowDeletions();
        Harness.Equal(0, (await pc.SyncAsync()).HeldDeletions, "held once agreed to");
        Harness.Check(!await IsHeldAsync(2), "the third part to count from zero again");
        pc.Wait(TimeSpan.FromMinutes(11));
        Harness.Check(!await IsHeldAsync(3), "the fourth part to be saved, long after the third");
        await pc.CheckSameAsync();
    }

    private static async Task GoesOnDespiteDeletions()
    {
        using Computer pc = await WithFilesAsync(100);
        pc.Folder.Write("new.txt", "n");
        int rounds = 0;

        for (int i = 0; i < 100 && !pc.Server.Contents.ContainsKey("new.txt"); i++, rounds++)
        {
            pc.Delete($"Many/{i}.txt");
            pc.Wait(TimeSpan.FromSeconds(1));
            await pc.SyncAsync();
        }

        Harness.Check(rounds is > 30 and < 90, $"the new file to be saved after about a minute, not {rounds} seconds");
    }

    private static async Task WaitsForHeldPlace()
    {
        using Computer pc = await WithLargeDeletionAsync();
        pc.Folder.MakeFolder("Many");
        pc.Folder.Write("Many/0.txt", "other");
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result is { HeldDeletions: > 0, Waiting: > 0 }, $"the new folder to wait, not {result}");
        Harness.Equal(LibrarySync.MostDeletions + 3, pc.Server.Contents.Count, "items while the deletion is held");
        pc.Sync.AllowDeletions();
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["Many = folder", "Many/0.txt = other", "new.txt = n"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task DeletesUnopenedFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["Meant/a.txt"], all["Mistake/b.txt"], all["Later/c.txt"]) = ("a", "b", "c"));
        await pc.Folder.OpenAsync(pc.Sync, string.Empty);
        pc.Sync.MeanDeletion(pc.Folder.KeyOf("Meant"));
        pc.Sync.MeanDeletion(pc.Folder.KeyOf("Later"));
        await pc.Folder.OpenAsync(pc.Sync, "Later");
        pc.Folder.Delete("Meant");
        pc.Folder.Delete("Mistake");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["Later = folder", "Later/c.txt = c", "Mistake = folder", "Mistake/b.txt = b"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task WaitsForMove()
    {
        using Computer pc = new();
        pc.Server.Edit(all => all["Leaving/a.txt"] = "a");
        await pc.Folder.OpenAsync(pc.Sync, string.Empty);
        Task<SyncResult> round;

        using (await pc.Sync.HoldAsync(TimeSpan.Zero))
        {
            using IDisposable second = await pc.Sync.HoldAsync(TimeSpan.Zero);
            round = pc.SyncAsync();
            await Task.Delay(50);
            Harness.Check(!round.IsCompleted, "the round to wait");
            await pc.Folder.OpenAsync(pc.Sync, "Leaving");
            pc.Folder.Delete("Leaving");
        }

        Harness.Check((await round).IsComplete, "the round to go on");
        Harness.Same([], pc.Server.Shown, "the server");
    }

    private static async Task<Computer> WithFilesAsync(int count)
    {
        Computer pc = new();
        pc.Server.Edit(all => Enumerable.Range(0, count).ToList().ForEach(i => all[$"Many/{i}.txt"] = $"{i}"));
        await pc.OpenAllAsync();
        return pc;
    }

    private static async Task<Computer> WithLargeDeletionAsync()
    {
        Computer pc = await WithFilesAsync(LibrarySync.MostDeletions + 1);
        pc.Folder.Delete("Many");
        pc.Folder.Write("new.txt", "n");
        SyncResult result = await pc.SyncAsync();
        Harness.Equal(LibrarySync.MostDeletions + 1, result.HeldDeletions, "deletions held");
        return pc;
    }

    private static async Task WaitsForLock()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/edited.txt"], all["F/deleted.txt"], all["F/renamed.txt"], all["Gone/kept.txt"], all["Gone/other.txt"]) = ("1", "2", "3", "4", "5"));
        await pc.OpenAllAsync();
        string[] locked = ["F/edited.txt", "F/deleted.txt", "F/renamed.txt", "Gone/kept.txt"];
        pc.Server.Locked.UnionWith(locked);
        pc.Sync.Rules = new ChangeRules([.. locked.Select(path => new FileLock(path, IsMine: false))], []);
        pc.Folder.Write("F/edited.txt", "1 mine");
        pc.Folder.Delete("F/deleted.txt");
        pc.Folder.MoveTo("F/renamed.txt", "F/other name.txt");
        pc.Folder.Delete("Gone");
        pc.Folder.Write("F/new.txt", "n");

        for (int i = 0; i < 2; i++)
        {
            SyncResult result = await pc.SyncAsync();
            Harness.Check(result is { NotAllowed: 4, IsComplete: true }, $"four changes to be held back, not {result}");
            Harness.Check(!pc.Sync.HasWork, "no round until something changes");
            Harness.Same(
                ["F = folder", "F/deleted.txt = 2", "F/edited.txt = 1", "F/new.txt = n", "F/renamed.txt = 3", "Gone = folder", "Gone/kept.txt = 4", "Gone/other.txt = 5"],
                pc.Server.Shown,
                "the server while they are locked");
        }

        Harness.Equal(1, pc.Server.Saves, "saves");
        pc.Server.Locked.Clear();
        pc.Sync.Rules = ChangeRules.None;
        Harness.Check(pc.Sync.HasWork, "work once the locks are gone");
        Harness.Equal(0, (await pc.Sync.RunAsync()).NotAllowed, "changes held back");
        Harness.Same(["F = folder", "F/edited.txt = 1 mine", "F/new.txt = n", "F/other name.txt = 3"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task KeepsBothAfterLock()
    {
        using Computer pc = new();
        pc.Server.Edit(all => all["plan.docx"] = "old");
        await pc.OpenAllAsync();
        pc.Server.Locked.Add("plan.docx");
        pc.Sync.Rules = new ChangeRules([new FileLock("plan.docx", IsMine: false)], []);
        pc.Folder.Write("plan.docx", "mine");
        await pc.SyncAsync();
        pc.Server.Edit(all => all["plan.docx"] = "theirs");
        await pc.SyncAsync();
        Harness.Same(["plan.docx = theirs"], pc.Server.Shown, "the server while it is locked");
        pc.Server.Locked.Clear();
        pc.Sync.Rules = ChangeRules.None;
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["plan.docx = theirs", $"plan.docx (SFConflict Test PC {Computer.TimeInNames}).docx = mine"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task LeavesReadOnlyFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["Open/a.txt"], all["Fixed/b.txt"], all["Fixed/Deep/c.txt"], all["Fixed/Ours/d.txt"]) = ("a", "b", "c", "d"));
        await pc.OpenAllAsync();
        pc.Sync.Rules = new ChangeRules([], [new FolderRight("Fixed", CanWrite: false, IsPersonal: false), new FolderRight("Fixed/Ours", CanWrite: true, IsPersonal: false)]);
        pc.Server.ReadOnly.UnionWith(["Fixed/b.txt", "Fixed/new.txt", "Fixed/New", "Fixed/Deep"]);
        pc.Folder.Write("Fixed/b.txt", "b2");
        pc.Folder.Write("Fixed/new.txt", "n");
        pc.Folder.MakeFolder("Fixed/New");
        pc.Folder.Write("Fixed/New/x.txt", "x");
        pc.Folder.Delete("Fixed/Deep");
        pc.Folder.MoveTo("Open/a.txt", "Fixed/a.txt");
        pc.Folder.Write("Fixed/Ours/d.txt", "d2");
        pc.Folder.Write("Open/y.txt", "y");
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result is { NotAllowed: 6, IsComplete: true } && !pc.Sync.HasWork, $"six changes to be held back, not {result}");
        Harness.Same(
            ["Fixed = folder", "Fixed/Deep = folder", "Fixed/Deep/c.txt = c", "Fixed/Ours = folder", "Fixed/Ours/d.txt = d2", "Fixed/b.txt = b", "Open = folder", "Open/a.txt = a", "Open/y.txt = y"],
            pc.Server.Shown,
            "the server");
        pc.Server.ReadOnly.Clear();
        pc.Sync.Rules = ChangeRules.None;
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Equal("x", pc.Server.Contents["Fixed/New/x.txt"], "a file that had to wait");
    }

    private static async Task LearnsFromRefusal()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"], all["Fixed/c.txt"]) = ("a", "b", "c"));
        await pc.OpenAllAsync();
        pc.Server.Locked.Add("a.txt");
        pc.Server.ReadOnly.Add("Fixed");
        pc.Folder.Write("a.txt", "a2");
        pc.Folder.Write("b.txt", "b2");
        pc.Folder.Write("Fixed/c.txt", "c2");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["Fixed = folder", "Fixed/c.txt = c", "a.txt = a", "b.txt = b2"], pc.Server.Shown, "the server");
        Harness.Check(!pc.Sync.HasWork, "to leave it alone for a while");
        pc.Server.Locked.Clear();
        pc.Server.ReadOnly.Clear();
        pc.Wait(TimeSpan.FromMinutes(6));
        Harness.Check(pc.Sync.HasWork, "to try again later");
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
    }

    private static async Task LeavesLinksAlone()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["My Music/song.mp3"], all["a.txt"]) = ("song", "a"));
        await pc.OpenAllAsync();
        pc.Folder.Delete("My Music");
        pc.Folder.MakeLink("My Music");
        pc.Folder.MakeLink("My Pictures");
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result.IsComplete, $"nothing to do, not {result}");
        Harness.Equal(0, pc.Server.Saves, "saves");
        pc.Server.Edit(all => (all["My Music/new.mp3"], all["My Pictures/cat.jpg"], all["a.txt"]) = ("new", "cat", "a2"));
        result = await pc.SyncAsync();
        Harness.Check(result.IsComplete && !pc.Sync.HasWork, $"nothing to wait for because of a link, not {result}");
        Harness.Equal(0, pc.Server.Saves, "saves after a change on the server");
        Harness.Check(pc.Server.Contents.ContainsKey("My Music/song.mp3") && pc.Server.Contents.ContainsKey("My Pictures/cat.jpg"), "everything still on the server");
    }

    private static async Task LeavesOutTemporaryFiles()
    {
        using Computer pc = new();
        await pc.OpenAllAsync();
        pc.Folder.MakeFolder("F");

        foreach (string name in new[] { "desktop.ini", "Thumbs.db", "~$Report.docx", "~WRD0001.tmp", "Report.docx" })
        {
            pc.Folder.Write("F/" + name, name);
        }

        Harness.Check((await pc.SyncAsync()).IsComplete, "nothing left waiting");
        Harness.Same(["F = folder", "F/Report.docx = Report.docx"], pc.Server.Shown, "the server");
        pc.Server.Edit(all => new[] { "F", "F/Report.docx" }.ToList().ForEach(path => all.Remove(path)));
        await pc.SyncAsync();
        Harness.Check(pc.Server.Contents.Count == 0 && !pc.Folder.Exists("F"), "the folder to be gone with what was left in it");
    }

    private static async Task KeepsUnsendableFile()
    {
        using Computer pc = new();
        pc.Server.Edit(all => all["F/Report.docx"] = "r");
        await pc.OpenAllAsync();
        pc.Folder.Write("F/half \uD83D.txt", "mine");
        Harness.Check((await pc.SyncAsync()).IsComplete, "nothing left waiting");
        Harness.Same(["F = folder", "F/Report.docx = r"], pc.Server.Shown, "the server");
        pc.Server.Edit(all => new[] { "F", "F/Report.docx" }.ToList().ForEach(path => all.Remove(path)));
        await pc.SyncAsync();
        Harness.Check(pc.Folder.Exists("F/half \uD83D.txt") && !pc.Folder.Exists("F/Report.docx"), "only the file that was never sent to stay");
    }

    private static async Task KeepsHiddenNames()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/what?.txt"], all["F/desktop.ini"], all["F/a.txt"], all["G/a:b.txt"], all["G/c.txt"]) = ("q", "d", "a", "ab", "c"));
        await pc.OpenAllAsync();
        pc.Folder.Write("F/a.txt", "a2");
        pc.Folder.Delete("G/c.txt");
        pc.Folder.MoveTo("F", "H");
        await pc.SyncAsync();
        Harness.Same(["G = folder", "G/a:b.txt = ab", "H = folder", "H/a.txt = a2", "H/desktop.ini = d", "H/what?.txt = q"], pc.Server.Shown, "the server");
        pc.Folder.Delete("H");
        await pc.SyncAsync();
        Harness.Same(["G = folder", "G/a:b.txt = ab"], pc.Server.Shown, "after deleting the folder");
    }

    private static async Task SurvivesLostAnswer()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"], all["c.txt"]) = ("a", "b", "c"));
        await pc.OpenAllAsync();
        pc.Folder.Write("a.txt", "a2");
        pc.Folder.Delete("b.txt");
        pc.Folder.MoveTo("c.txt", "d.txt");
        pc.Folder.MakeFolder("F");
        pc.Folder.Write("F/new.txt", "n");
        pc.Server.LoseNextAnswer = true;
        await Harness.FailsAsync<SeafileException>(() => pc.SyncAsync(), "a lost connection");
        pc.Restart();
        Harness.Check((await pc.SyncAsync()).IsComplete, "everything in order");
        Harness.Equal(1, pc.Server.Saves, "saves");
        Harness.Same(["F = folder", "F/new.txt = n", "a.txt = a2", "d.txt = c"], pc.Server.Shown, "the server");
        await pc.CheckSameAsync();
    }

    private static async Task ReaderSendsNothing()
    {
        using Computer pc = new(mayWrite: false);
        pc.Server.Edit(all => all["a.txt"] = "a");
        await pc.OpenAllAsync();
        pc.Server.Edit(all => all["b.txt"] = "b");
        await pc.SyncAsync();
        Harness.Equal(0, pc.Server.Saves, "saves");
        Harness.Check(!pc.Sync.HasWork, "nothing to do");
        await pc.CheckSameAsync();
    }

    private static async Task SurvivesLostState()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/a.txt"], all["F/b.txt"], all["Closed/c.txt"]) = ("a", "b", "c"));
        await pc.OpenAllAsync("F");
        pc.Folder.Write("F/a.txt", "mine");
        pc.Folder.Write("new.txt", "new");
        pc.Server.Edit(all => all["F/b.txt"] = "theirs");
        pc.LoseState();
        await pc.SyncAsync();
        await pc.SyncAsync();
        Harness.Same(
            ["Closed = folder", "Closed/c.txt = c", "F = folder", "F/a.txt = a", $"F/a.txt (SFConflict Test PC {Computer.TimeInNames}).txt = mine", "F/b.txt = theirs", "new.txt = new"],
            pc.Server.Shown,
            "the server");
        await pc.CheckSameAsync();
    }

    private static async Task SavesInPortions()
    {
        using Computer pc = new();
        await pc.OpenAllAsync();
        Enumerable.Range(0, 450).ToList().ForEach(i => pc.Folder.Write($"{i}.txt", $"{i}"));
        SyncResult first = await pc.SyncAsync();
        Harness.Check(first is { HasMore: true, Waiting: 0 }, $"more to come, not {first}");
        Harness.Equal(200, pc.Server.Contents.Count, "files after the first portion");
        await pc.SyncAsync();
        Harness.Check((await pc.SyncAsync()).IsComplete, "complete after the third");
        await pc.CheckSameAsync();
    }

    private static Task SurvivesRandomChanges() => RunRandomAsync(0, (random, pc, changes) => RunRandomLibraryAsync(random, pc, changes, withTrouble: false));

    private static Task SurvivesTrouble() => RunRandomAsync(1, (random, pc, changes) => RunRandomLibraryAsync(random, pc, changes, withTrouble: true));

    private static Task SurvivesChangesAnytime() => RunRandomAsync(2, ChangeAnytimeAsync);

    /// <summary>
    /// Goes through many small libraries, each with its own random changes. For a longer search, set SYNC_TEST_LIBRARIES
    /// to how many and SYNC_TEST_FIRST to a number nobody has tried yet. Both together repeat a single one.
    /// </summary>
    /// <param name="kind">Gives each kind of search its own random numbers.</param>
    /// <param name="search">What to do with one library.</param>
    private static async Task RunRandomAsync(int kind, Func<Random, Computer, RandomChanges, Task> search)
    {
        int first = ReadNumber("SYNC_TEST_FIRST", 0);
        int count = ReadNumber("SYNC_TEST_LIBRARIES", 100);
        List<string> failures = [];

        await Parallel.ForEachAsync(Enumerable.Range(first, count), async (library, _) =>
        {
            Random random = new((library * 3) + kind);
            using Computer pc = new();
            RandomChanges changes = new(random, pc);

            try
            {
                await search(random, pc, changes);
            }
            catch (Exception e)
            {
                lock (failures)
                {
                    string[] story = [.. changes.Story.Distinct()];
                    failures.Add($"Library {library}: {e}\n{string.Join('\n', count == 1 ? changes.Story : story.TakeLast(30))}");
                }
            }
        });

        Harness.Check(failures.Count == 0, $"no failures, not {failures.Count}, such as\n{string.Join("\n\n", failures.OrderBy(failure => failure.Length).Take(MostShown))}\n");
    }

    /// <summary>
    /// Changes both sides while the app is in the middle of something, again and again, and lets rounds fail as well.
    /// Whatever was written and never replaced has to be there in the end, and both sides have to be the same.
    /// </summary>
    private static async Task ChangeAnytimeAsync(Random random, Computer pc, RandomChanges changes)
    {
        changes.Start();
        await pc.OpenAllAsync();
        bool isBusy = false;
        pc.Folder.ChangesAnytime = true;

        void MaybeChange()
        {
            // Changing something looks at the server, which must not start this again.
            if (!isBusy && random.Next(12) == 0)
            {
                isBusy = true;
                changes.MakeSome();
                isBusy = false;
            }
        }

        for (int round = 0; round < 8; round++)
        {
            await pc.OpenAllAsync();
            changes.MakeSome();
            pc.Server.BeforeRequest = MaybeChange;
            pc.Folder.BeforeChange = random.Next(3) == 0 ? MaybeChange : null;
            pc.Folder.WhileReading = random.Next(3) == 0 ? MaybeChange : null;
            pc.Folder.StopAfterChanges = random.Next(5) == 0 ? random.Next(6) : null;
            pc.Server.LoseNextAnswer = random.Next(5) == 0;

            try
            {
                changes.Story.Add($"sync: {await pc.SyncAsync()}");
            }
            catch (Exception e) when (e is StoppedException or SeafileException or IOException)
            {
                changes.Story.Add($"sync: failed, {e.GetType().Name}");
                pc.Restart();

                if (changes.IsSomethingAway && random.Next(2) == 0)
                {
                    // What was only half removed here is wanted again.
                    changes.PutBack();
                }
            }

            pc.Server.BeforeRequest = null;
            (pc.Folder.BeforeChange, pc.Folder.WhileReading, pc.Folder.StopAfterChanges, pc.Server.LoseNextAnswer) = (null, null, null, false);
            pc.Describe(changes.Story);
        }

        await pc.SyncUntilCompleteAsync(changes.Story);
        await pc.CheckSameAsync();
        HashSet<string> left = [.. pc.Server.Contents.Values.OfType<string>()];
        Harness.Same([], changes.EverythingStillWanted().Where(contents => !left.Contains(contents)), "contents that were lost");
    }

    /// <summary>
    /// Changes both sides at random, syncs, and checks that both have the same, that nothing newly written was lost and
    /// that nothing deleted came back.
    /// </summary>
    private static async Task RunRandomLibraryAsync(Random random, Computer pc, RandomChanges changes, bool withTrouble)
    {
        const int rounds = 8;
        changes.Start();
        await pc.OpenAllAsync();

        for (int round = 0; round < rounds; round++)
        {
            SortedDictionary<string, string?> before = pc.Server.Contents;
            changes.MakeSome();
            HashSet<string> mustSurvive = changes.MustSurvive(before);
            HashSet<string> mustBeGone = changes.MustBeGone(before);

            if (withTrouble)
            {
                await TroubleAsync(random, pc, changes.Story);
            }

            await pc.SyncUntilCompleteAsync(changes.Story);
            await pc.CheckSameAsync();
            HashSet<string> left = [.. pc.Server.Contents.Values.OfType<string>()];
            Harness.Same([], mustSurvive.Where(contents => !left.Contains(contents)), "contents that were lost");
            Harness.Same([], mustBeGone.Where(left.Contains), "contents that came back");
        }
    }

    /// <summary>
    /// A number from the environment. One that cannot be read fails, because quietly taking the normal one would search
    /// the same libraries again and look like a pass.
    /// </summary>
    private static int ReadNumber(string variable, int normal) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } text
        ? int.Parse(text, System.Globalization.CultureInfo.InvariantCulture)
        : normal;

    /// <summary>Lets a few rounds go wrong in different ways.</summary>
    private static async Task TroubleAsync(Random random, Computer pc, List<string> story)
    {
        pc.Folder.IsBusy = () => random.Next(4) == 0;

        for (int i = 0; i < 3; i++)
        {
            RestrictSome(random, pc, story);

            pc.Folder.StopAfterChanges = random.Next(3) == 0 ? random.Next(6) : null;
            pc.Server.LoseNextAnswer = random.Next(3) == 0;

            try
            {
                story.Add($"sync: {await pc.SyncAsync()}");
            }
            catch (Exception e) when (e is StoppedException or SeafileException or IOException)
            {
                story.Add($"sync: failed, {e.GetType().Name}");
                pc.Restart();
            }

            pc.Describe(story);
        }

        pc.Folder.IsBusy = () => false;
        pc.Folder.StopAfterChanges = null;
        pc.Server.LoseNextAnswer = false;
        pc.Server.Locked.Clear();
        pc.Server.ReadOnly.Clear();
        pc.Sync.Rules = ChangeRules.None;

        // Long enough for what the server refused without having said so to be tried again.
        pc.Wait(TimeSpan.FromMinutes(6));
    }

    /// <summary>Locks a file or makes a folder read-only on the server now and then, and sometimes tells this computer.</summary>
    private static void RestrictSome(Random random, Computer pc, List<string> story)
    {
        SortedDictionary<string, string?> all = pc.Server.Contents;

        if (all.Count == 0 || random.Next(2) == 0)
        {
            return;
        }

        (string path, string? contents) = all.ElementAt(random.Next(all.Count));
        (contents is null ? pc.Server.ReadOnly : pc.Server.Locked).Add(path);
        bool isKnown = random.Next(2) == 0;
        story.Add($"there: {path} may not be changed, {(isKnown ? "and this computer knows" : "but this computer does not know")}");

        if (isKnown)
        {
            pc.Sync.Rules = new ChangeRules(
                [.. pc.Server.Locked.Select(locked => new FileLock(locked, IsMine: false))],
                [.. pc.Server.ReadOnly.Select(folder => new FolderRight(folder, CanWrite: false, IsPersonal: true))]);
        }
    }
}

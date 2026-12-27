using System.Net;
using SeafileSync.Http;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>
/// Things that happen at the worst moment: while a file is being sent, while a save is on its way, or before an earlier
/// problem was over.
/// </summary>
internal static class TroubleTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("a file that changes here while it is being sent", ChangesHereWhileSending),
        ("a file that changes on the server while it is being sent", ChangesThereWhileSending),
        ("the server changes again before an earlier change could be made here", ChangesAgainBeforeDone),
        ("a library that may only be read from now on keeps what was not sent", KeepsUnsentWhenReadOnly),
        ("a folder that cannot be listed is not deleted and holds nothing up", LeavesUnlistableFolder),
        ("agreeing to a large deletion covers only what was asked about", AgreesOnlyToWhatWasHeld),
        ("a large deletion is held after a restart, and one made while the app was closed", HoldsDeletionAfterRestart),
        ("a save whose answer was lost, and then more changes here", ChangesAfterLostAnswer),
        ("a save whose answer was lost, on a server that keeps no history", LostAnswerWithoutHistory),
        ("an account with no space left still receives, and sends once there is space", WaitsForSpace),
        ("a save the server refuses for its own reasons is made good", RepeatsRefusedSave),
        ("a date that changes alone is passed on without a second copy", PassesOnDates),
        ("names on the server that differ only in capital letters", KeepsNamesThatLookAlike),
        ("only capital letters of a name change", ChangesOnlyCapitals),
        ("a file becomes a folder on one side and changes on the other", FileBecomesFolder),
        ("losing the remembered state brings back what was deleted here", ShowsDeletedAfterLostState),
        ("moving sends no contents again", MovesWithoutSending),
        ("a file that changes while it is read is never saved half old and half new", NeverSavesHalfAFile),
        ("a server put back from a backup does not take newer files along", KeepsNewerThanBackup),
        ("a server of which only a part was put back takes no newer files along either", KeepsNewerThanPartOfBackup),
        ("a state from before the last save, which someone still names, is not followed", IgnoresOldHead),
        ("a computer with a wrong clock does not make the server look put back", FollowsWrongClocks),
        ("a state is never dated before the one it follows", KeepsStatesInOrder),
        ("an earlier state brought back on the website is followed", FollowsRevertedLibrary),
        ("a server that keeps no history is followed after a long time away", FollowsWithoutHistory),
        ("losing the remembered state of a library that may only be read", RecoversReadOnlyLibrary),
        ("a file that neither side has any more is not shown for ever", RemovesWhatIsNowhere),
        ("what is on its way to another library stays on the server until it is there", KeepsUntilThere),
        ("a drive that Windows took away is not taken for deletions", KeepsWhenDriveIsGone),
        ("what Windows did not report is found later all the same", FindsWhatWasNotReported),
        ("parts that the server cleared out during a long upload are sent again", SendsClearedPartsAgain),
        ("names that look the same but are written differently stay two files", KeepsNamesThatLookTheSame),
        ("a listing that was interrupted is finished", FinishesListing),
        ("what is moved into a folder nobody opened is neither deleted nor put back", FollowsIntoUnopenedFolder),
        ("many files are sent side by side, and trouble in between loses none", SendsSideBySide),
        ("what was just sent is not changed here again", LeavesSentFilesAlone),
        ("a large file that another program sent is recognised as the same", RecognisesContentsCutElsewhere),
        ("a folder that was half removed here and comes back on the server is whole again", RefillsHalfRemovedFolder),
        ("stopping while a folder is removed here, which then comes back, leaves nothing out", RefillsAfterStop),
        ("a folder brought back gets the file again that had moved out of it when the app stopped", RefillsAfterMoveAndStop),
    ];

    /// <summary>As when a folder that the official program synced before is synced by this one.</summary>
    private static async Task RecognisesContentsCutElsewhere()
    {
        const int length = 300_000;
        string same = Long("same"), mine = Long("mine"), theirs = Long("theirs");

        // A drive can only show a file whose parts nobody knows, and an ordinary folder cannot even do that.
        foreach (bool tellsCuts in Computer.HasOrdinaryFolder ? [true] : new[] { true, false })
        {
            using Computer pc = new();
            await pc.OpenAllAsync();
            pc.Server.OthersCutAt = 70_000;
            pc.Server.TellsCuts = tellsCuts;
            pc.Folder.MakeFolder("New here");
            pc.Folder.Write("same.bin", same);
            pc.Folder.Write("New here/same.bin", same);
            pc.Folder.Write("other.bin", mine);
            pc.Server.Edit(all => (all["same.bin"], all["New here/same.bin"], all["other.bin"]) = (same, same, theirs));
            long before = pc.Server.BytesReceived;
            await pc.SyncUntilCompleteAsync([]);
            await pc.CheckSameAsync();
            string[] contents = [.. pc.Server.Contents.Values.OfType<string>()];
            Harness.Check(contents.Contains(mine) && contents.Contains(theirs), "both versions of the file that differs");

            if (!tellsCuts)
            {
                // Then they count as different, and nothing is lost by that.
                Harness.Equal(6, contents.Length, "files");
                continue;
            }

            Harness.Equal(4, contents.Length, "files");
            Harness.Check(pc.Server.BytesReceived - before < 2 * length, "only the file that differs to be sent");

            // Written again without a change here, while someone else changes it: theirs is the only new version.
            pc.Folder.Write("same.bin", same);
            pc.Server.Edit(all => all["same.bin"] = theirs);
            await pc.SyncUntilCompleteAsync([]);
            await pc.CheckSameAsync();
            Harness.Equal(4, pc.Server.Contents.Values.OfType<string>().Count(), "files after someone else's change");
            Harness.Equal(theirs, pc.Server.Contents["same.bin"], "the changed file");
        }

        static string Long(string word) => string.Concat(Enumerable.Range(0, length).Select(i => $"{word} {i} ")).Substring(0, length);
    }

    /// <summary>Windows moves things into such a folder without asking what is in it, and so nobody has listed it yet.</summary>
    private static async Task FollowsIntoUnopenedFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["file.txt"], all["changed.txt"], all["taken.txt"], all["Away/Deep/a.txt"], all["Target/old.txt"], all["Target/taken.txt"], all["Second/b.txt"]) =
            ("file", "before", "mine", "a", "old", "theirs", "b"));
        await pc.Folder.OpenAsync(pc.Sync, "");
        await pc.SyncAsync();
        pc.Folder.Write("changed.txt", "after");
        pc.Folder.MoveTo("file.txt", "Target/file.txt");
        pc.Folder.MoveTo("changed.txt", "Target/changed.txt");
        pc.Folder.MoveTo("taken.txt", "Target/taken.txt");
        pc.Folder.MoveTo("Away", "Second/Moved");
        await pc.SyncUntilCompleteAsync([]);
        await pc.OpenAllAsync();
        await pc.CheckSameAsync();
        SortedDictionary<string, string?> all = pc.Server.Contents;
        Harness.Check(!all.ContainsKey("Away") && !all.ContainsKey("file.txt"), "nothing in the old places");
        Harness.Equal("a", all["Second/Moved/Deep/a.txt"], "a file in the moved folder");
        Harness.Equal("file", all["Target/file.txt"], "the moved file");
        Harness.Equal("after", all["Target/changed.txt"], "the file that was changed as well");
        Harness.Same(["mine", "theirs"], all.Where(item => item.Key.StartsWith("Target/taken.txt", StringComparison.Ordinal)).Select(item => item.Value!).Order(), "both files of one name");
        Harness.Equal(7, all.Values.OfType<string>().Count(), "files");
    }

    private static async Task SendsSideBySide()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Server.TakesTime = true;
        string[] expected = [.. Enumerable.Range(0, 450).Select(i => $"F{i % 7}/{i}.txt = file {i % 400}").Concat(Enumerable.Range(0, 7).Select(i => $"F{i} = folder")).Append("a.txt = a")];

        for (int i = 0; i < 7; i++)
        {
            pc.Folder.MakeFolder($"F{i}");
        }

        for (int i = 0; i < 450; i++)
        {
            pc.Folder.Write($"F{i % 7}/{i}.txt", $"file {i % 400}");
        }

        // The connection is lost in the middle, twice, and one file changes after it was sent.
        int requests = 0;
        pc.Server.BeforeRequest = () =>
        {
            if (++requests is 90 or 91 or 92 or 700)
            {
                throw new HttpRequestException("lost");
            }
        };
        await Harness.FailsAsync<SeafileException>(pc.SyncAsync, "the round in which the connection is lost");
        await Harness.FailsAsync<SeafileException>(
            async () =>
            {
                while (true)
                {
                    await pc.SyncAsync();
                }
            },
            "the second loss");
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(expected.Order(StringComparer.Ordinal), pc.Server.Shown.Order(StringComparer.Ordinal), "the server");
        Harness.Check(pc.Server.MostAtOnce is > 2 and <= 6, $"several requests at once but not too many, not {pc.Server.MostAtOnce}");
    }

    private static async Task LeavesSentFilesAlone()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Folder.Write("a.txt", "changed");
        pc.Folder.MakeFolder("F");
        pc.Folder.Write("F/b.txt", "new");
        pc.Folder.Write("F/c.txt", "new too");
        SyncResult result = await pc.SyncAsync();

        // Only the new folder comes back, because the server's save is what gives it its date.
        Harness.Check(result is { Saved: 4, Received: 1, IsComplete: true }, $"no file to come back from the server, not {result}");
    }

    private static async Task ChangesHereWhileSending()
    {
        (string What, Action<ITestFolder> Change)[] cases =
        [
            ("written again", folder => folder.Write("F/a.txt", "third")),
            ("replaced", folder => folder.Replace("F/a.txt", "third")),
            ("renamed, and another one made", folder =>
            {
                folder.MoveTo("F/a.txt", "F/b.txt");
                folder.Write("F/a.txt", "other");
            }),
            ("swapped with another one", folder =>
            {
                folder.MoveTo("F/a.txt", "F/t.txt");
                folder.MoveTo("F/c.txt", "F/a.txt");
                folder.MoveTo("F/t.txt", "F/c.txt");
            }),
            ("deleted", folder => folder.Delete("F/a.txt")),
            ("deleted with its folder", folder => folder.Delete("F")),
        ];

        foreach ((string what, Action<ITestFolder> change) in cases)
        {
            foreach (bool isAtSave in new[] { false, true })
            {
                string when = $"{what} while {(isAtSave ? "it is being saved" : "it is being sent")}";
                using Computer pc = await WithFilesAsync(("F/a.txt", "first"), ("F/c.txt", "c"));
                pc.Folder.Write("F/a.txt", "second");
                pc.Folder.Write("F/c.txt", "c2");
                Dictionary<string, HashSet<string>> seen = [];
                Note();

                void ChangeNow()
                {
                    change(pc.Folder);
                    Note();
                }

                (isAtSave ? (Action<Action>)(action => pc.Server.BeforeNextSave = action) : action => pc.Server.BeforeNextBlock = action)(ChangeNow);
                await UntilCompleteAsync(pc);
                await pc.CheckSameAsync();
                Harness.Check(!pc.Server.Contents.Keys.Any(path => path.Contains("SFConflict", StringComparison.Ordinal)), $"no second copies when {when}");

                // Nobody may ever have seen contents under a name they never had here.
                foreach ((string path, string? contents) in pc.Server.History.SelectMany(state => state))
                {
                    Harness.Check(contents is null or "first" or "c" || seen.GetValueOrDefault(path)?.Contains(contents) == true, $"{path} never to have been '{contents}' when {when}");
                }

                void Note()
                {
                    foreach ((string path, (string? contents, _)) in pc.Folder.Files.Where(file => file.Value.Contents is not null))
                    {
                        (seen.TryGetValue(path, out HashSet<string>? all) ? all : seen[path] = []).Add(contents!);
                    }
                }
            }
        }
    }

    private static async Task ChangesThereWhileSending()
    {
        // When both happen in the same moment, the server joins them, and then a renamed file is there twice.
        (string What, Action<SortedDictionary<string, string?>> Change, string[] Kept)[] cases =
        [
            ("changed", all => all["F/a.txt"] = "theirs", ["mine", "theirs", "new"]),
            ("deleted", all => all.Remove("F/a.txt"), ["mine", "new"]),
            ("renamed", all => RandomChanges.Move(all, "F/a.txt", "F/other.txt"), ["mine", "new"]),
            ("in a renamed folder", all => RandomChanges.Move(all, "F", "G"), ["mine", "new"]),
            ("joined by another one", all => all["F/b.txt"] = "theirs", ["mine", "theirs", "new"]),
            ("joined by a folder with the name of a new file", all => all["F/new.txt/inside.txt"] = "theirs", ["mine", "theirs", "new"]),
        ];

        foreach ((string what, Action<SortedDictionary<string, string?>> change, string[] kept) in cases)
        {
            foreach (bool isAtSave in new[] { false, true })
            {
                using Computer pc = await WithFilesAsync(("F/a.txt", "first"));
                pc.Folder.Write("F/a.txt", "mine");
                pc.Folder.Write("F/new.txt", "new");
                Action edit = () => pc.Server.Edit(change);

                if (isAtSave)
                {
                    pc.Server.BeforeNextSave = edit;
                }
                else
                {
                    pc.Server.BeforeNextBlock = edit;
                }

                await UntilCompleteAsync(pc);
                await pc.CheckSameAsync();
                HashSet<string> left = [.. pc.Server.Contents.Values.OfType<string>()];
                Harness.Same([], kept.Where(contents => !left.Contains(contents)), $"what is lost when the file is {what}, at the save: {isAtSave}");
                Harness.Check(left.Count == kept.Length || isAtSave, $"nothing old to come back when the file is {what}");
            }
        }
    }

    private static async Task ChangesAgainBeforeDone()
    {
        using Computer pc = await WithFilesAsync(("F/x", "x"), ("F/y", "y"));
        pc.Folder.InUse.Add("F/x");
        pc.Server.Edit(all =>
        {
            all.Remove("F/x");
            all.Remove("F/y");
            all.Remove("F");
        });
        Harness.Check(!(await pc.SyncAsync()).IsComplete, "the file in use to be left");
        pc.Server.Edit(all => (all["F/x"], all["F/y"]) = ("x2", "y2"));
        pc.Folder.InUse.Clear();
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["F = folder", "F/x = x2", "F/y = y2"], pc.Server.Shown, "the server");
    }

    private static async Task KeepsUnsentWhenReadOnly()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("b.txt", "b"), ("Folder/d.txt", "d"));
        pc.Folder.Write("a.txt", "mine");
        pc.Folder.Delete("b.txt");
        pc.Folder.Write("c.txt", "new");
        pc.SetMayWrite(false);
        pc.Server.Edit(all => (all["a.txt"], all["e.txt"]) = ("theirs", "e"));
        SyncResult result = await pc.SyncAsync();
        Harness.Equal(3, result.NotAllowed, "changes that may not be sent");
        Harness.Equal(0, pc.Server.Saves, "saves");
        Harness.Check(pc.Folder.Exists("e.txt"), "the server's new file to arrive");
        Harness.Equal(("mine", "new"), (pc.Folder.Files["a.txt"].Contents, pc.Folder.Files["c.txt"].Contents), "what was not sent");
        pc.SetMayWrite(true);
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(
            ["Folder = folder", "Folder/d.txt = d", "a.txt = theirs", $"a.txt (SFConflict Test PC {Computer.TimeInNames}).txt = mine", "c.txt = new", "e.txt = e"],
            pc.Server.Shown,
            "the server once writing is allowed again");
    }

    private static async Task LeavesUnlistableFolder()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("F/Deep/b.txt", "b"), ("other.txt", "1"), ("gone.txt", "g"));
        pc.Folder.Unlistable.Add("F");
        pc.Folder.Write("other.txt", "2");
        await pc.SyncAsync();
        Harness.Equal("2", pc.Server.Contents["other.txt"], "a change here");
        pc.Server.Edit(all => all["other.txt"] = "3");
        await pc.SyncAsync();
        await pc.Folder.OpenAllAsync(pc.Sync);
        Harness.Equal("3", pc.ContentsOf("other.txt"), "a change there");

        // It may have been moved into the folder nobody can look into, so it is not deleted yet.
        pc.Folder.Delete("gone.txt");
        Harness.Check(!(await pc.SyncAsync()).IsComplete, "the deletion to wait");
        Harness.Check(pc.Server.Contents.ContainsKey("gone.txt") && pc.Server.Contents.ContainsKey("F/Deep/b.txt"), "nothing to be deleted");
        pc.Server.Edit(all => RandomChanges.Move(all, "F/Deep/b.txt", "b.txt"));
        await pc.SyncAsync();
        pc.Folder.Unlistable.Clear();
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["F = folder", "F/Deep = folder", "F/a.txt = a", "b.txt = b", "other.txt = 3"], pc.Server.Shown, "the server");
    }

    private static async Task AgreesOnlyToWhatWasHeld()
    {
        using Computer pc = await WithManyAsync(501, 600);
        pc.Folder.Delete("Many0");
        Harness.Equal(501, (await pc.SyncAsync()).HeldDeletions, "held deletions");
        pc.Sync.AllowDeletions();
        pc.Server.IsOffline = true;
        await Harness.FailsAsync<SeafileException>(pc.SyncAsync, "a round without the server");
        pc.Server.IsOffline = false;
        pc.Folder.Delete("Many1");
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result.HeldDeletions > 0, $"the second deletion to be held, not {result}");
        Harness.Check(!pc.Server.Contents.ContainsKey("Many0") && pc.Server.Contents.Count(item => item.Key.StartsWith("Many1/", StringComparison.Ordinal)) == 600, "only the first one to be made");
        pc.Sync.AllowDeletions();
        await UntilCompleteAsync(pc);
        Harness.Same(["keep.txt = k"], pc.Server.Shown, "the server");
    }

    private static async Task HoldsDeletionAfterRestart()
    {
        using Computer pc = await WithManyAsync(501);
        int held = Computer.CountedDeletions(501, of: 502);
        pc.Folder.Delete("Many0");
        Harness.Equal(held, (await pc.SyncAsync()).HeldDeletions, "held deletions");
        pc.Restart();
        Harness.Equal(held, (await pc.SyncAsync()).HeldDeletions, "held deletions after a restart");

        // Fewer than there have to be for a question. But this one was asked, and nobody answered it.
        pc.Restart();
        pc.Server.Edit(all => all.Keys.Where(path => path.StartsWith("Many0/", StringComparison.Ordinal)).Take(100).ToList().ForEach(path => all.Remove(path)));
        Harness.Check((await pc.SyncOnceAsync()).HeldDeletions is > 0 and < 501, "the rest of them to be held still");
        await pc.Sync.UndoDeletionsAsync();
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Equal(403, pc.Server.Contents.Count, "items on the server");
    }

    private static async Task ChangesAfterLostAnswer()
    {
        (string What, Action<ITestFolder> Change, string[] Expected)[] cases =
        [
            ("written again", folder => folder.Write("a.txt", "third"), ["a.txt = third"]),
            ("renamed", folder => folder.MoveTo("a.txt", "b.txt"), ["b.txt = second"]),
            ("renamed and written again", folder =>
            {
                folder.MoveTo("a.txt", "b.txt");
                folder.Write("b.txt", "third");
            }, ["b.txt = third"]),
            ("deleted", folder => folder.Delete("a.txt"), []),
        ];

        foreach ((string what, Action<ITestFolder> change, string[] expected) in cases)
        {
            using Computer pc = await WithFilesAsync(("a.txt", "first"));
            pc.Folder.Write("a.txt", "second");
            pc.Server.LoseNextAnswer = true;
            await Harness.FailsAsync<SeafileException>(pc.SyncAsync, "the round whose answer is lost");
            change(pc.Folder);
            await UntilCompleteAsync(pc);
            Harness.Same(expected, pc.Server.Shown, $"the server when the file is {what}");
            await pc.CheckSameAsync();
        }
    }

    private static async Task LostAnswerWithoutHistory()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "first"), ("b.txt", "b"));
        pc.Folder.Write("a.txt", "second");
        pc.Server.LoseNextAnswer = true;
        await Harness.FailsAsync<SeafileException>(pc.SyncAsync, "the round whose answer is lost");
        pc.Server.Edit(all => all["b.txt"] = "b2");
        pc.Server.Edit(all => all["b.txt"] = "b3");
        pc.Server.ForgetOldStates();
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Equal(("second", "b3"), (pc.Server.Contents["a.txt"], pc.Server.Contents["b.txt"]), "the server");
    }

    private static async Task WaitsForSpace()
    {
        using Computer pc = await WithFilesAsync(("big.bin", "big"), ("a.txt", "a"));
        pc.Server.SpaceLeft = 2;
        pc.Folder.Write("new.bin", "large");
        pc.Folder.Write("small.bin", "s");
        pc.Folder.Delete("big.bin");
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result is { NoSpace: true, Waiting: 1, Saved: 2 }, $"one file to wait for space, not {result}");
        Harness.Same(["a.txt = a", "small.bin = s"], pc.Server.Shown, "the server");

        // With nothing left, the server takes no save at all, whatever is in it.
        pc.Server.SpaceLeft = 0;
        pc.Folder.Delete("a.txt");
        pc.Server.Edit(all => all["theirs.txt"] = "t");
        result = await pc.SyncAsync();
        Harness.Check(result is { NoSpace: true, IsComplete: false, Received: > 0 }, $"to receive and to wait, not {result}");
        Harness.Check(pc.Folder.Exists("theirs.txt") && !pc.Folder.Exists("a.txt") && pc.Folder.Exists("new.bin"), "nothing here to be undone");
        pc.Server.SpaceLeft = 100;
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["new.bin = large", "small.bin = s", "theirs.txt = t"], pc.Server.Shown, "the server once there is space");
    }

    private static async Task RepeatsRefusedSave()
    {
        // The clean-up on the server came in between, contents are missing, it is busy, or it had a fault.
        foreach (int status in new[] { 409, 446, 429, 500 })
        {
            using Computer pc = await WithFilesAsync(("a.txt", "a"));
            pc.Folder.Write("a.txt", "a2");
            pc.Folder.Write("b.txt", "b");
            pc.Server.BeforeNextSave = pc.Server.ForgetUnusedBlocks;
            pc.Server.RefuseNextSave = (HttpStatusCode)status;

            if (status != 500)
            {
                await Harness.FailsAsync<SeafileException>(pc.SyncAsync, $"the round that is answered {status}");
            }
            else
            {
                pc.Server.BeforeNextSave = null;
            }

            await UntilCompleteAsync(pc);
            Harness.Same(["a.txt = a2", "b.txt = b"], pc.Server.Shown, $"the server after {status}");
            await pc.CheckSameAsync();
        }
    }

    private static async Task PassesOnDates()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("both.txt", "b"), ("mail.eml", "m"));
        long sent = pc.Server.BytesReceived;
        Touch("a.txt", 1_500_000_000);
        await UntilCompleteAsync(pc);
        Harness.Equal((1_500_000_000L, 1_500_000_000L), (pc.Server.FileDates["a.txt"], pc.Folder.DateOf("a.txt")), "a date set here");
        pc.Server.SetDate("a.txt", 1_400_000_000);
        await UntilCompleteAsync(pc);
        Harness.Equal(1_400_000_000L, pc.Folder.DateOf("a.txt"), "a date set there");

        // Reading a message is enough for some programs to set its date.
        long before = pc.Server.FileDates["mail.eml"];
        Touch("mail.eml", 1_500_000_000);
        await UntilCompleteAsync(pc);
        Harness.Equal(before, pc.Server.FileDates["mail.eml"], "the date of a message");

        // Whoever only touched a file has nothing to lose to somebody who wrote to it.
        Touch("both.txt", 1_500_000_000);
        pc.Server.Edit(all => all["both.txt"] = "theirs");
        await UntilCompleteAsync(pc);
        Harness.Same(["a.txt = a", "both.txt = theirs", "mail.eml = m"], pc.Server.Shown, "the server");
        Harness.Equal(sent, pc.Server.BytesReceived, "bytes received");
        await pc.CheckSameAsync();

        void Touch(string path, long date)
        {
            // What was never opened has no contents here, and those are not needed for this.
            pc.Folder.SetDate(path, date);
        }
    }

    private static async Task KeepsNamesThatLookAlike()
    {
        using Computer pc = await WithFilesAsync(("Plan.txt", "shown"), ("plan.txt", "hidden"), ("A/x", "shown"), ("a/y", "hidden"));
        Harness.Check(pc.ContentsOf("Plan.txt") == "shown" && pc.Folder.Files.Count == 2, "one of each to be shown");
        pc.Folder.Write("Plan.txt", "changed");
        await UntilCompleteAsync(pc);
        Harness.Same(["A = folder", "A/x = shown", "Plan.txt = changed", "a = folder", "a/y = hidden", "plan.txt = hidden"], pc.Server.Shown, "the server after a change");
        pc.Folder.MoveTo("Plan.txt", "moved.txt");
        pc.Folder.Delete("A");
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["a = folder", "a/y = hidden", "moved.txt = changed", "plan.txt = hidden"], pc.Server.Shown, "the server after a move and a deletion");
        Harness.Check(pc.Folder.Exists("plan.txt") && pc.Folder.Exists("a/y"), "what was hidden to be shown now");
    }

    private static async Task ChangesOnlyCapitals()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("abc/test/b.txt", "b"), ("abc/c.txt", "c"), ("there/d.txt", "d"));
        long sent = pc.Server.BytesReceived;
        pc.Folder.MoveTo("a.txt", "A.txt");
        pc.Folder.MoveTo("abc/test", "abc/TEST");
        pc.Folder.MoveTo("abc", "ABC");
        pc.Folder.MoveTo("ABC/c.txt", "ABC/TEST/c.txt");
        pc.Restart();
        await UntilCompleteAsync(pc);
        Harness.Same(["A.txt = a", "ABC = folder", "ABC/TEST = folder", "ABC/TEST/b.txt = b", "ABC/TEST/c.txt = c", "there = folder", "there/d.txt = d"], pc.Server.Shown, "the server");
        pc.Server.Edit(all =>
        {
            RandomChanges.Move(all, "A.txt", "a.TXT");
            RandomChanges.Move(all, "there", "There");
            RandomChanges.Move(all, "There/d.txt", "There/D.txt");
        });
        await UntilCompleteAsync(pc);
        await pc.OpenAllAsync();
        Harness.Same(["ABC", "ABC/TEST", "There"], pc.Folder.Folders.Order(StringComparer.Ordinal), "folders here");
        Harness.Same(["ABC/TEST/b.txt", "ABC/TEST/c.txt", "There/D.txt", "a.TXT"], pc.Folder.Files.Keys.Order(StringComparer.Ordinal), "files here");

        // Each side has its own idea.
        pc.Folder.MoveTo("There", "THERE");
        pc.Server.Edit(all => RandomChanges.Move(all, "There", "therE"));
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Equal(1, pc.Server.Contents.Keys.Count(path => path.StartsWith("there/", StringComparison.OrdinalIgnoreCase)), "files in the folder both renamed");
        Harness.Equal(sent, pc.Server.BytesReceived, "bytes received");
    }

    private static async Task FileBecomesFolder()
    {
        using Computer pc = await WithFilesAsync(("a", "a"), ("b", "b"));
        pc.Folder.Delete("a");
        pc.Folder.MakeFolder("a");
        pc.Folder.Write("a/inside", "mine");
        pc.Server.Edit(all => all["a"] = "theirs");
        pc.Folder.Write("b", "mine too");
        pc.Server.Edit(all =>
        {
            all["b"] = null;
            all["b/inside"] = "theirs too";
        });
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["mine", "mine too", "theirs", "theirs too"], pc.Server.Contents.Values.OfType<string>().Order(StringComparer.Ordinal), "what is left");
    }

    private static async Task ShowsDeletedAfterLostState()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("F/b.txt", "b"), ("Gone/c.txt", "c"));
        pc.Folder.Delete("F/b.txt");
        pc.Folder.Delete("Gone");
        pc.LoseState();
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["F = folder", "F/a.txt = a", "F/b.txt = b", "Gone = folder", "Gone/c.txt = c"], pc.Server.Shown, "the server");
    }

    private static async Task MovesWithoutSending()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("F/b.txt", "b"), ("F/Deep/c.txt", "c"));
        pc.Folder.MoveTo("a.txt", "F/a.txt");
        pc.Folder.MoveTo("F/Deep", "Deep");
        pc.Folder.MoveTo("F", "G");
        await UntilCompleteAsync(pc);
        Harness.Same(["Deep = folder", "Deep/c.txt = c", "G = folder", "G/a.txt = a", "G/b.txt = b"], pc.Server.Shown, "the server");
        Harness.Equal(0L, pc.Server.BytesReceived, "bytes received");
    }

    private static async Task NeverSavesHalfAFile()
    {
        using Computer pc = await WithFilesAsync(("big.bin", "first first"));
        pc.Folder.Write("big.bin", "AAAAAAAA");
        pc.Folder.WhileReading = () => pc.Folder.Write("big.bin", "BBBBBBBB");
        await UntilCompleteAsync(pc);
        pc.Folder.Write("new.bin", "CCCCCCCC");
        pc.Folder.WhileReading = () => pc.Folder.Write("new.bin", "DDDDDDDD");
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        string[] seen = [.. pc.Server.History.SelectMany(state => state.Values).OfType<string>().Distinct()];
        Harness.Same([], seen.Except(["first first", "BBBBBBBB", "DDDDDDDD"]), "contents that no file ever had");
    }

    /// <summary>Which state is the present one, and the states themselves, are kept in two places on a server.</summary>
    private static async Task KeepsNewerThanPartOfBackup()
    {
        // With more history than is looked back through, too.
        foreach ((bool isHeadOnly, int earlier) in new[] { (true, 0), (false, 0), (true, 260) })
        {
            using Computer pc = await WithFilesAsync(("a.txt", "a"), ("same.txt", "s"));

            for (int i = 0; i < earlier; i++)
            {
                pc.Wait(TimeSpan.FromMinutes(1));
                pc.Server.Edit(all => all["a.txt"] = i == earlier - 1 ? "a" : $"a{i}");
            }

            await UntilCompleteAsync(pc);
            Action restore = isHeadOnly ? pc.Server.BackUpHead() : pc.Server.BackUpStates();
            pc.Wait(TimeSpan.FromHours(1));
            pc.Folder.Write("a.txt", "newer");
            pc.Folder.Write("new.txt", "new");
            await UntilCompleteAsync(pc);
            pc.Wait(TimeSpan.FromHours(1));
            restore();
            await UntilCompleteAsync(pc);
            await pc.CheckSameAsync();
            string[] contents = [.. pc.Server.Contents.Values.OfType<string>().Order(StringComparer.Ordinal)];
            Harness.Same(["a", "new", "newer", "s"], contents, $"files on the server, only the head was put back: {isHeadOnly}, {earlier} earlier states");
        }
    }

    /// <summary>Whoever starts a round asked for the state before that, and an earlier round can have ended in between.</summary>
    private static async Task IgnoresOldHead()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        string old = pc.Server.Head;
        pc.Folder.Write("a.txt", "newer");
        pc.Folder.Write("new.txt", "new");
        await UntilCompleteAsync(pc);
        await pc.Sync.RunAsync(old);
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["a.txt = newer", "new.txt = new"], pc.Server.Shown, "the server");
    }

    private static async Task FollowsWrongClocks()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("b.txt", "b"));
        pc.Folder.Write("mine.txt", "m");
        await UntilCompleteAsync(pc);
        pc.Wait(TimeSpan.FromDays(-30));

        // More than are looked back through.
        for (int i = 0; i < 260; i++)
        {
            pc.Server.Edit(all => all["b.txt"] = $"b{i}");
        }

        pc.Server.Edit(all => all.Remove("a.txt"));
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["b.txt = b259", "mine.txt = m"], pc.Server.Shown, "the server, with what was deleted there gone");
    }

    private static async Task KeepsStatesInOrder()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Folder.Write("b.txt", "b");
        await UntilCompleteAsync(pc);
        long before = pc.Server.HeadTime;
        pc.Wait(TimeSpan.FromDays(-3));
        pc.Folder.Write("c.txt", "c");
        await UntilCompleteAsync(pc);
        Harness.Check(pc.Server.HeadTime > before, "a state not to be dated before the last one, although the clock is behind");
        pc.Wait(TimeSpan.FromDays(-400));
        pc.Folder.Write("d.txt", "d");
        await UntilCompleteAsync(pc);
        Harness.Check(pc.Server.HeadTime < before, "a time far ahead not to be passed on");
    }

    private static async Task KeepsNewerThanBackup()
    {
        foreach (bool someoneWasQuicker in new[] { false, true })
        {
            using Computer pc = await WithFilesAsync(("a.txt", "a"), ("both.txt", "b"), ("gone.txt", "g"), ("same.txt", "s"));
            Action restore = pc.Server.BackUp();
            pc.Wait(TimeSpan.FromHours(1));
            pc.Folder.Write("a.txt", "newer");
            pc.Folder.Write("new.txt", "new");
            pc.Folder.Delete("gone.txt");
            await UntilCompleteAsync(pc);
            pc.Server.Edit(all => all["theirs.txt"] = "t");
            pc.Server.Edit(all => all["online.txt"] = "o");
            await UntilCompleteAsync(pc);
            pc.Folder.Download("theirs.txt", pc.Server.Read);
            pc.Wait(TimeSpan.FromHours(1));
            restore();

            if (someoneWasQuicker)
            {
                pc.Server.Edit(all => all["both.txt"] = "b2");
            }

            await UntilCompleteAsync(pc);
            await pc.CheckSameAsync();
            string[] left = Computer.HasOrdinaryFolder ? ["online.txt = o"] : [];

            // Nobody can tell whether this one is older or newer than what the server has now, so it is kept.
            string[] kept = someoneWasQuicker ? [$"both.txt (SFConflict Test PC {Computer.TimeInNames.Replace("22-15", "00-15", StringComparison.Ordinal).Replace("12-24", "12-25", StringComparison.Ordinal)}).txt = b"] : [];
            Harness.Same(
                [
                    "a.txt = a",
                    $"a.txt (SFConflict Test PC {Computer.TimeInNames.Replace("22-15", "00-15", StringComparison.Ordinal).Replace("12-24", "12-25", StringComparison.Ordinal)}).txt = newer",
                    $"both.txt = {(someoneWasQuicker ? "b2" : "b")}",
                    .. kept,
                    "gone.txt = g",
                    "new.txt = new",
                    .. left,
                    "same.txt = s",
                    "theirs.txt = t",
                ],
                pc.Server.Shown,
                $"the server, someone was quicker: {someoneWasQuicker}");
        }
    }

    private static async Task FollowsRevertedLibrary()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("b.txt", "b"));
        pc.Folder.Write("a.txt", "newer");
        pc.Folder.Write("new.txt", "new");
        await UntilCompleteAsync(pc);
        pc.Server.Edit(all =>
        {
            all["a.txt"] = "a";
            all.Remove("new.txt");
        });
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["a.txt = a", "b.txt = b"], pc.Server.Shown, "the server");
    }

    private static async Task FollowsWithoutHistory()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("b.txt", "b"));
        pc.Folder.Download("a.txt", pc.Server.Read);
        pc.Wait(TimeSpan.FromDays(60));
        pc.Server.Edit(all => all["b.txt"] = "b2");
        pc.Server.Edit(all => all.Remove("a.txt"));
        pc.Server.ForgetOldStates();
        pc.Server.ForgetUnusedBlocks();
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["b.txt = b2"], pc.Server.Shown, "the server");
    }

    private static async Task RecoversReadOnlyLibrary()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("F/b.txt", "b"), ("c.txt", "c"));
        pc.SetMayWrite(false);
        pc.Folder.Download("F/a.txt", pc.Server.Read);
        pc.Server.Edit(all => (all["F/b.txt"], all["F/new.txt"]) = ("b2", "n"));
        pc.LoseState();
        await UntilCompleteAsync(pc);

        if (Computer.HasOrdinaryFolder)
        {
            // Nothing says any more that the older version was the server's, so it is kept, and cannot be sent.
            string copy = pc.Folder.Files.Keys.Single(path => path.Contains("SFConflict", StringComparison.Ordinal));
            Harness.Equal("b", pc.ContentsOf(copy), "the version from before");
            pc.Folder.Delete(copy);
        }

        await pc.CheckSameAsync();
        pc.Server.Edit(all => all["F/a.txt"] = "a2");
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Equal(0, pc.Server.Saves, "saves");
    }

    private static async Task RemovesWhatIsNowhere()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("online.txt", "o"), ("here.txt", "h"));
        pc.Folder.Download("here.txt", pc.Server.Read);
        pc.LoseState();
        pc.Server.Edit(all =>
        {
            all.Remove("online.txt");
            all.Remove("here.txt");
        });
        pc.Server.ForgetUnusedBlocks();
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["a.txt = a", "here.txt = h"], pc.Server.Shown, "the server");
    }

    private static async Task KeepsUntilThere()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"), ("F/b.txt", "b"), ("c.txt", "c"), ("d.txt", "d"));
        long inside = pc.Folder.KeyOf("F/b.txt");
        pc.Folder.Delete("F");
        pc.Folder.Delete("c.txt");
        pc.Folder.Write("new.txt", "n");
        pc.Elsewhere = null;
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result is { Waiting: > 0, Saved: 1, NotAllowed: 0 }, $"everything that is gone to wait while nobody knows, not {result}");

        // One file of the folder has not reached the other library yet. The folder waits for it, and nothing else does.
        pc.Elsewhere = [inside];
        await pc.SyncAsync();
        Harness.Same(["F = folder", "F/a.txt = a", "F/b.txt = b", "d.txt = d", "new.txt = n"], pc.Server.Shown, "the server meanwhile");
        pc.Elsewhere = [];
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["d.txt = d", "new.txt = n"], pc.Server.Shown, "the server in the end");
    }

    private static async Task KeepsWhenDriveIsGone()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"), ("b.txt", "b"));
        pc.Folder.Delete("a.txt");
        pc.Folder.Write("new.txt", "n");
        pc.Folder.IsIntact = false;
        await ExpectLostAsync(pc);

        // It can also go at the very last moment.
        pc.Folder.IsIntact = true;
        pc.Server.BeforeNextBlock = () => pc.Server.BeforeRequest = () => pc.Folder.IsIntact = false;
        await ExpectLostAsync(pc);
        Harness.Same(["a.txt = a", "b.txt = b"], pc.Server.Shown, "the server");
        Harness.Equal(0, pc.Server.Saves, "saves");
    }

    private static async Task ExpectLostAsync(Computer pc)
    {
        try
        {
            await pc.SyncAsync();
        }
        catch (FolderLostException)
        {
            return;
        }

        throw new InvalidOperationException("Expected the round to notice that the drive is gone.");
    }

    private static async Task FindsWhatWasNotReported()
    {
        using Computer pc = await WithFilesAsync(("F/a.txt", "a"));
        await pc.Sync.RunAsync();
        Harness.Check(!pc.Sync.HasWork, "nothing to do after a complete round");
        pc.Folder.Write("F/a.txt", "a2");
        await pc.Sync.RunAsync();
        Harness.Equal(0, pc.Server.Saves, "saves while nobody knows of the change");
        pc.Wait(TimeSpan.FromHours(7));
        Harness.Check(pc.Sync.HasWork, "a look at everything to be due");
        await pc.Sync.RunAsync();
        Harness.Same(["F = folder", "F/a.txt = a2"], pc.Server.Shown, "the server");
        Harness.Check(!pc.Sync.HasWork, "nothing to do after that");
    }

    private static async Task SendsClearedPartsAgain()
    {
        using Computer pc = await WithFilesAsync(("a.txt", "a"));
        pc.Folder.Write("big.bin", "large");
        pc.Folder.WhileReading = () =>
        {
            pc.Wait(TimeSpan.FromHours(1));
            pc.Server.BeforeRequest = pc.Server.ForgetUnusedBlocks;
        };
        SyncResult result = await pc.SyncAsync();
        Harness.Check(result is { Saved: 0, Waiting: > 0 }, $"nothing to be saved that is not whole, not {result}");
        pc.Server.BeforeRequest = null;
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same(["a.txt = a", "big.bin = large"], pc.Server.Shown, "the server");
    }

    private static async Task KeepsNamesThatLookTheSame()
    {
        // The first is one letter, as Windows writes it, and the second a letter and an accent, as Macs do.
        const string windows = "caf\u00E9.txt";
        const string mac = "cafe\u0301.txt";
        using Computer pc = await WithFilesAsync((mac, "m"));
        pc.Folder.Write(windows, "w");
        await UntilCompleteAsync(pc);
        pc.Folder.Write(mac, "m2");
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Same([$"{mac} = m2", $"{windows} = w"], pc.Server.Shown, "the server");
    }

    private static async Task FinishesListing()
    {
        using Computer pc = new();
        pc.Server.Edit(all => Enumerable.Range(10, 50).ToList().ForEach(i => all[$"F/{i}.txt"] = $"{i}"));
        await pc.Folder.OpenAsync(pc.Sync, string.Empty);
        pc.Folder.StopListingAfter = 20;
        await Harness.FailsAsync<StoppedException>(() => pc.Folder.OpenAsync(pc.Sync, "F"), "the listing to be interrupted");
        pc.Restart();
        pc.Folder.Write("F/12.txt", "mine");
        pc.Folder.Delete("F/13.txt");
        await pc.SyncAsync();
        await pc.Folder.OpenAsync(pc.Sync, "F");
        await UntilCompleteAsync(pc);
        await pc.CheckSameAsync();
        Harness.Equal(51, pc.Server.Contents.Count, "items on the server");
        Harness.Equal("mine", pc.Server.Contents["F/12.txt"], "what was changed meanwhile");
    }

    private static Task UntilCompleteAsync(Computer pc) => pc.SyncUntilCompleteAsync([]);

    private static async Task<Computer> WithFilesAsync(params (string Path, string Contents)[] files)
    {
        Computer pc = new();
        pc.Server.Edit(all =>
        {
            foreach ((string path, string contents) in files)
            {
                all[path] = contents;
            }
        });
        await pc.OpenAllAsync();
        return pc;
    }

    /// <summary>Folders named Many0, Many1 and so on, each with this many files.</summary>
    private static Task<Computer> WithManyAsync(params int[] counts) =>
        WithFilesAsync([("keep.txt", "k"), .. counts.SelectMany((count, folder) => Enumerable.Range(0, count).Select(i => ($"Many{folder}/{i}", $"{i}")))]);

    /// <summary>One file is in use, so that only the rest of its folder could be removed.</summary>
    private static async Task RefillsHalfRemovedFolder()
    {
        using Computer pc = await WithFolderToRemoveAsync();
        Action putBack = pc.Server.TakeAway("Plans");
        pc.Folder.InUse.Add("Plans/open.txt");
        await pc.SyncAsync();
        Harness.Check(!pc.Folder.Exists("Plans/a.txt") && pc.Folder.Exists("Plans/open.txt"), "only what is not in use to be gone");

        // The website offers to bring a deleted folder back. It is then exactly what it was.
        putBack();
        pc.Folder.InUse.Clear();
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
    }

    /// <summary>The same with the app stopped at each change it makes to the folder, and the folder back under another name.</summary>
    private static async Task RefillsAfterStop()
    {
        for (int changes = 0; changes < 6; changes++)
        {
            using Computer pc = await WithFolderToRemoveAsync();
            Action putBack = pc.Server.TakeAway("Plans", "Plans again");
            pc.Folder.StopAfterChanges = changes;

            try
            {
                await pc.SyncAsync();
            }
            catch (StoppedException)
            {
                pc.Restart();
            }

            pc.Folder.StopAfterChanges = null;
            putBack();
            await pc.SyncUntilCompleteAsync([]);
            await pc.CheckSameAsync();
        }
    }

    /// <summary>
    /// The server has one of the files in another folder by now, so here it moves there before its old folder is removed. The
    /// app stops at each change it makes, and then the old folder comes back exactly as it was.
    /// </summary>
    private static async Task RefillsAfterMoveAndStop()
    {
        for (int changes = 0; changes < 6; changes++)
        {
            using Computer pc = await WithFilesAsync(("Plans/Deep/a.txt", "a"), ("Plans/b.txt", "b"), ("Other/c.txt", "c"), ("Another.txt", "d"));
            await pc.SyncUntilCompleteAsync([]);

            // Removing the other file comes between the move and the removal of the folder.
            pc.Server.Edit(all =>
            {
                all["Other/a.txt"] = "a";
                all.Remove("Another.txt");
            });
            Action putBack = pc.Server.TakeAway("Plans");
            pc.Folder.StopAfterChanges = changes;

            try
            {
                await pc.SyncAsync();
            }
            catch (StoppedException)
            {
                pc.Restart();
            }

            pc.Folder.StopAfterChanges = null;
            putBack();
            await pc.SyncUntilCompleteAsync([]);
            await pc.CheckSameAsync();
            Harness.Equal(2, pc.Server.Contents.Values.Count(contents => contents == "a"), $"places with the file, stopped after {changes} changes");
        }
    }

    /// <summary>A computer that shows a folder with files and one inside it.</summary>
    private static async Task<Computer> WithFolderToRemoveAsync()
    {
        Computer pc = new();
        pc.Server.Edit(all =>
        {
            (all["Plans"], all["Plans/a.txt"], all["Plans/open.txt"]) = (null, "a", "open");
            (all["Plans/Old"], all["Plans/Old/b.txt"], all["Plans/Old/c.txt"], all["other.txt"]) = (null, "b", "c", "other");
        });
        await pc.OpenAllAsync();
        await pc.SyncAsync();
        return pc;
    }
}

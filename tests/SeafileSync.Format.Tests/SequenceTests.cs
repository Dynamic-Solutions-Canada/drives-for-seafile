using SeafileSync.Http;
using SeafileSync.Protocol;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>
/// Things that are harmless one by one and once lost something, or left it unsent, when they came in a certain order.
/// </summary>
internal static class SequenceTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("what changed in a folder before it was renamed is sent at once", SendsFromRenamedFolder),
        ("a file changed here just before a change on the server moves it is sent", () => SendsWhatMovesAwayAsync("One/a.txt", "Two/c.txt", "One/a.txt", "Two/c.txt")),
        ("a file changed here just before its folder is moved by the server is sent", () => SendsWhatMovesAwayAsync("One", "Two/Three", "One/a.txt", "Two/Three/a.txt")),
        ("a file put into a new folder that is then moved is sent", () => SendsFromMovedNewFolderAsync(losesAnswer: false)),
        ("a file put into a new folder that is then moved is sent after a lost connection", () => SendsFromMovedNewFolderAsync(losesAnswer: true)),
        ("a folder moved here while the server deletes it is sent with what is in it", SendsFolderThatOutlivedServer),
        ("a file waiting in a moved folder is not lost when the save before it had no answer", KeepsFileAfterUnansweredSave),
        ("a file that someone moved arrives although it is opened at any moment of that", FollowsMoveOfOpenedFile),
        ("what is moved to where it may not go is not deleted with the folder it came from", KeepsWhatCouldNotMove),
        ("a file renamed to a name that is never synced stays on both sides", KeepsNameNobodyElseCanHave),
        ("a file renamed here and deleted there does not turn into another one with its name", KeepsRenamedBesideNamesake),
        ("a second copy gets no name that an earlier copy still has here", NamesCopiesApart),
        ("held deletions that cannot be taken back completely stay held", KeepsHoldWhenUndoFails),
        ("a server that names the state before the last save is not followed", IgnoresLateAnswer),
    ];

    /// <summary>The same for what only a drive has: folders that nobody opened.</summary>
    public static readonly (string, Func<Task>)[] OfDrives =
    [
        ("a folder whose listing was interrupted is not deleted when a program clears it away", KeepsHalfListedFolder),
        ("a folder nobody opened, and that the server knows no more, holds nothing up", PassesForgottenFolder),
    ];

    /// <summary>
    /// Has a file come into a new folder, and that folder move, at every request of a round. The server can have the folder
    /// then but not the file, which Windows named by the folder's old path.
    /// </summary>
    /// <param name="losesAnswer">Whether the save is made without its answer arriving.</param>
    private static async Task SendsFromMovedNewFolderAsync(bool losesAnswer)
    {
        int points = int.MaxValue;

        for (int at = 0; at < points; at++)
        {
            using Computer pc = new();
            pc.Server.Edit(all => all["P/a.txt"] = "a");
            await pc.OpenAllAsync();
            await pc.SyncUntilCompleteAsync([]);
            pc.LooksOnlyWhereNamed = true;
            pc.Folder.MakeFolder("P/N");
            pc.Sync.Notice("P");
            int asked = 0;

            pc.Server.BeforeRequest = () =>
            {
                if (asked++ == at)
                {
                    pc.Folder.Write("P/N/new.txt", "n");
                    pc.Sync.Notice("P/N");
                    pc.Folder.MoveTo("P/N", "M");
                    pc.Sync.Notice("P");
                    pc.Sync.Notice(string.Empty);
                }
            };
            pc.Server.LoseNextAnswer = losesAnswer;

            if (losesAnswer)
            {
                await Harness.FailsAsync<SeafileException>(pc.SyncAsync, "the round whose save has no answer");
            }
            else
            {
                await pc.SyncAsync();
            }

            (pc.Server.BeforeRequest, points) = (null, asked);

            if (at < points)
            {
                await pc.SyncUntilCompleteAsync([]);
                Harness.Same(["M = folder", "M/new.txt = n", "P = folder", "P/a.txt = a"], pc.Server.Shown, $"the server after a change at request {at}");
                await pc.CheckSameAsync();
            }
        }
    }

    /// <summary>
    /// Has a folder move here, and the server delete it, at every request of a round. It is new to the server from then on, and
    /// so is everything in it.
    /// </summary>
    private static async Task SendsFolderThatOutlivedServer()
    {
        int points = int.MaxValue;

        for (int at = 0; at < points; at++)
        {
            using Computer pc = new();
            pc.Server.Edit(all => (all["One/F/a.txt"], all["One/b.txt"], all["Two/c.txt"]) = ("a", "b", "c"));
            await pc.OpenAllAsync();
            await pc.SyncUntilCompleteAsync([]);
            pc.LooksOnlyWhereNamed = true;
            pc.Folder.Write("new.txt", "n");
            pc.NoticeAround("new.txt");
            int asked = 0;

            pc.Server.BeforeRequest = () =>
            {
                if (asked++ == at)
                {
                    pc.Folder.MoveTo("One/F", "Two/F");
                    pc.NoticeAround("One/F");
                    pc.NoticeAround("Two/F");
                    pc.Server.Edit(all => all.Keys.Where(path => path.StartsWith("One/F", StringComparison.Ordinal)).ToList().ForEach(path => all.Remove(path)));
                }
            };
            await pc.SyncAsync();
            (pc.Server.BeforeRequest, points) = (null, asked);

            if (at < points)
            {
                await pc.SyncUntilCompleteAsync([]);
                Harness.Equal("a", pc.Server.Contents.GetValueOrDefault("Two/F/a.txt"), $"the file on the server after a change at request {at}");
                await pc.CheckSameAsync();
            }
        }
    }

    /// <summary>
    /// A folder moves here, into another one, and the server deletes both. So both are saved anew, but not the changed file in
    /// them, which is open. The answer to that save is lost, the app starts again, and for a while the folder may not be
    /// changed. The file must be sent in the end, and never be taken for one that the server had and deleted.
    /// </summary>
    private static async Task KeepsFileAfterUnansweredSave()
    {
        foreach (bool isReadOnlyMeanwhile in new[] { true, false })
        {
            using Computer pc = new();
            pc.Server.Edit(all => (all["Back/Deep/b.txt"], all["Back/c.txt"], all["Plans/Deep/x.txt"], all["y.txt"]) = ("b", "c", "x", "y"));
            await pc.OpenAllAsync();
            await pc.SyncUntilCompleteAsync([]);
            pc.Folder.Write("Back/Deep/b.txt", "mine");
            pc.Folder.MoveTo("Back", "Plans/Deep/Back");
            pc.Server.Edit(all => all.Keys.Where(path => path.StartsWith("Back/Deep", StringComparison.Ordinal) || path.StartsWith("Plans/Deep", StringComparison.Ordinal)).ToList().ForEach(path => all.Remove(path)));
            pc.Folder.InUse.Add("Plans/Deep/Back/Deep/b.txt");
            pc.Server.LoseNextAnswer = true;
            await Harness.FailsAsync<SeafileException>(pc.SyncAsync, "the round whose save has no answer");
            pc.Restart();

            if (isReadOnlyMeanwhile)
            {
                pc.Server.ReadOnly.Add("Plans/Deep/Back");
                pc.SetRules(pc.AskRules());
                await pc.SyncAsync();
                pc.Server.ReadOnly.Clear();
                pc.SetRules(pc.AskRules());
            }

            pc.Folder.InUse.Clear();
            await pc.SyncUntilCompleteAsync([]);
            await pc.CheckSameAsync();
            Harness.Equal("mine", pc.Server.Contents.GetValueOrDefault("Plans/Deep/Back/Deep/b.txt"), "the file on the server");
        }
    }

    /// <summary>
    /// Has a program open the file for a moment each time the app wants something of it. What was done until then must not be
    /// forgotten: only the folders that Windows names are looked at, and it names none for what the app did itself.
    /// </summary>
    private static async Task FollowsMoveOfOpenedFile()
    {
        bool wasOpened = true;

        for (int at = 0; wasOpened; at++)
        {
            using Computer pc = new();
            pc.Server.Edit(all => (all["One/a.txt"], all["Two/b.txt"]) = ("a", "b"));
            await pc.OpenAllAsync();
            await pc.SyncUntilCompleteAsync([]);

            // The file gets another date, and then the server has it back in its old folder with the old one.
            pc.Folder.MoveTo("One", "Three");
            Action putBack = pc.Server.TakeAway("One");
            await pc.SyncUntilCompleteAsync([]);
            pc.Folder.SetDate("Three/a.txt", 1_500_000_000);
            await pc.SyncUntilCompleteAsync([]);
            pc.LooksOnlyWhereNamed = true;
            pc.Server.Edit(all => all.Remove("Three/a.txt"));
            putBack();
            int asked = 0;
            pc.Folder.IsBusy = () => asked++ == at;
            await pc.SyncAsync();
            (pc.Folder.IsBusy, wasOpened) = (() => false, asked > at);
            await pc.SyncUntilCompleteAsync([]);
            await pc.CheckSameAsync();
        }
    }

    /// <summary>
    /// The earlier copy moves into a new folder on the server, and that folder needs the name of a new file here. If the new
    /// file were to get the earlier copy's name, each of the three would wait for another one for ever.
    /// </summary>
    private static async Task NamesCopiesApart()
    {
        const string copy = $"a (SFConflict Test PC {Computer.TimeInNames})";
        using Computer pc = new();
        pc.Server.Edit(all => (all[copy], all["b"]) = ("earlier", "b"));
        await pc.OpenAllAsync();
        await pc.SyncUntilCompleteAsync([]);

        pc.Server.Edit(all => RandomChanges.Move(all, copy, "a/c"));
        pc.Folder.Write("A", "new");
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Same(["a = folder", "a/c = earlier", "b = b"], pc.Server.Shown.Where(item => !item.Contains("SFConflict", StringComparison.Ordinal)), "what the server had");
        Harness.Equal("new", pc.Server.Contents.Single(item => item.Key.Contains("SFConflict", StringComparison.Ordinal)).Value, "the new file");
    }

    /// <summary>Windows names only the folder around what was renamed, and then what is in it has another path.</summary>
    private static async Task SendsFromRenamedFolder()
    {
        foreach (bool isInUse in new[] { false, true })
        {
            using Computer pc = new();
            pc.Server.Edit(all => (all["P/F/a.txt"], all["P/F/Deep/b.txt"]) = ("a", "b"));
            await pc.OpenAllAsync();
            await pc.SyncUntilCompleteAsync([]);
            pc.LooksOnlyWhereNamed = true;

            pc.Folder.Write("P/F/a.txt", "a2");
            pc.Sync.Notice("P/F");
            pc.Folder.Write("P/F/Deep/new.txt", "n");
            pc.Sync.Notice("P/F/Deep");
            pc.Folder.MoveTo("P/F", "P/G");
            pc.Sync.Notice("P");

            if (isInUse)
            {
                // The new name is saved first, and by then nobody knows the old one any more.
                pc.Folder.InUse.Add("P/G/a.txt");
                await pc.SyncAsync();
                Harness.Check(pc.Sync.HasWork, "the file in use to be waited for");
                pc.Folder.InUse.Clear();
            }

            await pc.SyncUntilCompleteAsync([]);
            Harness.Same(["P = folder", "P/G = folder", "P/G/Deep = folder", "P/G/Deep/b.txt = b", "P/G/Deep/new.txt = n", "P/G/a.txt = a2"], pc.Server.Shown, "the server");
        }
    }

    /// <summary>
    /// Has something move on the server at every request of a round, and its file change here just before the app moves it as
    /// well. Windows names the folder the file was in then.
    /// </summary>
    private static async Task SendsWhatMovesAwayAsync(string from, string to, string file, string moved)
    {
        int points = int.MaxValue;

        for (int at = 0; at < points; at++)
        {
            using Computer pc = new();
            pc.Server.Edit(all => (all["One/a.txt"], all["Two/b.txt"]) = ("a", "b"));
            await pc.OpenAllAsync();
            await pc.SyncUntilCompleteAsync([]);
            pc.LooksOnlyWhereNamed = true;
            pc.Folder.Write("new.txt", "n");
            pc.NoticeAround("new.txt");
            int passed = 0;

            pc.Server.BeforeRequest = () =>
            {
                if (passed++ != at)
                {
                    return;
                }

                pc.Server.Edit(all => Move(all, from, to));
                pc.Folder.BeforeChange = () =>
                {
                    pc.Folder.BeforeChange = null;
                    pc.Folder.Write(file, "mine");
                    pc.NoticeAround(file);
                };
            };

            await pc.SyncUntilCompleteAsync([]);
            points = passed <= at ? at : points;
            pc.Server.BeforeRequest = null;
            await pc.SyncUntilCompleteAsync([]);

            if (at < points)
            {
                Harness.Equal("mine", pc.Server.Contents.GetValueOrDefault(moved), $"the file on the server, moved at request {at}");
                await pc.CheckSameAsync();
            }
        }

        Harness.Check(points > 5, "a round to make several requests");
    }

    /// <summary>Moves a file, or a folder with all that is in it.</summary>
    private static void Move(SortedDictionary<string, string?> all, string from, string to)
    {
        foreach (string path in all.Keys.Where(path => path == from || path.StartsWith(from + "/", StringComparison.Ordinal)).ToArray())
        {
            all.Remove(path, out string? contents);
            all[to + path[from.Length..]] = contents;
        }
    }

    private static async Task KeepsWhatCouldNotMove()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["P/F/a.txt"], all["P/F/Sub/b.txt"], all["P/F/c.txt"], all["Fixed/x.txt"]) = ("a", "b", "c", "x"));
        await pc.OpenAllAsync();
        await pc.SyncUntilCompleteAsync([]);
        pc.LooksOnlyWhereNamed = true;
        pc.SetRules(new ChangeRules([], [new FolderRight("Fixed", CanWrite: false, IsPersonal: false)]));
        pc.Server.ReadOnly.UnionWith(["Fixed/a.txt", "Fixed/Sub"]);
        pc.Folder.MoveTo("P/F/a.txt", "Fixed/a.txt");
        pc.Folder.MoveTo("P/F/Sub", "Fixed/Sub");
        pc.Folder.Delete("P/F");
        pc.Sync.Notice("P/F");
        pc.Sync.Notice("P");
        pc.Sync.Notice("Fixed");
        await pc.SyncAsync();
        await pc.SyncAsync();
        Harness.Equal("a", pc.Server.Contents.GetValueOrDefault("P/F/a.txt"), "the file the others still need");
        Harness.Equal("b", pc.Server.Contents.GetValueOrDefault("P/F/Sub/b.txt"), "the file in a folder that was moved");
        Harness.Check(!pc.Sync.HasWork, "nothing to be tried again and again");

        pc.Server.ReadOnly.Clear();
        pc.SetRules(ChangeRules.None);
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["Fixed = folder", "Fixed/Sub = folder", "Fixed/Sub/b.txt = b", "Fixed/a.txt = a", "Fixed/x.txt = x", "P = folder"], pc.Server.Shown, "the server once it may go there");
    }

    private static async Task KeepsNameNobodyElseCanHave()
    {
        foreach (string name in new[] { "desktop.ini", "Thumbs.db", ".DS_Store" })
        {
            using Computer pc = new();
            pc.Server.Edit(all => (all["F/a.bak"], all["F/b.txt"]) = ("a", "b"));
            await pc.OpenAllAsync();
            await pc.SyncUntilCompleteAsync([]);
            pc.Folder.MoveTo("F/a.bak", $"F/{name}");
            await pc.SyncUntilCompleteAsync([]);
            Harness.Equal("a", pc.ContentsOf($"F/{name}"), $"what is here as {name}");
            Harness.Equal("a", pc.Server.Contents.GetValueOrDefault("F/a.bak"), "the file on the server under its old name");
            UnsentItem waiting = (await pc.Sync.FindUnsentAsync(TimeSpan.FromSeconds(1))).Single();
            Harness.Equal(new UnsentItem($"F/{name}", false, UnsentChange.Moved, UnsentReason.UnusableName), waiting, "what is said to wait");

            // The folder it came from does not take it along either.
            pc.Folder.MoveTo($"F/{name}", name);
            pc.Folder.Delete("F");
            await pc.SyncUntilCompleteAsync([]);
            Harness.Equal("a", pc.Server.Contents.GetValueOrDefault("F/a.bak"), "the file on the server after its folder was deleted here");

            pc.Folder.MoveTo(name, "a again.txt");
            await pc.SyncUntilCompleteAsync([]);
            await pc.CheckSameAsync();
            Harness.Same(["a again.txt = a"], pc.Server.Shown, "the server once it has a usual name");
        }
    }

    private static async Task KeepsRenamedBesideNamesake()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["draft.txt"], all["Old/x.txt"], all["Old/y.txt"]) = ("mine", "my x", "my y"));
        await pc.OpenAllAsync();
        await pc.SyncUntilCompleteAsync([]);
        pc.Folder.MoveTo("draft.txt", "final.txt");
        pc.Folder.MoveTo("Old", "New");
        pc.Server.Edit(all =>
        {
            foreach (string gone in new[] { "draft.txt", "Old", "Old/x.txt", "Old/y.txt" })
            {
                all.Remove(gone);
            }

            (all["final.txt"], all["New/x.txt"]) = ("theirs", "their x");
        });
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        string[] contents = [.. pc.Server.Contents.Values.OfType<string>().Order(StringComparer.Ordinal)];
        Harness.Same(["mine", "my x", "my y", "their x", "theirs"], contents, "everyone's files");
        Harness.Equal("theirs", pc.Server.Contents["final.txt"], "the file somebody else made");
    }

    private static async Task KeepsHoldWhenUndoFails()
    {
        using Computer pc = new();
        pc.Server.Edit(all =>
        {
            Enumerable.Range(0, LibrarySync.MostDeletions + 20).ToList().ForEach(i => all[$"Many/{i}.txt"] = $"{i}");
            Enumerable.Range(0, 30).ToList().ForEach(i => all[$"Keep/{i}.txt"] = $"k{i}");
        });
        await pc.OpenAllAsync();
        await pc.SyncUntilCompleteAsync([]);
        pc.Folder.Delete("Many");
        Harness.Check((await pc.SyncOnceAsync()).HeldDeletions > 0, "someone to have to agree");

        pc.Folder.Unlistable.Add("Keep");
        await Harness.FailsAsync<IOException>(() => pc.Sync.UndoDeletionsAsync(), "taking them back while a folder cannot be read");
        pc.Folder.Unlistable.Clear();
        Harness.Check((await pc.SyncOnceAsync()).HeldDeletions > 0, "them to stay held");

        await pc.Sync.UndoDeletionsAsync();
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Equal(LibrarySync.MostDeletions + 52, pc.Server.Contents.Count, "items on the server");
    }

    private static async Task IgnoresLateAnswer()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["a.txt"], all["b.txt"]) = ("a", "b"));
        await pc.OpenAllAsync();
        await pc.SyncUntilCompleteAsync([]);
        pc.Folder.Write("a.txt", "a2");
        pc.Folder.Write("new.txt", "n");
        pc.Folder.Delete("b.txt");
        pc.Server.NamesOldHeadOnce = true;
        await pc.SyncOnceAsync();
        Harness.Equal("a2", pc.Folder.Files["a.txt"].Contents, "the edited file here");
        Harness.Equal("n", pc.Folder.Files["new.txt"].Contents, "the new file here");
        Harness.Check(!pc.Folder.Exists("b.txt"), "the deleted file not to come back");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["a.txt = a2", "new.txt = n"], pc.Server.Shown, "the server");
    }

    private static async Task KeepsHalfListedFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["Seen/F/a.txt"], all["Seen/F/b.txt"], all["Seen/c.txt"]) = ("a", "b", "c"));
        await pc.OpenAllAsync("Seen");
        IReadOnlyList<string> before = pc.Server.Shown;
        pc.Folder.StopListingAfter = 0;
        await Harness.FailsAsync<StoppedException>(() => pc.Folder.OpenAsync(pc.Sync, "Seen/F"), "the listing to be interrupted");
        pc.Restart();
        pc.Folder.Delete("Seen/F");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(before, pc.Server.Shown, "the server");
        await pc.CheckSameAsync();

        // Once it was listed after all, whoever deletes it means it.
        pc.Folder.Delete("Seen/F");
        await pc.SyncUntilCompleteAsync([]);
        Harness.Same(["Seen = folder", "Seen/c.txt = c"], pc.Server.Shown, "the server after a real deletion");
    }

    private static async Task PassesForgottenFolder()
    {
        using Computer pc = new();
        pc.Server.Edit(all => (all["F/a.txt"], all["b.txt"]) = ("a", "b"));
        await pc.OpenAllAsync(string.Empty);
        pc.Server.Edit(all => all["F/a.txt"] = "a2");
        pc.Server.ForgetUnusedRecords();
        pc.Folder.Delete("F");
        pc.Folder.Write("b.txt", "b2");
        await pc.SyncUntilCompleteAsync([]);
        await pc.CheckSameAsync();
        Harness.Same(["F = folder", "F/a.txt = a2", "b.txt = b2"], pc.Server.Shown, "the server");
    }
}

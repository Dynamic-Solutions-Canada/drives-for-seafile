namespace SeafileSync.Tests;

/// <summary>
/// What is in a place on this computer is not always what was there a moment ago. Taking the one for the other would
/// mark a file or folder as something it is not, and count what it was before as deleted.
/// </summary>
internal static class PlaceTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("something else that takes a renamed item's place at any moment stays what it is", KeepsWhatTookThePlace),
        ("a file that took another one's place follows the server from then on", FollowsInItsNewPlace),
        ("a folder that both sides rename while a file leaves it here shows what the server still has in it", ShowsWhatStayedThere),
    ];

    /// <summary>Renames something, and at each point of the round that saves this, puts something else in its place.</summary>
    private static async Task KeepsWhatTookThePlace()
    {
        (string What, string Renamed, Action<ITestFolder> Take, string[] Expected)[] cases =
        [
            ("a file, by another file", "a.txt", folder =>
            {
                folder.MoveTo("new", "away");
                folder.MoveTo("b.txt", "new");
            }, ["D = folder", "D/d.txt = d", "E = folder", "E/e.txt = e", "away = a", "new = b"]),
            ("a file, by a folder", "a.txt", folder =>
            {
                folder.MoveTo("new", "away");
                folder.MoveTo("D", "new");
            }, ["E = folder", "E/e.txt = e", "away = a", "b.txt = b", "new = folder", "new/d.txt = d"]),
            ("a folder, by another folder", "D", folder =>
            {
                folder.MoveTo("new", "away");
                folder.MoveTo("E", "new");
            }, ["a.txt = a", "away = folder", "away/d.txt = d", "b.txt = b", "new = folder", "new/e.txt = e"]),
            ("a folder, by a file", "D", folder =>
            {
                folder.MoveTo("new", "away");
                folder.MoveTo("b.txt", "new");
            }, ["E = folder", "E/e.txt = e", "a.txt = a", "away = folder", "away/d.txt = d", "new = b"]),
        ];
        (string When, Action<Computer, Action?> Arrange)[] moments =
        [
            ("request", (pc, action) => pc.Server.BeforeRequest = action),
            ("change to the folder", (pc, action) => pc.Folder.BeforeChange = action),
            ("write to the state file", (pc, action) => pc.BeforeWrite = action),
        ];

        foreach ((string what, string renamed, Action<ITestFolder> take, string[] expected) in cases)
        {
            foreach ((string when, Action<Computer, Action?> arrange) in moments)
            {
                foreach (bool isOpened in new[] { true, false })
                {
                    await TakeAtEachAsync($"{what}, before {when}", renamed, isOpened, take, expected, arrange);
                }
            }
        }
    }

    /// <summary>
    /// Here a file leaves a folder and the folder gets another name. While that is saved, someone gives the folder the same
    /// new name on the server, with the file in it. The server then has the folder exactly as it was before, but here the
    /// file is not in it any more, so it must not pass for the same. <b>Found by the random search.</b>
    /// </summary>
    private static async Task ShowsWhatStayedThere()
    {
        foreach (bool isEdited in new[] { true, false })
        {
            using Computer pc = new();
            pc.Server.Edit(all => (all["One/Deep/a.txt"], all["b.txt"]) = ("a", "b"));
            await pc.OpenAllAsync();
            await pc.SyncAsync();

            pc.Folder.MoveTo("One/Deep/a.txt", "a.txt");
            pc.Folder.MoveTo("One/Deep", "One/New");

            if (isEdited)
            {
                pc.Folder.Write("a.txt", "edited");
            }

            pc.Server.BeforeNextSave = () => pc.Server.Edit(all => RandomChanges.Move(all, "One/Deep", "One/New"));
            List<string> story = [$"edited: {isEdited}"];
            await pc.SyncUntilCompleteAsync(story);
            await pc.CheckSameAsync();
            Harness.Equal(isEdited ? "edited" : "a", pc.Server.Contents["a.txt"], "the file that left the folder");
        }
    }

    /// <param name="what">What happens, for the report.</param>
    /// <param name="renamed">What is renamed to "new" before the round.</param>
    /// <param name="isOpened">Whether anyone looked into the folders. One nobody opened knows what is in it by its key only.</param>
    /// <param name="take">Puts something else in its place.</param>
    /// <param name="expected">What both sides have in the end.</param>
    /// <param name="arrange">Has an action run at each point of one kind.</param>
    private static async Task TakeAtEachAsync(string what, string renamed, bool isOpened, Action<ITestFolder> take, string[] expected, Action<Computer, Action?> arrange)
    {
        int points = int.MaxValue;

        for (int at = 0; at < points; at++)
        {
            using Computer pc = new();
            pc.Server.Edit(all => (all["a.txt"], all["b.txt"], all["D/d.txt"], all["E/e.txt"]) = ("a", "b", "d", "e"));
            await pc.Folder.OpenAsync(pc.Sync, string.Empty);

            if (isOpened)
            {
                await pc.OpenAllAsync();
            }

            pc.Folder.MoveTo(renamed, "new");
            List<string> story = [$"{what} {at}"];
            int passed = 0;

            arrange(pc, () =>
            {
                if (passed++ == at)
                {
                    take(pc.Folder);
                }
            });

            try
            {
                await pc.SyncUntilCompleteAsync(story);
                arrange(pc, null);
                points = passed <= at ? at : points;

                if (passed > at)
                {
                    await pc.SyncUntilCompleteAsync(story);
                    await pc.CheckSameAsync();
                    Harness.Same(expected.Order(StringComparer.Ordinal), pc.Server.Shown.Order(StringComparer.Ordinal), "the end");
                }
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"{e.Message}\n{string.Join('\n', story)}", e);
            }
        }

        // What only got another name changes nothing in an ordinary folder once the server has it.
        Harness.Check(points > 0 || Computer.HasOrdinaryFolder, $"to have tried it at some point: {what}");
    }

    /// <summary>
    /// A file is moved over another one with the same contents, just as the server loses the first. What is here is the
    /// second one from then on, whatever it was before.
    /// </summary>
    private static async Task FollowsInItsNewPlace()
    {
        (string What, Action<SortedDictionary<string, string?>> Change, string[] Expected)[] cases =
        [
            ("changed", all => all["a.txt"] = "changed", ["F = folder", "F/x.txt = x", "a.txt = changed"]),
            ("deleted", all => all.Remove("a.txt"), ["F = folder", "F/x.txt = x"]),
            ("renamed", all => RandomChanges.Move(all, "a.txt", "c.txt"), ["F = folder", "F/x.txt = x", "c.txt = same"]),
            ("moved", all => RandomChanges.Move(all, "a.txt", "F/a.txt"), ["F = folder", "F/a.txt = same", "F/x.txt = x"]),
        ];

        foreach ((string what, Action<SortedDictionary<string, string?>> change, string[] expected) in cases)
        {
            using Computer pc = new();
            pc.Server.Edit(all => (all["a.txt"], all["b.txt"], all["F/x.txt"]) = ("same", "same", "x"));
            await pc.OpenAllAsync();
            pc.Folder.Delete("a.txt");
            pc.Folder.MoveTo("b.txt", "a.txt");
            pc.Server.Edit(all => all.Remove("b.txt"));
            List<string> story = [what];

            try
            {
                await pc.SyncUntilCompleteAsync(story);
                pc.Server.Edit(change);
                await pc.SyncUntilCompleteAsync(story);
                await pc.CheckSameAsync();
                Harness.Same(expected, pc.Server.Shown.Order(StringComparer.Ordinal), "the end");
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"{e.Message}\n{string.Join('\n', story)}", e);
            }
        }
    }
}

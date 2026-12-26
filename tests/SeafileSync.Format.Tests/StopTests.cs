using SeafileSync.Http;

namespace SeafileSync.Tests;

/// <summary>
/// Stops the app at every single point of a sync that has a bit of everything in it, one after the other: before each
/// write to its memory, each change to the folder and each request. Wherever it stops, the end has to be the same.
/// </summary>
internal static class StopTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("stopping before any write to the state file loses nothing", () => StopEverywhereAsync((pc, stop) => pc.BeforeWrite = stop)),
        ("going on after any write to the state file failed loses nothing", () => StopEverywhereAsync((pc, stop) => pc.BeforeWrite = stop, isRestarted: false)),
        ("stopping before any change to the folder loses nothing", () => StopEverywhereAsync((pc, stop) => pc.Folder.BeforeChange = stop)),
        ("going on after any change to the folder failed loses nothing", () => StopEverywhereAsync((pc, stop) => pc.Folder.BeforeChange = stop, isRestarted: false)),
        ("losing the connection at any request loses nothing", () => StopEverywhereAsync((pc, stop) => pc.Server.BeforeRequest = stop is null ? null : () => Lose(stop))),
        ("someone else saving at any moment loses nothing", InterruptEverywhereAsync),
    ];

    /// <summary>What both sides have in the end, however often it was stopped.</summary>
    private static readonly string[] Expected =
    [
        "Both = folder",
        "Both/here.txt = h",
        "Both/there.txt = t",
        "Moved here = folder",
        "Moved here/Deep = folder",
        "Moved here/Deep/y.txt = y",
        "Moved here/x.txt = x",
        "Moved there = folder",
        "Moved there/z.txt = z",
        "added here.txt = 1",
        "added there.txt = 2",
        "both.txt = both theirs",
        $"both.txt (SFConflict Test PC {Computer.TimeInNames}).txt = both mine",
        "changed here.txt = c2",
        "changed there.txt = d2",
        "renamed here.txt = r",
        "renamed there.txt = s",
    ];

    /// <param name="arrange">Has an action run at each point of one kind.</param>
    /// <param name="isRestarted">Whether the app starts again afterwards. Otherwise the same run goes on, as after a full disk.</param>
    private static async Task StopEverywhereAsync(Action<Computer, Action?> arrange, bool isRestarted = true)
    {
        int points = int.MaxValue;

        for (int stopAt = 0; stopAt < points; stopAt++)
        {
            using Computer pc = await PrepareAsync();
            int passed = 0;

            arrange(pc, () =>
            {
                if (passed++ == stopAt)
                {
                    throw new StoppedException();
                }
            });

            try
            {
                await pc.SyncAsync();
                await pc.SyncAsync();

                // A download that is stopped ends no round, so only not having come this far says that it is over.
                points = passed <= stopAt ? stopAt : points;
            }
            catch (Exception e) when (e is StoppedException or SeafileException)
            {
                arrange(pc, null);

                if (isRestarted)
                {
                    pc.Restart();
                }
            }

            arrange(pc, null);
            await CheckEndAsync(pc, $"stopped at point {stopAt}");
        }

        Harness.Check(points > 10, $"to have stopped at many points, not {points}");
    }

    /// <summary>Has a request fail the way it does when the connection is lost.</summary>
    private static void Lose(Action stop)
    {
        try
        {
            stop();
        }
        catch (StoppedException e)
        {
            throw new HttpRequestException("lost", e);
        }
    }

    /// <summary>At every request, somebody else adds a file and changes another one.</summary>
    private static async Task InterruptEverywhereAsync()
    {
        int points = int.MaxValue;

        for (int at = 0; at < points; at++)
        {
            using Computer pc = await PrepareAsync();
            int passed = 0;

            pc.Server.BeforeRequest = () =>
            {
                if (passed++ == at)
                {
                    pc.Server.Edit(all => (all["interrupted.txt"], all["changed there.txt"]) = ("i", "d3"));
                }
            };

            await pc.SyncUntilCompleteAsync([]);
            points = passed <= at ? at : points;
            pc.Server.BeforeRequest = null;
            pc.Server.Edit(all =>
            {
                all.Remove("interrupted.txt");
                all["changed there.txt"] = "d2";
            });
            await CheckEndAsync(pc, $"interrupted at request {at}");
        }
    }

    private static async Task CheckEndAsync(Computer pc, string when)
    {
        List<string> story = [when];

        try
        {
            await pc.SyncUntilCompleteAsync(story);
            await pc.CheckSameAsync();
            Harness.Same(Expected.Order(StringComparer.Ordinal), pc.Server.Shown.Order(StringComparer.Ordinal), "the end");
        }
        catch (Exception e)
        {
            throw new InvalidOperationException($"{e.Message}\n{string.Join('\n', story)}", e);
        }
    }

    /// <summary>A library with every kind of change waiting on both sides.</summary>
    private static async Task<Computer> PrepareAsync()
    {
        Computer pc = new();
        pc.Server.Edit(all =>
        {
            (all["changed here.txt"], all["changed there.txt"], all["both.txt"]) = ("c", "d", "both");
            (all["rename here.txt"], all["rename there.txt"]) = ("r", "s");
            (all["deleted here.txt"], all["deleted there.txt"], all["Deleted here/a"], all["Deleted there/b"]) = ("1x", "2x", "3x", "4x");
            (all["Move here/x.txt"], all["Move here/Deep/y.txt"], all["Move there/z.txt"]) = ("x", "y", "z");
        });
        await pc.OpenAllAsync();

        pc.Server.Edit(all =>
        {
            (all["changed there.txt"], all["both.txt"], all["added there.txt"], all["Both/there.txt"]) = ("d2", "both theirs", "2", "t");
            RandomChanges.Move(all, "rename there.txt", "renamed there.txt");
            RandomChanges.Move(all, "Move there", "Moved there");
            new[] { "deleted there.txt", "Deleted there/b", "Deleted there" }.ToList().ForEach(path => all.Remove(path));
        });

        pc.Folder.Write("changed here.txt", "c2");
        pc.Folder.Write("both.txt", "both mine");
        pc.Folder.Write("added here.txt", "1");
        pc.Folder.MakeFolder("Both");
        pc.Folder.Write("Both/here.txt", "h");
        pc.Folder.MoveTo("rename here.txt", "renamed here.txt");
        pc.Folder.MoveTo("Move here", "Moved here");
        pc.Folder.Delete("deleted here.txt");
        pc.Folder.Delete("Deleted here");
        return pc;
    }
}

using System.Text.RegularExpressions;

namespace SeafileSync.Tests;

/// <summary>
/// A round that is stopped, as pausing does, goes on later as if nothing had happened. It can be stopped anywhere: after a
/// file was sent but not saved, after the server saved but before that was remembered here, or between two changes here.
/// </summary>
internal static partial class PauseTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("a round that is stopped at any point goes on later with the same result", () => StopAtEachAsync(isRestarted: false, meanwhile: null)),
        ("the same when the app is started again before it goes on", () => StopAtEachAsync(isRestarted: true, meanwhile: null)),
        ("the same when both sides change while it is stopped", () => StopAtEachAsync(isRestarted: false, ChangeMeanwhile)),
    ];

    /// <summary>Stops the round at each of its points in turn, and compares the end with that of a round nobody stopped.</summary>
    /// <param name="isRestarted">Whether the app is closed and started again before the round goes on.</param>
    /// <param name="meanwhile">What both sides do before that.</param>
    private static async Task StopAtEachAsync(bool isRestarted, Action<Computer>? meanwhile)
    {
        (string When, Action<Computer, Action?> Arrange)[] moments =
        [
            ("request", (pc, action) => pc.Server.BeforeRequest = action),
            ("change to the folder", (pc, action) => pc.Folder.BeforeChange = action),
            ("write to the state file", (pc, action) => pc.BeforeWrite = action),
        ];
        string[] expected = await FinishAsync(await StartAsync(), meanwhile);

        foreach ((string when, Action<Computer, Action?> arrange) in moments)
        {
            int stopped = 0;

            for (int at = 0; await StopAtAsync(at, when, arrange, isRestarted, meanwhile, expected); at++)
            {
                stopped++;
            }

            // An ordinary file needs no mark that says it is on the server.
            Harness.Check(stopped > (Computer.HasOrdinaryFolder ? 2 : 3), $"to have stopped before several a {when}, not {stopped}");
        }
    }

    /// <returns>False when the round was over before that point.</returns>
    private static async Task<bool> StopAtAsync(
        int at,
        string when,
        Action<Computer, Action?> arrange,
        bool isRestarted,
        Action<Computer>? meanwhile,
        string[] expected)
    {
        Computer pc = await StartAsync();
        using CancellationTokenSource stop = new();
        int passed = 0;
        arrange(pc, () =>
        {
            if (passed++ == at)
            {
                stop.Cancel();
            }
        });

        try
        {
            pc.Sync.Notice(null);
            await pc.Sync.RunAsync(null, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // As it should be. A round that was nearly done may also just end.
        }

        arrange(pc, null);

        if (passed <= at)
        {
            pc.Dispose();
            return false;
        }

        if (isRestarted)
        {
            pc.Restart();
        }

        Harness.Same(expected, await FinishAsync(pc, meanwhile), $"the end after a stop before {when} {at}");
        return true;
    }

    /// <summary>A library with every kind of change on both sides, one of them to the same file.</summary>
    private static async Task<Computer> StartAsync()
    {
        Computer pc = new();
        pc.Server.Edit(all =>
        {
            foreach (string name in new[] { "edited", "renamed", "gone", "both", "theirs", "their gone", "Docs/a", "Docs/b", "Old/x" })
            {
                all[name + ".txt"] = name;
            }
        });
        await pc.OpenAllAsync();
        await pc.SyncAsync();

        pc.Folder.Write("edited.txt", "edited here");
        pc.Folder.Write("both.txt", "both here");
        pc.Folder.Write("new.txt", "new here");
        pc.Folder.MoveTo("renamed.txt", "Docs/renamed.txt");
        pc.Folder.MoveTo("Old", "Docs/Old");
        pc.Folder.MakeFolder("New");
        pc.Folder.Write("New/inside.txt", "inside");
        pc.Delete("gone.txt");
        pc.Server.Edit(all =>
        {
            all["both.txt"] = "both there";
            all["theirs.txt"] = "theirs changed";
            all["Docs/c.txt"] = "c";
            all.Remove("their gone.txt");
            RandomChanges.Move(all, "Docs/b.txt", "b.txt");
        });

        // Deletions are only believed after a while, and this one is to be part of the round that is stopped.
        pc.Wait(TimeSpan.FromMinutes(1));
        return pc;
    }

    private static void ChangeMeanwhile(Computer pc)
    {
        pc.Folder.Write("edited.txt", "edited again");
        pc.Folder.Write("New/later.txt", "later");
        pc.Server.Edit(all =>
        {
            all["theirs.txt"] = "theirs changed again";
            all["Docs/d.txt"] = "d";
        });
    }

    [GeneratedRegex(@"\d{4}(-\d\d){5}")]
    private static partial Regex TimeInName();

    /// <summary>Lets everything arrive, and checks that both sides are the same.</summary>
    /// <returns>What both have.</returns>
    private static async Task<string[]> FinishAsync(Computer pc, Action<Computer>? meanwhile)
    {
        using (pc)
        {
            meanwhile?.Invoke(pc);
            List<string> story = [];

            pc.Wait(TimeSpan.FromMinutes(1));
            await pc.SyncUntilCompleteAsync(story);
            await pc.CheckSameAsync();

            // The name of a second copy says when it was made, which is later after a stop.
            return [.. pc.Server.Shown.Select(line => TimeInName().Replace(line, "time")).Order(StringComparer.Ordinal)];
        }
    }
}

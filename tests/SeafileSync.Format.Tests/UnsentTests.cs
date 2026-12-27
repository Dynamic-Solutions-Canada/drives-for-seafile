using SeafileSync.Http;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>The list of what is not on the server yet: complete, true, and empty once everything is there.</summary>
internal static class UnsentTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    public static readonly (string, Func<Task>)[] All =
    [
        ("every kind of change is listed until the server has it", ListsEveryChange),
        ("the list says why something waits", SaysWhy),
        ("the list says what is being sent at the moment", SaysWhatIsBeingSent),
        ("nothing is listed as in use because of a round that was stopped", ForgetsStoppedRound),
        ("changes stay listed while the server cannot be reached and after a restart", KeepsThemWhileOffline),
        ("deletions that need an answer are listed as such", ListsHeldDeletions),
        ("a folder that cannot be looked into is listed", ListsUnreadableFolder),
        ("nothing is listed as deleted when the whole folder disappeared", IgnoresLostFolder),
    ];

    private static async Task ListsEveryChange()
    {
        using Computer pc = await StartAsync();
        await ListIsAsync(pc, []);

        pc.Folder.Write("new.txt", "n");
        pc.Folder.Write("Docs/edited.txt", "e2");
        pc.Folder.MoveTo("renamed.txt", "Docs/other name.txt");
        pc.Folder.MakeFolder("Empty");
        pc.Folder.MakeFolder("Filled");
        pc.Folder.Write("Filled/inside.txt", "i");
        pc.Folder.Write("Filled/~$temp.docx", "left out, because it never leaves this computer");
        pc.Sync.Notice(null);
        pc.Delete("gone.txt");

        await ListIsAsync(
            pc,
            [
                "Docs/edited.txt Edited InLine",
                "Docs/other name.txt Moved InLine",
                "Empty/ Added InLine",
                "Filled/inside.txt Added InLine",
                "gone.txt Deleted InLine",
                "new.txt Added InLine",
            ]);

        pc.Wait(TimeSpan.FromMinutes(1));
        await pc.SyncAsync();
        await ListIsAsync(pc, []);
    }

    private static async Task SaysWhy()
    {
        using Computer pc = await StartAsync();
        pc.Server.Locked.Add("Docs/edited.txt");
        pc.Server.SpaceLeft = 100;
        pc.Folder.Write("Docs/edited.txt", "e2");
        pc.Folder.Write("large.bin", new string('x', 5000));
        pc.Folder.Write("open.txt", "o");
        pc.Folder.InUse.Add("open.txt");
        await pc.CheckAsync();
        await ListIsAsync(pc, ["Docs/edited.txt Edited NotAllowed", "large.bin Added NoSpace", "open.txt Added InUse"]);

        pc.Server.Locked.Clear();
        pc.Server.SpaceLeft = long.MaxValue;
        pc.Folder.InUse.Clear();
        await pc.CheckAsync();
        await pc.SyncAsync();
        await ListIsAsync(pc, []);
    }

    private static async Task SaysWhatIsBeingSent()
    {
        using Computer pc = await StartAsync();
        IReadOnlyList<UnsentItem> during = [];
        pc.Folder.Write("new.txt", "n");
        pc.Server.BeforeNextBlock = () => during = pc.Sync.FindUnsentAsync(Patience).GetAwaiter().GetResult();
        await pc.SyncAsync();
        Harness.Same(["new.txt Added Sending"], during.Select(Describe), "the list while the file is on its way");
        await ListIsAsync(pc, []);
    }

    /// <summary>
    /// A pause can stop a round just after a program wrote a file. Nobody looks at the file again until the pause ends, so it
    /// would say for all that time that a program is using it.
    /// </summary>
    private static async Task ForgetsStoppedRound()
    {
        using Computer pc = await StartAsync();
        using CancellationTokenSource stop = new();
        pc.Folder.Write("new.txt", "n");
        pc.Folder.Write("a open.txt", "o");
        pc.Folder.InUse.Add("a open.txt");
        pc.Server.BeforeNextBlock = stop.Cancel;
        await Harness.FailsAsync<OperationCanceledException>(() => pc.Sync.RunAsync(null, stop.Token), "the round that is stopped");
        await ListIsAsync(pc, ["a open.txt Added InLine", "new.txt Added InLine"]);
    }

    private static async Task KeepsThemWhileOffline()
    {
        using Computer pc = await StartAsync();
        pc.Folder.Write("new.txt", "n");
        pc.Server.IsOffline = true;
        await Harness.FailsAsync<SeafileException>(() => pc.SyncAsync(), "a round without the server");
        await ListIsAsync(pc, ["new.txt Added InLine"]);

        pc.Restart();
        await ListIsAsync(pc, ["new.txt Added InLine"]);

        pc.Server.IsOffline = false;
        await pc.SyncAsync();
        await ListIsAsync(pc, []);
    }

    private static async Task ListsUnreadableFolder()
    {
        using Computer pc = await StartAsync();
        pc.Folder.Unlistable.Add("Docs");
        await pc.SyncAsync();
        await ListIsAsync(pc, ["Docs/ Unknown Unreadable"]);
        pc.Folder.Unlistable.Clear();
        await pc.SyncAsync();
        await ListIsAsync(pc, []);
    }

    private static async Task ListsHeldDeletions()
    {
        using Computer pc = new();
        pc.Server.Edit(files =>
        {
            files["Docs"] = null;

            for (int i = 0; i <= LibrarySync.MostDeletions; i++)
            {
                files[$"Docs/{i}.txt"] = "x";
            }
        });
        await pc.Folder.OpenAllAsync(pc.Sync);
        await pc.SyncAsync();
        pc.Delete("Docs");
        pc.Wait(TimeSpan.FromMinutes(1));
        Harness.Check((await pc.SyncAsync()).HeldDeletions > 0, "the deletion to be held");
        await ListIsAsync(pc, ["Docs/ Deleted NeedsAnswer"]);
    }

    private static async Task IgnoresLostFolder()
    {
        using Computer pc = await StartAsync();
        pc.Folder.Delete("gone.txt");
        pc.Folder.IsIntact = false;
        pc.Sync.Notice(null);
        await ListIsAsync(pc, []);
    }

    private static async Task<Computer> StartAsync()
    {
        Computer pc = new();
        pc.Server.Edit(files =>
        {
            files["Docs"] = null;
            files["Docs/edited.txt"] = "e";
            files["renamed.txt"] = "r";
            files["gone.txt"] = "g";
        });
        await pc.Folder.OpenAllAsync(pc.Sync);
        await pc.SyncAsync();
        return pc;
    }

    private static async Task ListIsAsync(Computer pc, string[] expected) =>
        Harness.Same(expected, (await pc.Sync.FindUnsentAsync(Patience)).Select(Describe), "what is not on the server yet");

    private static string Describe(UnsentItem item) => $"{item.Path}{(item.IsFolder ? "/" : string.Empty)} {item.Change} {item.Reason}";
}

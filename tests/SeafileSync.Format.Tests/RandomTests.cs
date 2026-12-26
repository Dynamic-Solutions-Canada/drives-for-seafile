using SeafileSync.Http;
using SeafileSync.Protocol;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>Searches for what nobody thought of: many small libraries, each with its own random changes on both sides.</summary>
internal static class RandomTests
{
    /// <summary>How many failed searches are told in full.</summary>
    private const int MostShown = 2;

    public static readonly (string, Func<Task>)[] All =
    [
        ("random changes on both sides lose nothing and end up the same", SurvivesRandomChanges),
        ("the same with files in use, restarts and lost connections", SurvivesTrouble),
        ("random changes at every moment of a round lose nothing", SurvivesChangesAnytime),
    ];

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
            pc.SetRules(pc.AskRules());
        }
    }
}

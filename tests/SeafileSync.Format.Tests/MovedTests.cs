using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>
/// What was moved to another library and is not on the server there yet. While it is, the first library must keep it, so
/// it must never be overlooked.
/// </summary>
internal static class MovedTests
{
    private static readonly TimeSpan Settled = MovedItems.OnTheWay + TimeSpan.FromSeconds(1);

    public static readonly (string, Func<Task>)[] All =
    [
        ("what arrives in another library just after a look there is found as well", Harness.Sync(FindsLateArrivals)),
        ("what waits in another library is found again after it was renamed there", Harness.Sync(FindsRenamed)),
        ("something that is just being renamed in another library is not overlooked", Harness.Sync(FindsWhatIsBeingRenamed)),
        ("a library that cannot be looked through makes everything uncertain", Harness.Sync(IsUncertain)),
        ("another library is looked through again only when something can be missing", Harness.Sync(LooksOnlyWhenNeeded)),
        ("whatever the order of moves, renames and looks, nothing that waits is overlooked", Harness.Sync(OverlooksNothing)),
    ];

    /// <summary><b>Found by a Windows check:</b> of two things moved at once, the second looked deleted.</summary>
    private static void FindsLateArrivals()
    {
        Drive drive = new();
        drive.Moved.Expect("Target");
        drive.Waiting["Target/a"] = 1;
        drive.Moved.Expect("Target");
        drive.FoundIs(1);
        drive.Waiting["Target/b"] = 2;
        drive.FoundIs(1, 2);

        // Also when it arrives in the middle of a look that began before it was allowed to move for long.
        drive.Clock.Now += Settled;
        drive.Moved.Expect("Target");
        drive.AfterLook = () => drive.Waiting["Target/c"] = 3;
        drive.FoundIs(1, 2);
        drive.FoundIs(1, 2, 3);
    }

    private static void FindsRenamed()
    {
        Drive drive = new();
        drive.Moved.Expect("Target");
        (drive.Waiting["Target/a"], drive.Waiting["Target/b"]) = (1, 2);
        drive.Clock.Now += Settled;
        drive.FoundIs(1, 2);

        // Something that this app does itself, or that was not announced for another reason.
        drive.Rename("Target/a", "Target/c");
        drive.FoundIs(1, 2);

        // Names that were exchanged, and one that something of the library itself has by now.
        (drive.Waiting["Target/b"], drive.Waiting["Target/c"]) = (drive.Waiting["Target/c"], drive.Waiting["Target/b"]);
        drive.FoundIs(1, 2);
        drive.Waiting.Remove("Target/b");
        drive.FoundIs(2);
        drive.Waiting.Remove("Target/c");
        drive.FoundIs();
    }

    private static void FindsWhatIsBeingRenamed()
    {
        Drive drive = new();
        drive.Moved.Expect("Target");
        drive.Waiting["Target/z/a"] = 1;
        drive.Clock.Now += Settled;

        // It leaves a part that is still to be looked at for one that was looked at already.
        drive.BeforeLook = () =>
        {
            drive.Moved.Stir("Target");
            drive.Waiting.Remove("Target/z/a");
        };
        drive.AfterLook = () => drive.Waiting["Target/b/a"] = 1;
        Harness.Check(drive.Moved.FindFrom("Source") is null, "nothing to be certain in the middle of a rename");
        drive.FoundIs(1);

        // The same when it was allowed before the look. Something new is expected, so that there is one.
        drive.Moved.Expect("Target");
        drive.Moved.Stir("Target");
        drive.BeforeLook = () => drive.Waiting.Remove("Target/b/a");
        drive.AfterLook = () => drive.Waiting["Target/a/a"] = 1;
        drive.FoundIs(1);

        // Where nothing waits, renaming holds nothing up.
        drive.Moved.Stir("Target");
        drive.Waiting.Clear();
        drive.FoundIs();
        drive.Moved.Stir("Target");
        drive.FoundIs();
    }

    private static void IsUncertain()
    {
        Drive drive = new();
        drive.Moved.Expect("Target");
        drive.Clock.Now += Settled;
        drive.IsClosed = true;
        Harness.Check(drive.Moved.FindFrom("Source") is null, "nothing to be certain");
        drive.IsClosed = false;
        drive.Waiting["Target/a"] = 1;
        drive.FoundIs(1);
        drive.IsClosed = true;
        Harness.Check(drive.Moved.FindFrom("Source") is null, "nothing to be certain when what was found cannot be looked at");
    }

    private static void LooksOnlyWhenNeeded()
    {
        Drive drive = new();
        drive.Moved.Expect("Target");
        drive.Waiting["Target/a"] = 1;
        drive.Clock.Now += Settled;
        drive.FoundIs(1);
        drive.FoundIs(1);
        Harness.Equal(1, drive.Looks, "looks while it waits");
        drive.Waiting.Clear();
        drive.FoundIs();
        drive.FoundIs();
        Harness.Equal(2, drive.Looks, "looks once it was sent");
    }

    private static void OverlooksNothing()
    {
        for (int seed = 0; seed < 3000; seed++)
        {
            Random random = new(seed);
            Drive drive = new();
            Queue<string> onTheWay = [];
            int last = 0;

            for (int step = 0; step < 40; step++)
            {
                string[] waiting = [.. drive.Waiting.Keys];
                string name = $"Target/{random.Next(6)}";

                switch (random.Next(7))
                {
                    case 0:
                        drive.Moved.Expect("Target");
                        onTheWay.Enqueue(name);
                        break;
                    case 1 or 2 when onTheWay.TryDequeue(out string? arrives):
                        drive.Waiting.TryAdd(arrives, ++last);
                        break;
                    case 3 when waiting.Length > 0:
                        drive.Waiting.Remove(waiting[random.Next(waiting.Length)]);
                        break;
                    case 4 when waiting.Length > 0 && !drive.Waiting.ContainsKey(name):
                        drive.Moved.Stir("Target");
                        drive.Rename(waiting[random.Next(waiting.Length)], name);
                        break;
                    case 5 when random.Next(2) == 0 && waiting.Length > 0 && !drive.Waiting.ContainsKey(name):
                        // Allowed before the look or in the middle of it, and missed by it.
                        string from = waiting[random.Next(waiting.Length)];
                        bool isEarly = random.Next(2) == 0;
                        long key = drive.Waiting[from];

                        if (isEarly)
                        {
                            drive.Moved.Stir("Target");
                        }

                        drive.BeforeLook = () =>
                        {
                            if (!isEarly)
                            {
                                drive.Moved.Stir("Target");
                            }

                            drive.Waiting.Remove(from);
                        };
                        drive.AfterLook = () => drive.Waiting[name] = key;
                        CheckAllFound(drive, seed);
                        (drive.BeforeLook, drive.AfterLook) = (null, null);
                        break;
                    case 5 when onTheWay.Count == 0:
                        drive.Clock.Now += Settled;
                        break;
                    default:
                        CheckAllFound(drive, seed);
                        break;
                }
            }
        }
    }

    private static void CheckAllFound(Drive drive, int seed)
    {
        IReadOnlyCollection<long>? found = drive.Moved.FindFrom("Source");
        Harness.Check(found is null || drive.Waiting.Values.All(found.Contains), $"everything that waits to be found, in story {seed}");
    }

    /// <summary>A drive with one library that things come from, and what waits in the others.</summary>
    private sealed class Drive : IMovedPlaces
    {
        public Drive() => Moved = new MovedItems(this, Clock);

        public PretendClock Clock { get; } = new();

        public MovedItems Moved { get; }

        /// <summary>What waits, by its place, with the key it had in the library it is from.</summary>
        public SortedDictionary<string, long> Waiting { get; } = [];

        public Action? BeforeLook { get; set; }

        public Action? AfterLook { get; set; }

        public bool IsClosed { get; set; }

        public int Looks { get; private set; }

        public IReadOnlyList<MovedItem>? Look(string place)
        {
            Looks++;
            BeforeLook?.Invoke();
            MovedItem[] found = [.. Waiting.Where(item => item.Key.StartsWith(place + "/", StringComparison.Ordinal)).Select(item => new MovedItem(item.Key, "Source", item.Value))];
            AfterLook?.Invoke();
            (BeforeLook, AfterLook) = (null, null);
            return IsClosed ? null : found;
        }

        public bool IsUnchanged(MovedItem item) => !IsClosed && Waiting.GetValueOrDefault(item.Path) == item.Key;

        public void Rename(string from, string to)
        {
            Waiting.Remove(from, out long key);
            Waiting[to] = key;
        }

        public void FoundIs(params long[] keys) => Harness.Same(keys, (Moved.FindFrom("Source") ?? [-1]).Order(), "what waits elsewhere");
    }
}

using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>What is shown of the files that are being sent and downloaded.</summary>
internal static class TransferTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("a file on its way is shown once it takes longer than a moment", Harness.Sync(ShowsLongOnes)),
        ("a file that is over at once is never shown", Harness.Sync(HidesShortOnes)),
        ("small files one after another are shown without a break", Harness.Sync(BridgesGaps)),
        ("files that wait for their turn are counted with the one on its way", Harness.Sync(CountsQueue)),
        ("files that only wait are not shown", Harness.Sync(HidesIdleQueue)),
        ("several parts of one file count as one file", Harness.Sync(CountsPartsOnce)),
        ("uploads and downloads are counted apart", Harness.Sync(TellsDirectionsApart)),
        ("ending a file twice counts once", Harness.Sync(EndsOnce)),
    ];

    private static void ShowsLongOnes()
    {
        (Transfers transfers, PretendClock clock) = Start();
        IDisposable file = transfers.Begin(TransferDirection.Upload, "a");
        Shows(transfers, 0, 0, "at first");
        Pass(clock, 0.9);
        Shows(transfers, 0, 0, "just before a second");
        Pass(clock, 0.1);
        Shows(transfers, 1, 0, "after a second");
        file.Dispose();
        Pass(clock, 0.9);
        Shows(transfers, 1, 0, "just after it ended");
        Pass(clock, 0.1);
        Shows(transfers, 0, 0, "a second after it ended");
    }

    private static void HidesShortOnes()
    {
        (Transfers transfers, PretendClock clock) = Start();
        IDisposable file = transfers.Begin(TransferDirection.Download, "a");
        Pass(clock, 0.5);
        file.Dispose();
        Shows(transfers, 0, 0, "when it ended");
        Pass(clock, 0.7);
        Shows(transfers, 0, 0, "more than a second after it began");
    }

    private static void BridgesGaps()
    {
        (Transfers transfers, PretendClock clock) = Start();

        for (int file = 0; file < 4; file++)
        {
            using (transfers.Begin(TransferDirection.Download, file))
            {
                Pass(clock, 0.4);
            }

            Pass(clock, 0.2);
        }

        Shows(transfers, 0, 1, "after four small files");
        Pass(clock, 1);
        Shows(transfers, 0, 0, "a while later");

        // Nothing of the earlier ones counts for the next.
        using IDisposable next = transfers.Begin(TransferDirection.Download, "next");
        Shows(transfers, 0, 0, "when another one begins");
    }

    private static void CountsQueue()
    {
        (Transfers transfers, PretendClock clock) = Start();
        using TransferQueue queue = transfers.Queue(TransferDirection.Upload, 3);
        IDisposable file = transfers.Begin(TransferDirection.Upload, "a");
        Pass(clock, 1);
        Shows(transfers, 3, 0, "with two behind it");
        file.Dispose();
        queue.Done();
        Shows(transfers, 2, 0, "between two files");
        queue.Add(5);
        using IDisposable other = transfers.Begin(TransferDirection.Upload, "b");
        Shows(transfers, 7, 0, "with more to come");
        queue.Dispose();
        queue.Done();
        Shows(transfers, 1, 0, "once the rest was given up");
        queue.Add(4);
        Shows(transfers, 1, 0, "when more is added to what was given up");
    }

    private static void HidesIdleQueue()
    {
        (Transfers transfers, PretendClock clock) = Start();
        using TransferQueue queue = transfers.Queue(TransferDirection.Upload, 3);
        Pass(clock, 60);
        Shows(transfers, 0, 0, "with nothing on its way");
    }

    private static void CountsPartsOnce()
    {
        (Transfers transfers, PretendClock clock) = Start();
        IDisposable first = transfers.Begin(TransferDirection.Download, ("library", 5L));
        using IDisposable second = transfers.Begin(TransferDirection.Download, ("library", 5L));
        Pass(clock, 1);
        Shows(transfers, 0, 1, "with two parts");
        first.Dispose();
        Pass(clock, 5);
        Shows(transfers, 0, 1, "with one of them left");
        using IDisposable other = transfers.Begin(TransferDirection.Download, ("other library", 5L));
        Shows(transfers, 0, 2, "with a file of another library");
    }

    private static void TellsDirectionsApart()
    {
        (Transfers transfers, PretendClock clock) = Start();
        using TransferQueue queue = transfers.Queue(TransferDirection.Download, 4);
        using IDisposable up = transfers.Begin(TransferDirection.Upload, "a");
        Pass(clock, 1);
        Shows(transfers, 1, 0, "while downloads only wait");
        using IDisposable down = transfers.Begin(TransferDirection.Download, "a");
        Pass(clock, 1);
        Shows(transfers, 1, 4, "with both");
        Harness.Equal(new TransferCounts(2, 8), transfers.Shown + transfers.Shown, "two accounts together");
    }

    private static void EndsOnce()
    {
        (Transfers transfers, PretendClock clock) = Start();
        IDisposable first = transfers.Begin(TransferDirection.Upload, "a");
        using IDisposable second = transfers.Begin(TransferDirection.Upload, "a");
        first.Dispose();
        first.Dispose();
        Pass(clock, 1);
        Shows(transfers, 1, 0, "with a part left");
    }

    private static (Transfers Transfers, PretendClock Clock) Start()
    {
        PretendClock clock = new();
        return (new Transfers(clock), clock);
    }

    private static void Pass(PretendClock clock, double seconds) => clock.Now += TimeSpan.FromSeconds(seconds);

    private static void Shows(Transfers transfers, int uploads, int downloads, string when) =>
        Harness.Equal(new TransferCounts(uploads, downloads), transfers.Shown, $"what is shown {when}");
}

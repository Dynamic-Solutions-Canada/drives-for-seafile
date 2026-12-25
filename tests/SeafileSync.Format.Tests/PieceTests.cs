using SeafileSync.Contents;

namespace SeafileSync.Tests;

internal static class PieceTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("pieces for Windows start and end on 4 KB boundaries, whatever the blocks", Harness.Sync(Aligns)),
    ];

    private static void Aligns()
    {
        const int start = 5 * AlignedPieces.Alignment;
        byte[] contents = new byte[(3 * 1024 * 1024) + 777];
        new Random(7).NextBytes(contents);
        using MemoryStream received = new();
        List<(long Position, int Length)> pieces = [];

        AlignedPieces aligned = new(start, (position, piece) =>
        {
            pieces.Add((position, piece.Length));
            received.Write(piece.Span);
        });

        // Parts of odd lengths, as a file's blocks are.
        Random random = new(8);

        for (int done = 0; done < contents.Length;)
        {
            int length = Math.Min(random.Next(1, 700_001), contents.Length - done);
            aligned.Write(contents.AsSpan(done, length));
            done += length;
        }

        aligned.Flush();
        aligned.Flush();

        Harness.Check(received.ToArray().AsSpan().SequenceEqual(contents), "the same bytes in the same order");
        Harness.Check(pieces.All(piece => piece.Position % AlignedPieces.Alignment == 0), "every start on a boundary");
        Harness.Check(pieces.SkipLast(1).All(piece => piece.Length % AlignedPieces.Alignment == 0), "every length but the last a multiple");
        Harness.Equal(start + contents.Length, aligned.Position, "the end");
    }
}

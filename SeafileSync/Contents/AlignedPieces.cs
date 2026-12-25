namespace SeafileSync.Contents;

/// <summary>
/// Cuts what is read from a file into the pieces Windows accepts for a placeholder: each starts at a multiple of 4 KB
/// and is a multiple of 4 KB long, except the one that ends the file. The server's blocks start anywhere.
/// </summary>
/// <param name="offset">Where the read starts. A multiple of 4 KB, as Windows' requests are.</param>
/// <param name="deliver">Receives each piece and its position. The memory is reused afterwards.</param>
public sealed class AlignedPieces(long offset, Action<long, ReadOnlyMemory<byte>> deliver)
{
    public const int Alignment = 4096;

    /// <summary>Small enough to show progress on a slow line, large enough not to be a burden on a fast one.</summary>
    private const int PieceSize = 1024 * 1024;

    private readonly byte[] _buffer = new byte[PieceSize];
    private int _filled;

    /// <summary>Where the next byte belongs.</summary>
    public long Position { get; private set; } = offset;

    /// <summary>Takes the next part of the file and hands over every piece it completes.</summary>
    public void Write(ReadOnlySpan<byte> part)
    {
        while (part.Length > 0)
        {
            int taken = Math.Min(part.Length, PieceSize - _filled);
            part[..taken].CopyTo(_buffer.AsSpan(_filled));
            part = part[taken..];
            _filled += taken;
            Position += taken;

            if (_filled == PieceSize)
            {
                Flush();
            }
        }
    }

    /// <summary>Hands over what is left. Only valid at the end of the file or of an aligned request.</summary>
    public void Flush()
    {
        if (_filled > 0)
        {
            deliver(Position - _filled, _buffer.AsMemory(0, _filled));
            _filled = 0;
        }
    }
}

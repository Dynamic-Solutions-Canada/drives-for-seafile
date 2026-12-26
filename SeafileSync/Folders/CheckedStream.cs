using System.Security.Cryptography;

namespace SeafileSync.Folders;

/// <summary>
/// Works out a file's checksum while the file is read for another reason. Reading may begin anew, and what was read before
/// does not count twice.
/// </summary>
/// <param name="contents">The file, at its start. Closed together with this.</param>
internal sealed class CheckedStream(Stream contents) : Stream
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long _position;
    private long _hashed;
    private string? _checksum;

    /// <summary>The checksum. Null while the file was not read to its end.</summary>
    public string? Checksum => _checksum;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => contents.Length;

    public override long Position
    {
        get => _position;
        set => contents.Position = _position = value;
    }

    /// <summary>The checksum of contents that are in memory.</summary>
    public static string Of(ReadOnlySpan<byte> contents) => Convert.ToHexStringLower(SHA256.HashData(contents));

    /// <summary>The checksum of everything from here to the end.</summary>
    public static string Of(Stream contents) => Convert.ToHexStringLower(SHA256.HashData(contents));

    public override int Read(Span<byte> buffer) => Note(buffer, contents.Read(buffer));

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int read = await contents.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        return Note(buffer.Span, read);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => _position = contents.Seek(offset, origin);

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            contents.Dispose();
            _hash.Dispose();
        }

        base.Dispose(disposing);
    }

    private int Note(ReadOnlySpan<byte> buffer, int read)
    {
        long skipped = _hashed - _position;

        if (read > 0 && skipped >= 0 && skipped < read)
        {
            _hash.AppendData(buffer[(int)skipped..read]);
            _hashed += read - skipped;
        }
        else if (read == 0 && buffer.Length > 0 && _hashed == _position)
        {
            _checksum ??= Convert.ToHexStringLower(_hash.GetHashAndReset());
        }

        _position += read;
        return read;
    }
}

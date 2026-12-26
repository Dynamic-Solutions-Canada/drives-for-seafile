using Microsoft.Win32.SafeHandles;
using Windows.Win32.Storage.FileSystem;

namespace CloudDrives;

/// <summary>
/// The contents of a file while they are sent, which can take hours. The file is open only for the moment in which a portion
/// is read. If it stayed open, Windows would refuse every program that saves by putting a new file in its place.
/// </summary>
internal sealed class BriefFile : Stream
{
    /// <summary>How much is read at a time, so that the file is not opened for every few bytes.</summary>
    private const int Portion = 1024 * 1024;

    private readonly string _path;
    private readonly (string Id, long Written) _file;
    private readonly byte[] _buffer;

    /// <summary>Which part of the file the buffer holds.</summary>
    private long _start;
    private int _filled;

    /// <param name="path">The file. Nobody may be writing to it now.</param>
    /// <exception cref="IOException">It cannot be read, or is not there.</exception>
    public BriefFile(string path)
    {
        _path = path;
        using SafeFileHandle handle = Open();
        Length = RandomAccess.GetLength(handle);
        _file = Look(handle);
        _buffer = new byte[Math.Min(Length, Portion)];
    }

    /// <summary>The disk's own number for the file.</summary>
    public string Id => _file.Id;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length { get; }

    public override long Position { get; set; }

    /// <inheritdoc/>
    /// <exception cref="IOException">It is another file by now, or was changed. What was read before is of no use then.</exception>
    public override int Read(Span<byte> buffer)
    {
        if (Position >= Length || buffer.IsEmpty)
        {
            return 0;
        }

        if (Position < _start || Position >= _start + _filled)
        {
            Fill();
        }

        int offset = (int)(Position - _start);
        int count = Math.Min(buffer.Length, _filled - offset);
        _buffer.AsSpan(offset, count).CopyTo(buffer);
        Position += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Read(buffer.Span));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => Position + offset,
        _ => Length + offset,
    };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Reads the portion from the current position on.</summary>
    private void Fill()
    {
        using SafeFileHandle handle = Open();

        if (Look(handle) != _file || RandomAccess.GetLength(handle) != Length)
        {
            throw new IOException("The file changed while it was being sent.");
        }

        _filled = 0;
        _start = Position;

        while (_filled < _buffer.Length && RandomAccess.Read(handle, _buffer.AsSpan(_filled), _start + _filled) is var read and > 0)
        {
            _filled += read;
        }

        if (_filled == 0)
        {
            throw new EndOfStreamException("The file became shorter while it was being sent.");
        }
    }

    private SafeFileHandle Open()
    {
        try
        {
            return File.OpenHandle(Placeholders.LongPath(_path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (UnauthorizedAccessException e)
        {
            throw new IOException(e.Message, e);
        }
    }

    /// <summary>What tells the file from one that takes its place, and from itself with other contents.</summary>
    private static (string Id, long Written) Look(SafeFileHandle handle)
    {
        FILE_ID_INFO id = FileHandles.Get<FILE_ID_INFO>(handle, FILE_INFO_BY_HANDLE_CLASS.FileIdInfo);
        FILE_BASIC_INFO basic = FileHandles.Get<FILE_BASIC_INFO>(handle, FILE_INFO_BY_HANDLE_CLASS.FileBasicInfo);
        return (FileHandles.Name(id.FileId), basic.LastWriteTime);
    }
}

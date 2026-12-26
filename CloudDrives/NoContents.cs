namespace CloudDrives;

/// <summary>Stands behind a drive that is connected only to be taken away. Nobody gets anything from it any more.</summary>
internal sealed class NoContents : IDriveContents
{
    public static readonly NoContents Instance = new();

    private NoContents()
    {
    }

    public Task<bool> ListAsync(PlaceholderIdentity folder, string path, Question question, CancellationToken cancellation) => Task.FromResult(false);

    public Task ReadAsync(
        PlaceholderIdentity identity,
        long offset,
        long length,
        Func<long, ReadOnlyMemory<byte>, CancellationToken, ValueTask> deliver,
        CancellationToken cancellation) => Task.FromException(new IOException("The drive is being taken away."));

    public bool MayDelete(PlaceholderIdentity? item, string path, bool isMeant) => false;

    public ValueTask<bool> MayMoveAsync(PlaceholderIdentity? item, string path, string? target) => ValueTask.FromResult(false);
}

namespace CloudDrives;

/// <summary>Answers what Windows asks about a connected drive. Called on several threads at once.</summary>
internal interface IDriveContents
{
    /// <summary>Lists a folder that is being opened for the first time.</summary>
    /// <param name="folder">What the folder's placeholder stands for.</param>
    /// <param name="path">Where it is, relative to the drive, with backslashes.</param>
    /// <param name="question">Shows the items. By the time this returns, it has its last answer.</param>
    /// <param name="cancellation">Stops when nobody is waiting for the answer any more.</param>
    /// <returns>False, without an answer, when the server no longer has the folder.</returns>
    Task<bool> ListAsync(PlaceholderIdentity folder, string path, Question question, CancellationToken cancellation);

    /// <summary>Reads part of a file.</summary>
    /// <param name="identity">What the placeholder stands for.</param>
    /// <param name="offset">Where to start.</param>
    /// <param name="length">How much to read.</param>
    /// <param name="deliver">Receives the parts in order.</param>
    /// <param name="cancellation">Stops when nobody is waiting for the answer any more.</param>
    Task ReadAsync(
        PlaceholderIdentity identity,
        long offset,
        long length,
        Func<long, ReadOnlyMemory<byte>, CancellationToken, ValueTask> deliver,
        CancellationToken cancellation);

    /// <summary>
    /// Decides whether a person or program may delete something. Asked for a folder even when it is not empty, which
    /// Windows then finds out itself.
    /// </summary>
    /// <param name="item">What it stands for. Null for something this app did not make.</param>
    /// <param name="path">What is to be deleted, relative to the drive.</param>
    /// <param name="isMeant">True when Explorer deletes a folder nobody opened, which it asks the person about first.</param>
    bool MayDelete(PlaceholderIdentity? item, string path, bool isMeant);

    /// <summary>Decides whether a person or program may move or rename something.</summary>
    /// <param name="item">What it stands for. Null for something this app did not make.</param>
    /// <param name="path">What is to be moved, relative to the drive.</param>
    /// <param name="target">Where to, relative to the drive. Null when it would leave the drive.</param>
    /// <remarks>
    /// Windows keeps the item to itself until this is answered. Waiting here for anything that is done to it waits
    /// forever.
    /// </remarks>
    ValueTask<bool> MayMoveAsync(PlaceholderIdentity? item, string path, string? target);
}

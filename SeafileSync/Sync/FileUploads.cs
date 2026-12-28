using System.Collections.Concurrent;
using SeafileSync.Contents;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;

namespace SeafileSync.Sync;

/// <summary>What was sent of the files that a round wanted to send.</summary>
/// <param name="Sent">What was sent, by path.</param>
/// <param name="HasMore">Whether there was more than one round may save.</param>
/// <param name="NoSpace">Whether something did not fit on the server.</param>
/// <param name="Gone">Files that neither side has the contents of any more.</param>
internal sealed record UploadedFiles(IReadOnlyDictionary<string, SentFile> Sent, bool HasMore, bool NoSpace, IReadOnlyList<LocalNode> Gone);

/// <summary>
/// Sends the contents of new and changed files. They appear in the library only once a save refers to them, so nothing
/// here can leave the library half done.
/// </summary>
internal sealed class FileUploads(SyncClient client, ILocalFolder local, KnownContents known, TimeProvider clock, Transfers transfers)
{
    // One round saves at most this much, so that a large copy shows up on the server bit by bit, and what was sent
    // is not sent again if it is interrupted.
    private const int MostFiles = 200;
    private const long MostBytes = 256L * 1024 * 1024;

    // Files that the server has already only have to be read. There can be tens of thousands of them when a folder is joined
    // with one that has the same files, and each round looks through the folder again.
    private const int MostKnownFiles = 5000;
    private const long MostKnownBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// How many files to send side by side. For small files most of the time goes into waiting for answers, so one after
    /// another would take hours for the tens of thousands of files that a person's documents can be.
    /// </summary>
    private const int SideBySide = 6;

    /// <summary>
    /// Files larger than this, in bytes, are never sent side by side with each other, because each takes up memory for
    /// several of its parts.
    /// </summary>
    private const long SmallFile = 1024 * 1024;

    /// <summary>
    /// How long sending one file may take before its first parts are checked again. The server clears out parts that no
    /// file needs, and until the end these are such.
    /// </summary>
    private static readonly TimeSpan PartsAreSafeFor = TimeSpan.FromMinutes(10);

    private readonly FileSender _sender = new(client);

    /// <summary>What there is to say about each file of the round that is going on, or of the last one, by path.</summary>
    private volatile ConcurrentDictionary<string, UnsentReason> _reasons = [];

    /// <summary>
    /// How sending goes, by path: which files are being sent, and which could not be. This may be asked from any thread.
    /// </summary>
    public IReadOnlyDictionary<string, UnsentReason> Reasons => _reasons;

    /// <summary>Forgets how sending went, so that every file counts as one that merely has its turn later.</summary>
    public void Forget() => _reasons = [];

    /// <summary>Sends files, up to as much as one round may save.</summary>
    /// <param name="files">The files with contents that the server may not have.</param>
    /// <param name="rootId">The library's top folder in the state the server is in.</param>
    /// <param name="wasPutBack">
    /// Whether the server has an earlier state than before. A file that once came from it can then be newer than what it has.
    /// </param>
    /// <param name="cancellation">Stops sending. What was sent is not sent again the next time.</param>
    /// <exception cref="SeafileException">The server cannot be reached or refuses. Files that merely have to wait do not cause it.</exception>
    public async Task<UploadedFiles> SendAsync(IReadOnlyList<LocalNode> files, string rootId, bool wasPutBack, CancellationToken cancellation)
    {
        _reasons = new(StringComparer.OrdinalIgnoreCase);
        Batch batch = new(wasPutBack);
        bool hasSpace = await HasSpaceAsync(files, cancellation).ConfigureAwait(false);
        bool hasMore = false;
        List<Task<Outcome>> running = [];

        // Those whose contents came from the server are only asked about.
        using TransferQueue queue = transfers.Queue(TransferDirection.Upload, files.Count(IsNew));

        try
        {
            foreach ((int index, LocalNode file) in files.Index())
            {
                await NoteDownToAsync(running, file.Item.Size > SmallFile ? 0 : SideBySide - 1, batch).ConfigureAwait(false);

                if (batch.NewFiles + running.Count >= MostFiles || batch.NewBytes >= MostBytes || batch.Sent.Count >= MostKnownFiles || batch.KnownBytes >= MostKnownBytes)
                {
                    hasMore = true;
                    break;
                }

                // Space was asked for as many files as one round usually has.
                running.Add(SendInLineAsync(file, rootId, hasSpace && index < MostFiles, queue, cancellation));
            }

            await NoteDownToAsync(running, 0, batch).ConfigureAwait(false);
        }
        finally
        {
            // After a failure the others must not go on reading files that the next round may already be changing.
            await ((Task)Task.WhenAll(running)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        // Together, because many small files would otherwise need a request each.
        await client.SendObjectsAsync(batch.Records, cancellation).ConfigureAwait(false);
        return new UploadedFiles(batch.Sent, hasMore, batch.NoSpace, batch.Gone);
    }

    /// <inheritdoc cref="KnownContents.CompareAsync"/>
    public Task<(Dictionary<string, SentFile> Same, Dictionary<string, string> Others)> CompareAsync(IEnumerable<LocalNode> files, string rootId, CancellationToken cancellation) =>
        known.CompareAsync(files, local, rootId, cancellation);

    /// <summary>Notes everything that is done, and waits until at most so many are still being sent.</summary>
    private static async Task NoteDownToAsync(List<Task<Outcome>> running, int most, Batch batch)
    {
        while (running.Find(task => task.IsCompleted) is not null || running.Count > most)
        {
            Task<Outcome> done = await Task.WhenAny(running).ConfigureAwait(false);
            running.Remove(done);
            batch.Note(await done.ConfigureAwait(false));
        }
    }

    /// <summary>
    /// Asks whether everything this round may send fits on the server, which saves asking for each file. When it does
    /// not, some of it may still.
    /// </summary>
    private async Task<bool> HasSpaceAsync(IEnumerable<LocalNode> files, CancellationToken cancellation)
    {
        long[] sizes = [.. files.Where(IsNew).Take(MostFiles).Select(file => file.Item.Size)];

        if (sizes.Length < 2)
        {
            return false;
        }

        try
        {
            await client.CheckSpaceAsync(sizes.Sum(), cancellation).ConfigureAwait(false);
            return true;
        }
        catch (SeafileException e) when (e.Error == SeafileError.QuotaExceeded)
        {
            return false;
        }
    }

    /// <summary>Whether a file's contents are not known to have ever been on the server.</summary>
    private static bool IsNew(LocalNode file) => file.Item.ContentsId is null;

    private async Task<Outcome> SendInLineAsync(LocalNode node, string rootId, bool hasSpace, TransferQueue queue, CancellationToken cancellation)
    {
        try
        {
            return await TrySendAsync(node, rootId, hasSpace, cancellation).ConfigureAwait(false);
        }
        finally
        {
            if (IsNew(node))
            {
                queue.Done();
            }
        }
    }

    private async Task<Outcome> TrySendAsync(LocalNode node, string rootId, bool hasSpace, CancellationToken cancellation)
    {
        ConcurrentDictionary<string, UnsentReason> reasons = _reasons;
        string path = node.Path;
        reasons[path] = UnsentReason.Sending;

        try
        {
            Outcome outcome = await SendAsync(node, rootId, hasSpace, cancellation).ConfigureAwait(false);
            reasons[path] = outcome.File is null ? UnsentReason.InUse : UnsentReason.InLine;
            return outcome;
        }
        catch (SeafileException e) when (e.Error == SeafileError.QuotaExceeded)
        {
            // The rest of the round goes on: a smaller file may still fit, and deletions make room.
            reasons[path] = UnsentReason.NoSpace;
            return new Outcome(node) { NoSpace = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The file could not be read, so it waits. Trouble with the server is never one of these.
            reasons[path] = UnsentReason.InUse;
            return new Outcome(node);
        }
        catch
        {
            // Stopped, or the server is in trouble. The file has nothing to do with it.
            reasons[path] = UnsentReason.InLine;
            throw;
        }
    }

    /// <summary>Sends the contents of one file.</summary>
    /// <param name="node">The file.</param>
    /// <param name="rootId">The library's top folder in the state the server is in.</param>
    /// <param name="hasSpace">Whether the server has room for it as far as is known. Asked for it alone otherwise.</param>
    /// <param name="cancellation">Stops it.</param>
    private async Task<Outcome> SendAsync(LocalNode node, string rootId, bool hasSpace, CancellationToken cancellation)
    {
        LocalItem item = node.Item;
        Outcome waits = new(node);
        bool wasStored = item.ContentsId is not null;

        if (item.ContentsId is { } stored && await IsStoredAsync(stored, cancellation).ConfigureAwait(false))
        {
            return waits with { File = new SentFile(stored, item.Size, item.Modified, item.NewDateStamp) };
        }

        if (wasStored && item.IsOnline)
        {
            // Neither side has it any more, so what is shown here can never be opened again.
            return waits with { IsGone = true };
        }

        using LocalFile? file = local.Open(node.Path);

        if (file is null)
        {
            return waits;
        }

        if (!wasStored && await known.FindAsync(node, file, rootId, cancellation).ConfigureAwait(false) is { } same)
        {
            return file.IsCopy || local.IsStill(node.Path, file.Stamp) ? waits with { File = new SentFile(same, file.Size, file.Modified, file.Stamp) } : waits;
        }

        if (!hasSpace || file.Size > item.Size)
        {
            await client.CheckSpaceAsync(file.Size, cancellation).ConfigureAwait(false);
        }

        long start = clock.GetTimestamp();
        FileObject contents;

        using (transfers.Begin(TransferDirection.Upload, node))
        {
            contents = await _sender.SendAsync(file.Contents, cancellation).ConfigureAwait(false);
        }

        if (!file.IsCopy && !local.IsStill(node.Path, file.Stamp))
        {
            // It changed while it was read, so what was sent may be half of one version and half of another.
            return waits;
        }

        if (clock.GetElapsedTime(start) >= PartsAreSafeFor && (await client.FindMissingBlocksAsync(contents.BlockIds, cancellation).ConfigureAwait(false)).Count > 0)
        {
            // The next round sends only what is missing, and takes no longer than that.
            return waits;
        }

        (string id, byte[] record) = contents.Write();
        return waits with { File = new SentFile(id, contents.Size, file.Modified, file.Stamp) { WasForgotten = wasStored }, Record = record };
    }

    /// <summary>
    /// Whether the server still has a file's contents. It clears out what no state of the library needs any more, so
    /// something that was deleted a while ago may be gone.
    /// </summary>
    private async Task<bool> IsStoredAsync(string fileId, CancellationToken cancellation)
    {
        if (fileId == ObjectId.Empty)
        {
            return true;
        }

        if ((await client.FindMissingObjectsAsync([fileId], cancellation).ConfigureAwait(false)).Count > 0)
        {
            return false;
        }

        FileObject file = await client.GetFileAsync(fileId, cancellation).ConfigureAwait(false);
        return (await client.FindMissingBlocksAsync(file.BlockIds, cancellation).ConfigureAwait(false)).Count == 0;
    }

    /// <summary>How sending one file ended. With nothing but the file, it has to wait.</summary>
    private sealed record Outcome(LocalNode Node)
    {
        public SentFile? File { get; init; }

        /// <summary>What the server has to know about the file before it can be saved. Null when it does already.</summary>
        public byte[]? Record { get; init; }

        public bool NoSpace { get; init; }

        public bool IsGone { get; init; }
    }

    /// <summary>Gathers how the files of one round ended.</summary>
    /// <param name="wasPutBack">Whether what came from the server before is not merely an old version of what it has.</param>
    private sealed class Batch(bool wasPutBack)
    {
        public Dictionary<string, SentFile> Sent { get; } = [];

        public Dictionary<string, byte[]> Records { get; } = [];

        public List<LocalNode> Gone { get; } = [];

        /// <summary>How many files, and how much of them in bytes, the server did not have.</summary>
        public int NewFiles { get; private set; }

        public long NewBytes { get; private set; }

        /// <summary>How much of the files was only read, because the server has them already, in bytes.</summary>
        public long KnownBytes { get; private set; }

        public bool NoSpace { get; private set; }

        public void Note(Outcome outcome)
        {
            NoSpace |= outcome.NoSpace;

            if (outcome.IsGone)
            {
                Gone.Add(outcome.Node);
            }

            if (outcome.File is not { } file)
            {
                return;
            }

            Sent[outcome.Node.Path] = file with { Key = outcome.Node.Key, WasForgotten = file.WasForgotten || wasPutBack };

            if (outcome.Record is not { } record)
            {
                KnownBytes += file.Stamp is null ? 0 : file.Size;
                return;
            }

            NewFiles++;
            NewBytes += file.Size;

            if (file.Id != ObjectId.Empty)
            {
                Records[file.Id] = record;
            }
        }
    }
}

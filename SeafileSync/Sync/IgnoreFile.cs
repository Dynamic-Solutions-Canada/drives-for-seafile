using System.Text;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>Reads the library's list of what to leave out, and reads it again whenever that changes.</summary>
/// <param name="client">The connection to the library.</param>
/// <param name="tree">Reads the library's folders.</param>
/// <param name="local">The folder on this computer.</param>
/// <param name="cloudPath">The folder in the library that is synced. Empty for all of it.</param>
internal sealed class IgnoreFile(SyncClient client, LibraryTree tree, ILocalFolder local, string cloudPath)
{
    /// <summary>The contents that <see cref="_known"/> was read from.</summary>
    private string? _knownId;

    private IgnoreRules _known = IgnoreRules.None;

    /// <summary>
    /// Finds out what to leave out in a state of the library. What the list on this computer says counts as well, also before
    /// it was sent: what it leaves out would otherwise be sent together with it.
    /// </summary>
    /// <param name="rootId">The library's top folder in that state.</param>
    /// <param name="cancellation">Stops any requests this needs.</param>
    public async Task<IgnoreRules> ReadAsync(string rootId, CancellationToken cancellation)
    {
        IgnoreRules there = await ReadThereAsync(rootId, cancellation).ConfigureAwait(false);
        return cloudPath.Length == 0 ? there.With(await ReadHereAsync(cancellation).ConfigureAwait(false)) : there;
    }

    private async Task<IgnoreRules> ReadThereAsync(string rootId, CancellationToken cancellation)
    {
        FolderObject top = await tree.ReadAsync(rootId, cancellation).ConfigureAwait(false);
        FolderEntry? file = top.Entries.FirstOrDefault(entry => !entry.IsFolder && entry.Name.Equals(IgnoreRules.FileName, StringComparison.OrdinalIgnoreCase));

        if (file is null)
        {
            return IgnoreRules.None;
        }

        if (file.Id != _knownId)
        {
            _known = await ReadContentsAsync(file, cancellation).ConfigureAwait(false);
            _knownId = file.Id;
        }

        return _known;
    }

    private async Task<IgnoreRules> ReadContentsAsync(FolderEntry file, CancellationToken cancellation)
    {
        if (file.Size is 0 or > IgnoreRules.LongestFile)
        {
            return IgnoreRules.None;
        }

        FileObject contents = await client.GetFileAsync(file.Id, cancellation).ConfigureAwait(false);
        List<byte> bytes = [];

        foreach (string block in contents.BlockIds)
        {
            bytes.AddRange(await client.GetBlockAsync(block, cancellation).ConfigureAwait(false));
        }

        return IgnoreRules.Parse(Encoding.UTF8.GetString([.. bytes]), cloudPath);
    }

    private async Task<IgnoreRules> ReadHereAsync(CancellationToken cancellation)
    {
        try
        {
            using LocalFile? file = local.Open(IgnoreRules.FileName);

            if (file is null || file.Size > IgnoreRules.LongestFile)
            {
                return IgnoreRules.None;
            }

            using StreamReader reader = new(file.Contents, Encoding.UTF8);
            return IgnoreRules.Parse(await reader.ReadToEndAsync(cancellation).ConfigureAwait(false), cloudPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Sending what it leaves out cannot be taken back, so everything waits until it can be read.
            throw new SeafileException(SeafileError.UnexpectedAnswer, $"{IgnoreRules.FileName} cannot be read: {e.Message}");
        }
    }
}

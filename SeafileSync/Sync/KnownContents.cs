using System.Buffers;
using System.Security.Cryptography;
using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Protocol;
using SeafileSync.Trees;

namespace SeafileSync.Sync;

/// <summary>
/// Recognises a file that the server has already although its ID says otherwise. The ID depends on where a file was cut
/// into parts, and each Seafile program cuts large files in its own way. Without this, a folder that another program
/// synced before would get a second copy of every large file in it.
/// </summary>
internal sealed class KnownContents(SyncClient client, LibraryTree tree, SyncedTree synced)
{
    /// <summary>No Seafile program ever cut files up to this length, in bytes. Their IDs say all there is to know.</summary>
    private const long NeverCut = 256 * 1024;

    private const int ReadLength = 1024 * 1024;

    /// <summary>
    /// Compares files that may not be sent with what the server has in their places. An ordinary folder can have been a copy
    /// of a read-only one before this app came.
    /// </summary>
    /// <param name="files">New files.</param>
    /// <param name="local">The folder they are in.</param>
    /// <param name="rootId">The library's top folder in the state the server is in.</param>
    /// <param name="cancellation">Stops it.</param>
    /// <returns>
    /// Those that the server has, by path, and the stamps of those of which it has another version, by path. The rest is not
    /// there, or could not be read now.
    /// </returns>
    public async Task<(Dictionary<string, SentFile> Same, Dictionary<string, string> Others)> CompareAsync(
        IEnumerable<LocalNode> files,
        ILocalFolder local,
        string rootId,
        CancellationToken cancellation)
    {
        Dictionary<string, SentFile> same = [];
        Dictionary<string, string> others = [];

        foreach (IGrouping<LocalNode, LocalNode> folder in files.GroupBy(file => file.Parent!))
        {
            if (PathOnServer(folder.Key) is not { } path || await tree.ListAsync(rootId, path, cancellation).ConfigureAwait(false) is not { } view)
            {
                continue;
            }

            foreach (LocalNode node in folder)
            {
                if (view.Items.GetValueOrDefault(node.Item.Name) is not { IsFolder: false } there)
                {
                    continue;
                }

                try
                {
                    using LocalFile? file = local.Open(node.Path);

                    if (file is null)
                    {
                        continue;
                    }

                    bool isSame = file.Size == there.Size && await IsSameAsync(file, there, cancellation).ConfigureAwait(false);

                    if (!file.IsCopy && !local.IsStill(node.Path, file.Stamp))
                    {
                        continue;
                    }

                    if (isSame)
                    {
                        same.Add(node.Path, new SentFile(there.Id, file.Size, there.Modified, file.Stamp) { Key = node.Key });
                    }
                    else
                    {
                        others.Add(node.Path, file.Stamp);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // It cannot be read now, so nothing is known about it.
                }
            }
        }

        return (same, others);
    }

    private async Task<bool> IsSameAsync(LocalFile file, FolderEntry there, CancellationToken cancellation)
    {
        if (file.Size > NeverCut)
        {
            FileObject known = await client.GetFileAsync(there.Id, cancellation).ConfigureAwait(false);
            long[] lengths = await client.GetBlockSizesAsync(there.Id, cancellation).ConfigureAwait(false);
            return lengths.Length == known.BlockIds.Count && await ConsistsOfAsync(file.Contents, known.BlockIds, lengths, cancellation).ConfigureAwait(false);
        }

        byte[] contents = new byte[file.Size];
        await file.Contents.ReadExactlyAsync(contents, cancellation).ConfigureAwait(false);
        return new FileObject(contents.Length, contents.Length == 0 ? [] : [ObjectId.For(contents)]).Write().Id == there.Id;
    }

    /// <summary>Compares a file here with the one the server has in its place.</summary>
    /// <param name="node">The file.</param>
    /// <param name="file">Its contents, from the start. They are at the start again afterwards.</param>
    /// <param name="rootId">The library's top folder in the state the server is in.</param>
    /// <param name="cancellation">Stops it.</param>
    /// <returns>The ID by which the server knows these contents. Null when it does not have them there, or cannot say.</returns>
    public async Task<string?> FindAsync(LocalNode node, LocalFile file, string rootId, CancellationToken cancellation)
    {
        if (file.Size <= NeverCut)
        {
            return null;
        }

        FolderEntry? there = node.Synced?.Entry ?? await FindThereAsync(node, rootId, cancellation).ConfigureAwait(false);

        if (there is null || there.IsFolder || there.Size != file.Size)
        {
            return null;
        }

        try
        {
            FileObject known = await client.GetFileAsync(there.Id, cancellation).ConfigureAwait(false);
            long[] lengths = await client.GetBlockSizesAsync(there.Id, cancellation).ConfigureAwait(false);
            bool isSame = lengths.Length == known.BlockIds.Count && await ConsistsOfAsync(file.Contents, known.BlockIds, lengths, cancellation).ConfigureAwait(false);
            return isSame ? there.Id : null;
        }
        catch (SeafileException e) when (e.Error is SeafileError.NotFound or SeafileError.ServerFault or SeafileError.UnexpectedAnswer)
        {
            // An older version may be gone from the server. Sending the file is right in any case, only slower.
            return null;
        }
        finally
        {
            file.Contents.Position = 0;
        }
    }

    /// <summary>What the server has where a new file is here.</summary>
    private async Task<FolderEntry?> FindThereAsync(LocalNode node, string rootId, CancellationToken cancellation)
    {
        FolderView? folder = PathOnServer(node.Parent!) is { } path
            ? await tree.ListAsync(rootId, path, cancellation).ConfigureAwait(false)
            : null;
        return folder?.Items.GetValueOrDefault(node.Item.Name);
    }

    /// <summary>Where a folder is on the server. One that is new here goes by its name, as it will when it is saved.</summary>
    private string? PathOnServer(LocalNode folder) => folder.Key is { } key
        ? synced.PathOf(key)
        : PathOnServer(folder.Parent!) is { } around ? LibraryTree.Join(around, folder.Item.Name) : null;

    /// <summary>Whether contents are these parts, one after another, and nothing more. Stops at the first difference.</summary>
    private static async Task<bool> ConsistsOfAsync(Stream contents, IReadOnlyList<string> ids, IReadOnlyList<long> lengths, CancellationToken cancellation)
    {
        // SHA-1 is Seafile's format; see ObjectId. A part can be of any length, so it is not read as a whole.
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadLength);

        try
        {
            for (int i = 0; i < ids.Count; i++)
            {
                for (long left = lengths[i]; left > 0;)
                {
                    int read = await contents.ReadAsync(buffer.AsMemory(0, (int)Math.Min(left, buffer.Length)), cancellation).ConfigureAwait(false);

                    if (read == 0)
                    {
                        return false;
                    }

                    hash.AppendData(buffer, 0, read);
                    left -= read;
                }

                if (Convert.ToHexStringLower(hash.GetHashAndReset()) != ids[i])
                {
                    return false;
                }
            }

            return await contents.ReadAsync(buffer.AsMemory(0, 1), cancellation).ConfigureAwait(false) == 0;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

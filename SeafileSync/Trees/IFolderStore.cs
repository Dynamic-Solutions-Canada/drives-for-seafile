using System.Collections.Concurrent;

namespace SeafileSync.Trees;

/// <summary>
/// Keeps folder records that were already fetched. A record never changes, because its ID is made from its
/// contents, so anything kept stays right and lets folders be listed without the server.
/// </summary>
public interface IFolderStore
{
    /// <summary>Returns the record, or null when it is not kept.</summary>
    byte[]? Find(string id);

    void Add(IReadOnlyCollection<KeyValuePair<string, byte[]>> records);
}

/// <summary>Keeps folder records only for as long as the program runs.</summary>
public sealed class MemoryFolderStore : IFolderStore
{
    private readonly ConcurrentDictionary<string, byte[]> _records = [];

    public byte[]? Find(string id) => _records.GetValueOrDefault(id);

    public void Add(IReadOnlyCollection<KeyValuePair<string, byte[]>> records)
    {
        foreach ((string id, byte[] contents) in records)
        {
            _records[id] = contents;
        }
    }
}

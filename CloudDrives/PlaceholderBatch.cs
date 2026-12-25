using System.Runtime.InteropServices;
using SeafileSync.Local;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.CloudFilters;

namespace CloudDrives;

/// <summary>
/// Describes new placeholders in the form Windows reads, and keeps the names and identities they point to in memory
/// that does not move until disposed of.
/// </summary>
internal sealed unsafe class PlaceholderBatch : IDisposable
{
    private readonly List<nint> _memory = [];
    private readonly IReadOnlyList<SyncedItem> _items;

    public PlaceholderBatch(string libraryId, IReadOnlyList<SyncedItem> items)
    {
        _items = items;
        Infos = new CF_PLACEHOLDER_CREATE_INFO[items.Count];

        for (int i = 0; i < items.Count; i++)
        {
            byte[] identity = PlaceholderIdentity.For(libraryId, items[i]).ToBytes();

            Infos[i] = new CF_PLACEHOLDER_CREATE_INFO
            {
                RelativeFileName = (char*)Keep(Marshal.StringToHGlobalUni(items[i].Name)),
                FsMetadata = Placeholders.MetadataOf(items[i].Entry),
                FileIdentity = (void*)Copy(identity),
                FileIdentityLength = (uint)identity.Length,
                Flags = CF_PLACEHOLDER_CREATE_FLAGS.CF_PLACEHOLDER_CREATE_FLAG_MARK_IN_SYNC,
            };
        }
    }

    public CF_PLACEHOLDER_CREATE_INFO[] Infos { get; }

    /// <summary>Lists what Windows did not make, with its reason for each.</summary>
    /// <param name="processed">How many items Windows got to.</param>
    /// <param name="otherwise">The reason for those it did not get to.</param>
    public IReadOnlyList<(SyncedItem Item, HRESULT Reason)> Refused(int processed, HRESULT otherwise)
    {
        List<(SyncedItem, HRESULT)> refused = [];

        for (int i = 0; i < _items.Count; i++)
        {
            HRESULT reason = i < processed ? Infos[i].Result : otherwise;

            if (reason.Failed)
            {
                refused.Add((_items[i], reason));
            }
        }

        return refused;
    }

    public void Dispose()
    {
        foreach (nint pointer in _memory)
        {
            Marshal.FreeHGlobal(pointer);
        }

        _memory.Clear();
    }

    private nint Copy(byte[] bytes)
    {
        nint pointer = Keep(Marshal.AllocHGlobal(bytes.Length));
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        return pointer;
    }

    private nint Keep(nint pointer)
    {
        _memory.Add(pointer);
        return pointer;
    }
}

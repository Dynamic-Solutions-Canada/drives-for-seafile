using SeafileSync.Local;
using SeafileSync.Protocol;

namespace SeafileSync.Sync;

/// <summary>
/// Keeps programs on this computer from changing what the server would not take: files that somebody else has locked, and
/// folders that may only be read. A program then says so when the file is opened, and not after an hour of work.
/// </summary>
/// <param name="synced">What both sides last agreed on.</param>
/// <param name="local">The library's folder.</param>
public sealed class ItemProtection(SyncedTree synced, IDocumentFolder local)
{
    private readonly Lock _turn = new();

    /// <summary>What was set since the app started, so that it is not set again each time.</summary>
    private readonly Dictionary<long, ItemAccess> _set = [];

    /// <summary>Protects what the rules say, and frees what they no longer do. What is not shown yet follows later.</summary>
    public void Update(ChangeRules rules)
    {
        lock (_turn)
        {
            Dictionary<long, ItemAccess> wanted = Wanted(rules);

            foreach ((long key, ItemAccess access) in wanted.Where(item => _set.GetValueOrDefault(item.Key) != item.Value))
            {
                // Written down first, so that it is undone one day whatever happens next.
                synced.Mark(key, ItemMark.Protected);
                Set(key, access);
            }

            foreach (long key in synced.MarkedAs(ItemMark.Protected).Where(key => !wanted.ContainsKey(key)))
            {
                if (synced.Find(key) is null || Set(key, ItemAccess.AsUsual))
                {
                    _set.Remove(key);
                    synced.Unmark(key, ItemMark.Protected);
                }
            }
        }
    }

    private Dictionary<long, ItemAccess> Wanted(ChangeRules rules)
    {
        Dictionary<long, ItemAccess> wanted = [];

        foreach (FileLock file in rules.Locks.Where(file => !file.IsMine))
        {
            if (synced.FindAt(file.Path) is { IsFolder: false } item)
            {
                wanted[item.Key] = ItemAccess.ReadOnly;
            }
        }

        foreach (string path in rules.Rights.Select(right => right.Path).Where(path => path.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (synced.FindAt(path) is { IsFolder: true } item)
            {
                wanted[item.Key] = rules.IsReadOnly(path) ? ItemAccess.ReadOnly : ItemAccess.Writable;
            }
        }

        return wanted;
    }

    private bool Set(long key, ItemAccess access)
    {
        if (synced.Find(key) is not { } item || synced.PathOf(key) is not { } path || !local.SetAccess(path, item, access))
        {
            return false;
        }

        _set[key] = access;
        return true;
    }
}

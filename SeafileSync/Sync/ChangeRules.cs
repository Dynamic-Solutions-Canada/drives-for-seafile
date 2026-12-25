using SeafileSync.Protocol;

namespace SeafileSync.Sync;

/// <summary>
/// What in a library this account may not change for now: files that somebody else has locked, and folders that it may
/// only read.
/// </summary>
/// <remarks>
/// The server refuses a whole save because of one such change in it, and lets anyone delete or rename a locked file. So
/// both have to be known here: what may not be changed is left out of the save, and waits.
/// </remarks>
public sealed class ChangeRules
{
    /// <summary>Nothing is locked or read-only.</summary>
    public static readonly ChangeRules None = new([], []);

    /// <summary>For a library that the account may only read.</summary>
    public static readonly ChangeRules ReadingOnly = new([], [new FolderRight(string.Empty, CanWrite: false, IsPersonal: true)]);

    private readonly HashSet<string> _locked;
    private readonly HashSet<string> _mine;
    private readonly Dictionary<string, bool> _personal;
    private readonly Dictionary<string, bool> _groups;

    /// <param name="locks">The locked files. Those of this account hold nobody here back.</param>
    /// <param name="rights">The folders with rights of their own.</param>
    public ChangeRules(IReadOnlyCollection<FileLock> locks, IReadOnlyCollection<FolderRight> rights)
    {
        (Locks, Rights) = (locks, rights);
        _locked = locks.Where(file => !file.IsMine).Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _mine = locks.Where(file => file.IsMine).Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _personal = ByFolder(rights.Where(right => right.IsPersonal));
        _groups = ByFolder(rights.Where(right => !right.IsPersonal));
    }

    public IReadOnlyCollection<FileLock> Locks { get; }

    public IReadOnlyCollection<FolderRight> Rights { get; }

    /// <summary>Whether nothing at all is held back.</summary>
    public bool IsEmpty => _locked.Count == 0 && _personal.Count == 0 && _groups.Count == 0;

    /// <summary>Whether somebody else has locked a file.</summary>
    /// <param name="path">The file on the server, with forward slashes.</param>
    public bool IsLocked(string path) => _locked.Contains(path);

    /// <summary>Whether this account has locked a file, here or on another computer.</summary>
    public bool IsMine(string path) => _mine.Contains(path);

    /// <summary>Whether something is, or would be, in a folder that may only be read, or is such a folder itself.</summary>
    /// <param name="path">The item on the server, with forward slashes. Empty for the library itself.</param>
    public bool IsReadOnly(string path) => (NearestRight(_personal, path) ?? NearestRight(_groups, path)) == false;

    /// <summary>Whether a file may get other contents, and a file or folder another name or place.</summary>
    public bool MayChange(string path) => !IsLocked(path) && !IsReadOnly(path);

    /// <summary>
    /// Whether something may be deleted. A folder may not while anything in it is to stay, because the server would
    /// delete that as well.
    /// </summary>
    public bool MayDelete(string path) =>
        MayChange(path)
        && !_locked.Any(file => IsIn(file, path))
        && !_personal.Keys.Concat(_groups.Keys).Any(folder => IsIn(folder, path) && IsReadOnly(folder));

    /// <summary>
    /// The same rules and one more, for something the server refused although it had not said so before.
    /// </summary>
    public ChangeRules With(string refused, bool isLock) => isLock
        ? new ChangeRules([.. Locks, new FileLock(refused, IsMine: false)], Rights)
        : new ChangeRules(Locks, [.. Rights.Where(right => right.Path != refused), new FolderRight(refused, CanWrite: false, IsPersonal: true)]);

    /// <summary>Whether both hold the same back.</summary>
    public bool IsSameAs(ChangeRules other) => Locks.ToHashSet().SetEquals(other.Locks) && Rights.ToHashSet().SetEquals(other.Rights);

    private static bool IsIn(string path, string folder) =>
        folder.Length == 0 || (path.Length > folder.Length && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));

    /// <summary>Somebody in several groups may do what any one of them may.</summary>
    private static Dictionary<string, bool> ByFolder(IEnumerable<FolderRight> rights) => rights
        .GroupBy(right => right.Path, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.Any(right => right.CanWrite), StringComparer.OrdinalIgnoreCase);

    /// <summary>What the closest folder with a right of its own says, or null when there is none.</summary>
    private static bool? NearestRight(Dictionary<string, bool> rights, string path)
    {
        if (rights.Count == 0)
        {
            return null;
        }

        for (string current = path; ; current = current.LastIndexOf('/') is >= 0 and int slash ? current[..slash] : string.Empty)
        {
            if (rights.TryGetValue(current, out bool canWrite))
            {
                return canWrite;
            }

            if (current.Length == 0)
            {
                return null;
            }
        }
    }
}

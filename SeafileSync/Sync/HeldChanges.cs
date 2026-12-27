using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>
/// Tells which of this computer's changes may not be sent now. Such a change stays here until the rules allow it, and
/// holds up nothing else.
/// </summary>
/// <param name="rules">What may not be changed.</param>
/// <param name="synced">What both sides last agreed on, which has the names the server knows things by.</param>
internal sealed class HeldChanges(ChangeRules rules, SyncedTree synced)
{
    /// <summary>What was moved here and has to stay where it was on the server, by key.</summary>
    private IReadOnlyCollection<long> _staying = [];

    /// <summary>What was moved to other libraries and is not there on the server yet. Null when that cannot be told now.</summary>
    private IReadOnlyCollection<long>? _elsewhere = [];

    /// <summary>
    /// Notes what was moved to other libraries and not sent from there yet. Until then this library has the only copy on
    /// the server, so it is not deleted.
    /// </summary>
    /// <param name="keys">Its keys, or null when it cannot be told now, and then nothing is deleted.</param>
    public void NoteElsewhere(IReadOnlyCollection<long>? keys) => _elsewhere = keys;

    /// <summary>
    /// Notes which moves have to wait. The server still has those things where they were, so no folder around them is
    /// deleted there. This is asked for anew each time the folder was looked at.
    /// </summary>
    public void NoteStaying(LocalScan scan) =>
        _staying = [.. scan.Nodes.Where(node => node.IsMoved && HoldsMove(node)).Select(node => node.Synced!.Key)];

    /// <summary>
    /// Whether an item has a name that is never shown on any computer. The server keeps the name it has: with the new one,
    /// the file would look deleted there, and would then be deleted here.
    /// </summary>
    public static bool HasUnusableName(LocalNode node) =>
        node.Synced is { } known && known.Name != node.Item.Name
        && ((!node.IsFolder && LocalNames.IsPerComputerFile(node.Item.Name)) || LocalNames.Check(node.Item.Name) != NameProblem.None);

    /// <summary>Whether a new item, or a file's new contents, have to wait.</summary>
    public bool HoldsContents(LocalNode node) =>
        !rules.IsEmpty && (node.Synced is { } known ? !MayChange(known.Key) : rules.IsReadOnly(FolderOnServer(node)));

    /// <summary>Whether an item's new name or place has to wait.</summary>
    public bool HoldsMove(LocalNode node) => HasUnusableName(node) || IsMoveRefused(node);

    private bool IsMoveRefused(LocalNode node) => !rules.IsEmpty && (!MayChange(node.Synced!.Key) || rules.IsReadOnly(FolderOnServer(node)));

    /// <summary>Whether a deletion has to wait.</summary>
    public bool HoldsDeletion(SyncedItem gone) => IsElsewhere(gone) || IsRefused(gone);

    /// <summary>Whether something that is gone here, or anything in it, has yet to reach the library it was moved to.</summary>
    public bool IsElsewhere(SyncedItem gone) => _elsewhere?.Any(key => synced.IsAtOrIn(key, gone.Key)) ?? true;

    /// <summary>The folders in which something has to wait.</summary>
    /// <param name="scan">What changed here.</param>
    /// <param name="count">How many changes there are that have to.</param>
    public IReadOnlySet<string> FindFolders(LocalScan scan, out int count)
    {
        LocalNode[] nodes = [.. scan.Nodes.Where(IsHeld)];
        SyncedItem[] gone = [.. scan.Missing.Where(IsRefused)];
        count = nodes.Length + gone.Length;
        return nodes.Select(node => node.Parent!.Path).Concat(gone.Select(item => scan.PathOf(item.Parent)).OfType<string>()).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether anything changed here that can be sent.</summary>
    public bool LeavesAny(LocalScan scan) =>
        scan.Missing.Any(gone => !HoldsDeletion(gone))
        || scan.Nodes.Any(node => (node.IsMoved && !HoldsMove(node)) || ((node.IsNew || node.IsChanged) && !HoldsContents(node)));

    /// <summary>
    /// Whether there is anything this app put here itself and does not know any more, because what it remembered was
    /// lost. Comparing it with the server changes nothing there, so that need not wait.
    /// </summary>
    /// <param name="scan">What is here.</param>
    /// <param name="isOrdinary">
    /// Whether it is an ordinary folder. Its files can be the server's already, and nothing on them says so.
    /// </param>
    public bool HasForgotten(LocalScan scan, bool isOrdinary) => scan.Nodes.Any(node => node.IsNew && (isOrdinary || node.Item.Key is not null) && HoldsContents(node));

    private bool IsHeld(LocalNode node) => (node.IsMoved && HoldsMove(node)) || ((node.IsNew || node.IsChanged) && HoldsContents(node));

    /// <summary>
    /// Whether the rules do not let something be deleted, or something that was in it could not be moved on the server and
    /// would be deleted with it.
    /// </summary>
    public bool IsRefused(SyncedItem gone) =>
        _staying.Any(key => synced.IsAtOrIn(key, gone.Key))
        || (!rules.IsEmpty && synced.PathOf(gone.Key) is { } path && !rules.MayDelete(path));

    private bool MayChange(long key) => synced.PathOf(key) is not { } path || rules.MayChange(path);

    /// <summary>Where the folder that something is in now is on the server. A new one counts as the folder around it.</summary>
    private string FolderOnServer(LocalNode node)
    {
        LocalNode folder = node.Parent!;

        while (folder.Key is null)
        {
            folder = folder.Parent!;
        }

        return synced.PathOf(folder.Key.Value) ?? string.Empty;
    }
}

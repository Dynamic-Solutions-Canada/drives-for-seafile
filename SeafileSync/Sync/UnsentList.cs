using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>Puts what changed here and is not on the server yet into a list that a person can read.</summary>
internal static class UnsentList
{
    /// <param name="scan">What changed here.</param>
    /// <param name="held">What of it may not be sent now.</param>
    /// <param name="uploads">How sending goes, by path.</param>
    /// <param name="needsAnswer">Whether deletions are held until the person agrees.</param>
    public static IReadOnlyList<UnsentItem> From(LocalScan scan, HeldChanges held, IReadOnlyDictionary<string, UnsentReason> uploads, bool needsAnswer)
    {
        // A new folder with something in it goes without saying.
        HashSet<LocalNode> filled = [.. scan.Nodes.Select(node => node.Parent).OfType<LocalNode>()];
        List<UnsentItem> items = [];

        foreach (LocalNode node in scan.Nodes)
        {
            if (node.IsNew || node.IsChanged)
            {
                if (!node.IsFolder || !filled.Contains(node))
                {
                    UnsentReason reason = held.HoldsContents(node) ? UnsentReason.NotAllowed : uploads.GetValueOrDefault(node.Path);
                    items.Add(new UnsentItem(node.Path, node.IsFolder, node.IsNew ? UnsentChange.Added : UnsentChange.Edited, reason));
                }
            }
            else if (node.IsMoved)
            {
                items.Add(new UnsentItem(node.Path, node.IsFolder, UnsentChange.Moved, ReasonFor(node, held)));
            }
        }

        foreach (SyncedItem gone in scan.Missing)
        {
            UnsentReason reason = held.IsRefused(gone) ? UnsentReason.NotAllowed : needsAnswer ? UnsentReason.NeedsAnswer : UnsentReason.InLine;
            items.Add(new UnsentItem(scan.PlaceOf(gone), gone.IsFolder, UnsentChange.Deleted, reason));
        }

        items.AddRange(scan.Unreadable.Select(folder => new UnsentItem(folder, IsFolder: true, UnsentChange.Unknown, UnsentReason.Unreadable)));
        return [.. items.OrderBy(item => item.Path, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Why a move waits.</summary>
    private static UnsentReason ReasonFor(LocalNode moved, HeldChanges held) =>
        HeldChanges.HasUnusableName(moved) ? UnsentReason.UnusableName
        : held.HoldsMove(moved) ? UnsentReason.NotAllowed
        : UnsentReason.InLine;
}

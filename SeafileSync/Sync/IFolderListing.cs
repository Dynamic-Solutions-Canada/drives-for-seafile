using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>
/// A folder that was never opened and holds something all the same, because it was moved there. Windows lets that happen
/// without asking what else is in the folder.
/// </summary>
/// <param name="Path">Where it is in the library.</param>
/// <param name="Key">The key it is known by.</param>
/// <param name="Listing">Shows the rest of its contents.</param>
public sealed record FilledFolder(string Path, long Key, IFolderListing Listing);

/// <summary>A folder on this computer that is about to show its contents for the first time.</summary>
public interface IFolderListing
{
    /// <summary>True when it was listed in the meantime, as when two programs open it at once.</summary>
    bool IsListed { get; }

    /// <summary>Shows these items. Some may be there already, from a listing that was interrupted.</summary>
    /// <returns>The items that could not be shown. They are kept apart, or they would later look deleted.</returns>
    IReadOnlyCollection<SyncedItem> Show(IReadOnlyList<SyncedItem> items);

    /// <summary>Says that this was everything. Only from then on does the folder count as listed.</summary>
    void Complete();
}

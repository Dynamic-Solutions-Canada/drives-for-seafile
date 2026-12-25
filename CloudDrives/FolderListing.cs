using SeafileSync.Local;
using SeafileSync.Sync;

namespace CloudDrives;

/// <summary>Lists a folder whose contents were never shown here, whether or not somebody is opening it.</summary>
/// <param name="local">The library the folder is in.</param>
/// <param name="fullPath">The folder.</param>
/// <param name="question">Windows' question about it when somebody is opening it, otherwise null.</param>
internal sealed class FolderListing(PlaceholderFolder local, string fullPath, Question? question) : IFolderListing
{
    private bool _isAnswered;

    public bool IsListed => PlaceholderFolder.IsListedFolder(fullPath);

    public IReadOnlyCollection<SyncedItem> Show(IReadOnlyList<SyncedItem> items)
    {
        _isAnswered = question is not null;
        return local.ShowAll(fullPath, items, question);
    }

    public void Complete()
    {
        if (question is not { } asked)
        {
            MarkListed();
        }
        else if (!_isAnswered)
        {
            asked.CompleteFolder();
        }
    }

    private void MarkListed()
    {
        using OpenedItem? folder = OpenedItem.Open(fullPath, Others.MayWrite);

        if (folder?.Attributes.HasFlag(Placeholders.NotFullyHere) == true)
        {
            folder.MarkListed();
        }
    }
}

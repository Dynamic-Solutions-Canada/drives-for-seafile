using System.Collections.Concurrent;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace CloudDrives;

/// <content>Finds folders that nobody opened and into which something was moved.</content>
internal sealed partial class PlaceholderFolder
{
    /// <summary>Folders that nobody opened and that something was, or is about to be, moved into.</summary>
    private readonly ConcurrentDictionary<string, bool> _expected = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether everything was looked through once, for what happened while the app was not running.</summary>
    private bool _isLookedThrough;

    /// <summary>Notes that something comes into a folder, or did.</summary>
    /// <param name="relative">The folder, with forward slashes. Fine when it was opened long ago.</param>
    public void ExpectIn(string relative)
    {
        try
        {
            if (!IsUnopened(FullPath(relative)))
            {
                return;
            }
        }
        catch (Exception e) when (IsExpected(e))
        {
            // It is looked at again in the next round. This is called where nobody could do anything about it.
            Failed("look at", FullPath(relative), e);
        }

        _expected.TryAdd(relative, true);
    }

    /// <inheritdoc/>
    public IReadOnlyList<FilledFolder> FindFilled()
    {
        if (!_isLookedThrough)
        {
            LookThrough(string.Empty);
            _isLookedThrough = true;
        }

        List<FilledFolder> filled = [];

        foreach (string relative in _expected.Keys)
        {
            string folder = FullPath(relative);

            try
            {
                if (!IsUnopened(folder))
                {
                    _expected.TryRemove(relative, out _);
                }
                else if (ListedItem.In(folder).Count > 0 && IdentityOf(folder) is { } identity && identity.LibraryId == libraryId)
                {
                    filled.Add(new FilledFolder(relative, identity.Key, new FolderListing(this, folder, null)));
                }
            }
            catch (Exception e) when (IsExpected(e))
            {
                Failed("look into", folder, e);
            }
        }

        return filled;
    }

    /// <summary>Notes every folder below this one that nobody opened and that is not empty.</summary>
    private void LookThrough(string relative)
    {
        string folder = FullPath(relative);

        if (IsUnopened(folder))
        {
            if (ListedItem.In(folder).Count > 0)
            {
                _expected.TryAdd(relative, true);
            }

            return;
        }

        if (!IsListedFolder(folder))
        {
            return;
        }

        foreach (ListedItem item in ListedItem.In(folder).Where(item => item.Kind == LocalKind.Folder))
        {
            try
            {
                LookThrough(relative.Length == 0 ? item.Name : $"{relative}/{item.Name}");
            }
            catch (Exception e) when (IsExpected(e))
            {
                // One folder that cannot be read says nothing about the others.
                Failed("look into", Path.Combine(folder, item.Name), e);
            }
        }
    }

    private static bool IsUnopened(string fullPath) =>
        AttributesOf(fullPath) is { } attributes && attributes.HasFlag(FileAttributes.Directory) && attributes.HasFlag(Placeholders.NotFullyHere);

    private static PlaceholderIdentity? IdentityOf(string fullPath)
    {
        using OpenedItem? item = OpenedItem.Open(fullPath, Others.MayWrite);
        return item?.Identity;
    }
}

namespace CloudDrives.Explorer;

/// <summary>Makes commands for exactly one file, folder or library.</summary>
public static class ItemCommand
{
    /// <param name="classId">What the app's package manifest calls the command.</param>
    /// <param name="accounts">The accounts whose drives are shown. Asked from any thread.</param>
    /// <param name="text">The command's text. Asked each time, because the language can change.</param>
    /// <param name="fits">Whether to offer it for an item.</param>
    /// <param name="choose">Does it, on any thread. It should return at once.</param>
    public static MenuCommand Create(
        Guid classId,
        Func<IEnumerable<AccountDrives>> accounts,
        Func<string> text,
        Func<DriveItem, bool> fits,
        Action<AccountDrives, DriveItem> choose)
    {
        return new MenuCommand(
            classId,
            paths => Find(paths) is { } found && fits(found.Item) ? new MenuEntry(text(), IsEnabled: true) : null,
            paths =>
            {
                if (Find(paths) is { } found)
                {
                    choose(found.Drives, found.Item);
                }
            });

        (AccountDrives Drives, DriveItem Item)? Find(IReadOnlyList<string> paths)
        {
            if (paths.Count != 1)
            {
                return null;
            }

            foreach (AccountDrives drives in accounts())
            {
                if (drives.FindItem(paths[0]) is { } item)
                {
                    return (drives, item);
                }
            }

            return null;
        }
    }
}

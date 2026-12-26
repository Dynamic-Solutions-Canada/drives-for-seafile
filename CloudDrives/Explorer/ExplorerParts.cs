namespace CloudDrives.Explorer;

/// <summary>What Explorer's menu shows for one command.</summary>
/// <param name="Title">Its text.</param>
/// <param name="IsEnabled">Whether it can be chosen. If not, it only tells something.</param>
public sealed record MenuEntry(string Title, bool IsEnabled);

/// <summary>One command in Explorer's menu for files in the drives.</summary>
/// <param name="Id">Tells it from the others. Never changes.</param>
/// <param name="Find">
/// What to show for the selected files and folders, by full path, or null to leave it out. Explorer waits for the answer.
/// </param>
/// <param name="Choose">Does it. Called on a thread of Windows' own, and should return at once.</param>
public sealed record MenuCommand(Guid Id, Func<IReadOnlyList<string>, MenuEntry?> Find, Action<IReadOnlyList<string>> Choose);

/// <summary>The entry in Explorer's menu under which a program's commands are.</summary>
/// <param name="ClassId">What the app's package manifest calls it. Never changes.</param>
/// <param name="Title">Its text.</param>
/// <param name="Icon">Its icon, as "file,index".</param>
/// <param name="Commands">The commands. It is left out while none of them has anything to show.</param>
public sealed record MenuGroup(Guid ClassId, string Title, string Icon, IReadOnlyList<MenuCommand> Commands);

/// <summary>What this program adds to Explorer besides the drives themselves: commands in the menu, and pictures of files.</summary>
public sealed class ExplorerParts : IDisposable
{
    /// <summary>What Windows starts the program with when only this is wanted. The package manifest says the same.</summary>
    public const string Argument = "--explorer-menu";

    /// <summary>How long a program that was started for this alone stays, so that opening the menu again is quick.</summary>
    private static readonly TimeSpan ClosedAppStays = TimeSpan.FromSeconds(5);

    private readonly ExplorerClasses _classes;

    /// <summary>Offers everything to Explorer until this is disposed of.</summary>
    /// <param name="menu">The commands in the menu.</param>
    /// <param name="thumbnailClassId">What the package manifest calls the maker of pictures.</param>
    /// <param name="thumbnails">Where pictures of files come from.</param>
    public ExplorerParts(MenuGroup menu, Guid thumbnailClassId, ThumbnailSource thumbnails)
        : this(menu, thumbnailClassId, thumbnails.Find)
    {
    }

    private ExplorerParts(MenuGroup menu, Guid thumbnailClassId, Func<string, int, byte[]?> findThumbnail)
    {
        // One is enough, because it remembers nothing.
        CommandGroup group = new(menu.ClassId, menu.Title, menu.Icon, [.. menu.Commands.Select(command => new ExplorerCommand(command))]);
        _classes = new ExplorerClasses(new Dictionary<Guid, Func<object>>
        {
            [menu.ClassId] = () => group,
            [thumbnailClassId] = () => new ThumbnailProvider(findThumbnail),
        });
    }

    /// <summary>
    /// Answers for an app that is not running: nothing is offered, because nothing could be done. Without it Windows would
    /// start the whole app because somebody opened a menu.
    /// </summary>
    /// <param name="menuClassId">The entry in the menu, as the package manifest calls it.</param>
    /// <param name="thumbnailClassId">The maker of pictures in it.</param>
    public static void AnswerForClosedApp(Guid menuClassId, Guid thumbnailClassId)
    {
        using ExplorerParts parts = new(new MenuGroup(menuClassId, string.Empty, string.Empty, []), thumbnailClassId, (_, _) => null);
        Thread.Sleep(ClosedAppStays);
    }

    public void Dispose() => _classes.Dispose();
}

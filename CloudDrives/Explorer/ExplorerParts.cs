namespace CloudDrives.Explorer;

/// <summary>What Explorer's menu shows for one command.</summary>
/// <param name="Title">Its text.</param>
/// <param name="IsEnabled">Whether it can be chosen. If not, it only tells something.</param>
public sealed record MenuEntry(string Title, bool IsEnabled);

/// <summary>One command in Explorer's menu for files in the drives.</summary>
/// <param name="ClassId">What the app's package manifest calls it. Never changes.</param>
/// <param name="Find">
/// What to show for the selected files and folders, by full path, or null to leave it out. Explorer waits for the answer.
/// </param>
/// <param name="Choose">Does it. Called on a thread of Windows' own, and should return at once.</param>
public sealed record MenuCommand(Guid ClassId, Func<IReadOnlyList<string>, MenuEntry?> Find, Action<IReadOnlyList<string>> Choose);

/// <summary>What this program adds to Explorer besides the drives themselves: commands in the menu, and pictures of files.</summary>
public sealed class ExplorerParts : IDisposable
{
    /// <summary>What Windows starts the program with when only this is wanted. The package manifest says the same.</summary>
    public const string Argument = "--explorer-menu";

    /// <summary>How long a program that was started for this alone stays, so that opening the menu again is quick.</summary>
    private static readonly TimeSpan ClosedAppStays = TimeSpan.FromSeconds(5);

    private readonly ExplorerClasses _classes;

    /// <summary>Offers everything to Explorer until this is disposed of.</summary>
    /// <param name="commands">The commands in the menu.</param>
    /// <param name="thumbnailClassId">What the package manifest calls the maker of pictures.</param>
    /// <param name="thumbnails">Where pictures of files come from.</param>
    public ExplorerParts(IEnumerable<MenuCommand> commands, Guid thumbnailClassId, ThumbnailSource thumbnails)
        : this(commands, thumbnailClassId, thumbnails.Find)
    {
    }

    private ExplorerParts(IEnumerable<MenuCommand> commands, Guid thumbnailClassId, Func<string, int, byte[]?> findThumbnail)
    {
        Dictionary<Guid, Func<object>> classes = commands.ToDictionary(
            command => command.ClassId,
            command =>
            {
                // One is enough, because it remembers nothing.
                ExplorerCommand answers = new(command);
                return (Func<object>)(() => answers);
            });
        classes.Add(thumbnailClassId, () => new ThumbnailProvider(findThumbnail));
        _classes = new ExplorerClasses(classes);
    }

    /// <summary>
    /// Answers for an app that is not running: nothing is offered, because nothing could be done. Without it Windows would
    /// start the whole app because somebody opened a menu.
    /// </summary>
    /// <param name="commandIds">The commands in the package manifest.</param>
    /// <param name="thumbnailClassId">The maker of pictures in it.</param>
    public static void AnswerForClosedApp(IEnumerable<Guid> commandIds, Guid thumbnailClassId)
    {
        using ExplorerParts parts = new(commandIds.Select(classId => new MenuCommand(classId, _ => null, _ => { })), thumbnailClassId, (_, _) => null);
        Thread.Sleep(ClosedAppStays);
    }

    public void Dispose() => _classes.Dispose();
}

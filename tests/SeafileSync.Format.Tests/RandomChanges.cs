namespace SeafileSync.Tests;

/// <summary>Makes random changes on both sides, with few enough names that they often meet.</summary>
internal sealed class RandomChanges(Random random, Computer pc)
{
    private static readonly string[] Names = ["a", "b", "c", "A", "d.txt"];

    private int _written;

    /// <summary>What each side wrote so far, and what it saw. Only that can rightly be gone.</summary>
    private readonly HashSet<string> _replacedHere = [];
    private readonly HashSet<string> _replacedThere = [];

    /// <summary>
    /// What got another date here. That is a change too, and a change counts for more than a deletion. So can other capitals,
    /// also when they are the old ones again: a file that is open just then cannot be compared, and stays.
    /// </summary>
    private readonly HashSet<string> _redated = [];

    /// <summary>A folder that is away for a while: its name when it comes back, and what brings it back.</summary>
    private (string Name, Action PutBack)? _taken;

    /// <summary>Contents that someone brought back, and that rightly are where they were deleted.</summary>
    private readonly HashSet<string> _broughtBack = [];

    /// <summary>What was done, for the report when something goes wrong.</summary>
    public List<string> Story { get; } = [];

    /// <summary>Fills the library.</summary>
    public void Start() => pc.Server.Edit(all =>
    {
        foreach (string path in new[] { "a", "b", "One/a", "One/b", "One/Deep/a", "Two/a", "Two/c", "Two/Deep/b" })
        {
            all[path] = NewContents();
        }
    });

    /// <summary>Makes a few changes on each side, or on one of them.</summary>
    public void MakeSome()
    {
        Story.Add("--- changes");

        for (int i = random.Next(4); i > 0; i--)
        {
            ChangeHere();
        }

        ChangeThereSometimes();
    }

    /// <summary>Makes a few changes on the server only.</summary>
    public void MakeSomeThere()
    {
        Story.Add("--- changes there");
        ChangeThereSometimes();
    }

    private void ChangeThereSometimes()
    {
        for (int i = random.Next(4); i > 0; i--)
        {
            pc.Server.Edit(ChangeThere);
        }

        if (random.Next(4) == 0)
        {
            TakeAwayOrPutBack();
        }
    }

    /// <summary>
    /// What was newly written on either side, and what neither side touched. Contents that were in two places can
    /// rightly be gone from one on each side.
    /// </summary>
    public HashSet<string> MustSurvive(SortedDictionary<string, string?> before)
    {
        HashSet<string> old = [.. before.Values.OfType<string>()];
        HashSet<string> twice = Twice(before);
        HashSet<string> here = Here();
        HashSet<string> there = There();

        return
        [
            .. here.Union(there).Where(contents => !old.Contains(contents)),
            .. old.Where(contents => here.Contains(contents) && there.Contains(contents) && !twice.Contains(contents)),
        ];
    }

    /// <summary>
    /// What was deleted on one side while the other left it exactly where it was, or deleted it too. Contents that were
    /// in two places say nothing, because the other one may rightly stay.
    /// </summary>
    public HashSet<string> MustBeGone(SortedDictionary<string, string?> before)
    {
        HashSet<string> here = Here();
        HashSet<string> there = There();
        SortedDictionary<string, string?> now = pc.Server.Contents;
        Dictionary<string, string> pathsHere = pc.Folder.Files.ToDictionary(file => file.Key, file => file.Value.Contents ?? pc.Server.Read(file.Value.Id!));

        HashSet<string> twice = Twice(before);

        return
        [
            .. before.Where(item => item.Value is not null
                && !twice.Contains(item.Value)
                && !_redated.Contains(item.Value)
                && !_broughtBack.Contains(item.Value)
                && ((!here.Contains(item.Value) && now.GetValueOrDefault(item.Key) == item.Value)
                    || (!there.Contains(item.Value) && pathsHere.GetValueOrDefault(item.Key) == item.Value)
                    || (!here.Contains(item.Value) && !there.Contains(item.Value))))
                .Select(item => item.Value!),
        ];
    }

    /// <summary>Moves something on the server, with everything in it.</summary>
    public static void Move(SortedDictionary<string, string?> all, string from, string to)
    {
        foreach (string key in all.Keys.Where(key => IsAtOrIn(key, from)).ToArray())
        {
            all.Remove(key, out string? contents);
            all[to + key[from.Length..]] = contents;
        }
    }

    private static HashSet<string> Twice(SortedDictionary<string, string?> all) =>
        [.. all.Values.OfType<string>().GroupBy(contents => contents).Where(group => group.Count() > 1).Select(group => group.Key)];

    private HashSet<string> Here() => [.. pc.Folder.Files.Values.Select(file => file.Contents ?? pc.Server.Read(file.Id!))];

    private HashSet<string> There() => [.. pc.Server.Contents.Values.OfType<string>()];

    private string NewContents() => $"written {++_written}";

    private T Pick<T>(IReadOnlyList<T> items) => items[random.Next(items.Count)];

    /// <summary>Folders more often than their number would give, because moving those is what is difficult.</summary>
    private string PickToMove(string[] files, string[] folders) =>
        folders.Length > 0 && (files.Length == 0 || random.Next(2) == 0) ? Pick(folders) : Pick(files);

    private void ChangeHere()
    {
        foreach (string path in MakeChangeHere())
        {
            pc.NoticeAround(path);
        }
    }

    /// <returns>The paths that Windows would name: what changed, and where something came from and went.</returns>
    private string[] MakeChangeHere()
    {
        string[] files = [.. pc.Folder.Files.Keys.Order(StringComparer.Ordinal)];
        string[] folders = [.. pc.Folder.Folders.Order(StringComparer.Ordinal)];

        // Windows lists a folder before anything can be put into it.
        string target = Join(Pick([string.Empty, .. folders.Where(pc.Folder.IsListed)]), Pick(Names));

        switch (random.Next(10))
        {
            case 0 or 1 when files.Length > 0:
                return Do("here: write", Pick(files), path =>
                {
                    NoteGoneHere(path);
                    pc.Folder.Write(path, NewContents());
                });
            case 2 when files.Length > 0:
                return Do("here: replace", Pick(files), path =>
                {
                    NoteGoneHere(path);
                    pc.Folder.Replace(path, NewContents());
                });
            case 3 when !pc.Folder.Exists(target):
                return Do("here: add", target, path => pc.Folder.Write(path, NewContents()));
            case 4 when !pc.Folder.Exists(target):
                return Do("here: add folder", target, pc.Folder.MakeFolder);
            case 5 when files.Length > 0:
                return Do("here: delete", Pick(files), path =>
                {
                    NoteGoneHere(path);
                    pc.Folder.Delete(path);
                });
            case 6 when folders.Length > 0 && random.Next(2) == 0:
                return Do("here: delete folder", Pick(folders), path =>
                {
                    NoteGoneHere(path);
                    pc.Folder.Delete(path);
                });
            case 7 when files.Length + folders.Length > 0:
                string from = PickToMove(files, folders);

                if (!pc.Folder.Exists(target) && !IsAtOrIn(target, from))
                {
                    return [.. Do($"here: move to {target} from", from, path => pc.Folder.MoveTo(path, target)), target];
                }

                break;
            case 8 when files.Length + folders.Length > 0:
                return Do("here: other capitals for", PickToMove(files, folders), path =>
                {
                    _redated.UnionWith(ContentsHere(path));
                    pc.Folder.MoveTo(path, WithOtherCapitals(path));
                });
            case 9 when files.Length > 0:
                return Do("here: other date for", Pick(files), path =>
                {
                    _redated.UnionWith(ContentsHere(path));
                    pc.Folder.SetDate(path, 1_500_000_000 + random.Next(1_000_000));
                });
            default:
                break;
        }

        return [];
    }

    private void ChangeThere(SortedDictionary<string, string?> all)
    {
        string[] files = [.. all.Where(item => item.Value is not null).Select(item => item.Key)];
        string[] folders = [.. all.Where(item => item.Value is null).Select(item => item.Key)];
        string target = Join(Pick([string.Empty, .. folders]), Pick(Names));
        bool isFree = !all.Keys.Contains(target, StringComparer.OrdinalIgnoreCase);

        switch (random.Next(8))
        {
            case 0 or 1 when files.Length > 0:
                Do("there: write", Pick(files), path =>
                {
                    NoteGoneThere(all, path);
                    all[path] = NewContents();
                });
                break;
            case 2 when isFree:
                Do("there: add", target, path => all[path] = NewContents());
                break;
            case 3 when isFree:
                Do("there: add folder", target, path => all[path] = null);
                break;
            case 4 when files.Length > 0:
                Do("there: delete", Pick(files), path =>
                {
                    NoteGoneThere(all, path);
                    all.Remove(path);
                });
                break;
            case 5 when folders.Length > 0 && random.Next(2) == 0:
                Do("there: delete folder", Pick(folders), path =>
                {
                    NoteGoneThere(all, path);
                    all.Keys.Where(key => IsAtOrIn(key, path)).ToList().ForEach(key => all.Remove(key));
                });
                break;
            case 6 when files.Length + folders.Length > 0:
                string from = PickToMove(files, folders);

                if (isFree && !IsAtOrIn(target, from))
                {
                    Do($"there: move to {target} from", from, path => Move(all, path, target));
                }

                break;
            case 7 when files.Length + folders.Length > 0:
                Do("there: other capitals for", PickToMove(files, folders), path => Move(all, path, WithOtherCapitals(path)));
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Deletes a folder on the server, or brings back the last one exactly as it was, as the website lets people do. It may
    /// have another name then.
    /// </summary>
    private void TakeAwayOrPutBack()
    {
        SortedDictionary<string, string?> all = pc.Server.Contents;

        if (IsSomethingAway)
        {
            PutBack();
            return;
        }

        string[] folders = [.. all.Where(item => item.Value is null).Select(item => item.Key)];

        if (folders.Length > 0)
        {
            Do("there: delete for a while", Pick(folders), path =>
            {
                NoteGoneThere(all, path);
                _broughtBack.UnionWith(all.Where(file => IsAtOrIn(file.Key, path)).Select(file => file.Value).OfType<string>());
                string back = random.Next(3) == 0 ? "Back" : path;
                _taken = (back, pc.Server.TakeAway(path, back));
            });
        }
    }

    /// <summary>Whether a folder is deleted on the server that <see cref="PutBack"/> brings back.</summary>
    public bool IsSomethingAway => _taken is not null;

    /// <summary>Brings back the folder that is away, unless its place is taken.</summary>
    public void PutBack()
    {
        SortedDictionary<string, string?> all = pc.Server.Contents;

        if (_taken is ({ } name, { } putBack))
        {
            string around = name.Contains('/', StringComparison.Ordinal) ? name[..name.LastIndexOf('/')] : string.Empty;
            bool hasPlace = around.Length == 0 || (all.TryGetValue(around, out string? contents) && contents is null);

            if (hasPlace && !all.Keys.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                Do("there: bring back", name, _ => putBack());
            }

            _taken = null;
        }
    }

    /// <summary>
    /// Whatever anyone wrote and nobody replaced or deleted afterwards. However the two sides come together, and in
    /// whatever moment, all of this has to be somewhere in the end.
    /// </summary>
    public HashSet<string> EverythingStillWanted() =>
        [.. Enumerable.Range(1, _written).Select(i => $"written {i}").Where(contents => !_replacedHere.Contains(contents) && !_replacedThere.Contains(contents))];

    private void NoteGoneHere(string path) => _replacedHere.UnionWith(ContentsHere(path));

    private IEnumerable<string> ContentsHere(string path) =>
        pc.Folder.Files.Where(file => IsAtOrIn(file.Key, path)).Select(file => file.Value.Contents ?? pc.Server.Read(file.Value.Id!))

            // Deleting a folder also deletes what is in the folders in it that nobody opened.
            .Concat(pc.Folder.Unopened.Where(folder => IsAtOrIn(folder.Key, path)).SelectMany(folder => pc.Server.ReadFolder(folder.Value)));

    private void NoteGoneThere(SortedDictionary<string, string?> all, string path) =>
        _replacedThere.UnionWith(all.Where(file => IsAtOrIn(file.Key, path)).Select(file => file.Value).OfType<string>());

    private static string WithOtherCapitals(string path)
    {
        int start = path.LastIndexOf('/') + 1;
        string name = path[start..];
        string other = name.ToUpperInvariant();
        return path[..start] + (other == name ? name.ToLowerInvariant() : other);
    }

    /// <returns>The path, as the only one that changed.</returns>
    private string[] Do(string what, string path, Action<string> change)
    {
        Story.Add($"{what} {path}");
        change(path);
        return [path];
    }

    private static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    private static bool IsAtOrIn(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
}

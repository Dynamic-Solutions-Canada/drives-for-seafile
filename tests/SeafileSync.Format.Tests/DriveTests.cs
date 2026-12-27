using SeafileSync.Drives;
using SeafileSync.Local;
using SeafileSync.Web;

namespace SeafileSync.Tests;

internal static class DriveTests
{
    private static readonly Department[] Departments = [new(2, "Family"), new(1, "Dynamic Solutions"), new(5, "New one")];

    public static readonly (string, Func<Task>)[] All =
    [
        ("libraries are sorted into drives", Harness.Sync(SortsIntoDrives)),
        ("only the main drive is on to begin with", Harness.Sync(OnlyMainIsOn)),
        ("drives are labelled Seafile and Seafile - <department>", Harness.Sync(Labels)),
        ("a library listed twice in one drive appears once, with the wider permission", Harness.Sync(DropsRepeats)),
        ("libraries with the same name get folders of their own", Harness.Sync(SeparatesSameNames)),
        ("a library keeps its folder when a namesake appears", Harness.Sync(KeepsFolders)),
        ("a library never gets the folder of another one that left files in it", Harness.Sync(LeavesFoldersOfOthers)),
        ("a library's folder follows a rename on the server", Harness.Sync(FollowsRenames)),
    ];

    private static IReadOnlyList<Drive> Example() => DriveLayout.Arrange(
        [
            Library("d1", "Videos", LibraryKind.Mine),
            Library("d2", "Documents", LibraryKind.Mine),
            Library("d3", "Family Photos and Video", LibraryKind.Group, 2, "Family"),
            Library("d4", "Family Files", LibraryKind.Group, 2, "Family"),
            Library("d5", "Dynamic Solutions", LibraryKind.Group, 1, "Dynamic Solutions"),
            Library("d6", "Reading list", LibraryKind.Group, 9, "Book club"),
            Library("d7", "Handbook", LibraryKind.SharedWithAll),
        ],
        Departments);

    private static void SortsIntoDrives() => Harness.Same(
        [
            "main: Documents, Videos",
            "group-1: Dynamic Solutions",
            "group-2: Family Files, Family Photos and Video",
            "group-5: ",
            "group-9: Reading list",
            "shared-with-all: Handbook",
        ],
        Example().Select(drive => $"{drive.Key}: {string.Join(", ", drive.Libraries.Select(library => library.Name))}"),
        "drives");

    private static void OnlyMainIsOn() =>
        Harness.Same(["main"], Example().Where(drive => drive.OnByDefault).Select(drive => drive.Key), "drives that are on");

    private static void Labels()
    {
        Harness.Same(
            ["Seafile", "Seafile - Dynamic Solutions", "Seafile - Family", "Seafile - New one", "Seafile - Book club", "Seafile - Shared with all"],
            Example().Select(drive => DriveLabels.For(drive, "Shared with me", "Shared with all")),
            "labels");
        Harness.Equal("Seafile (work) - Family", DriveLabels.For(Example()[2], "Shared with me", "Shared with all", "work"), "a second account's label");
    }

    private static void DropsRepeats()
    {
        Drive drive = DriveLayout.Arrange(
            [
                Library("aa", "Plans", LibraryKind.SharedWithMe) with { CanWrite = false },
                Library("aa", "Plans", LibraryKind.SharedWithMe) with { CanWrite = true },
            ],
            []).Single(drive => drive.Kind == DriveKind.SharedWithMe);
        Harness.Equal(1, drive.Libraries.Count, "libraries");
        Harness.Check(drive.Libraries[0].CanWrite, "the wider permission");
    }

    private static void SeparatesSameNames()
    {
        IReadOnlyDictionary<string, string> names = FolderNames.Assign(
            [
                Library("aaaa1111", "Photos", LibraryKind.SharedWithMe),
                Library("bbbb2222", "photos", LibraryKind.SharedWithMe),
                Library("cccc3333", "Plans: 2027?", LibraryKind.SharedWithMe),
                Library("dddd4444", "CON", LibraryKind.SharedWithMe),
            ],
            new Dictionary<string, string>());
        Harness.Same(
            ["Photos", "photos (bbbb)", "Plans_ 2027_", "_CON"],
            names.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value),
            "folder names");
    }

    private static void KeepsFolders()
    {
        Dictionary<string, string> previous = new() { ["bbbb2222"] = "Photos" };
        IReadOnlyDictionary<string, string> names = FolderNames.Assign(
            [Library("aaaa1111", "Photos", LibraryKind.SharedWithMe), Library("bbbb2222", "Photos", LibraryKind.SharedWithMe)],
            previous);
        Harness.Equal("Photos", names["bbbb2222"], "the library that was there first");
        Harness.Equal("Photos (aaaa)", names["aaaa1111"], "the newcomer");
    }

    private static void LeavesFoldersOfOthers()
    {
        Dictionary<string, string> previous = new() { ["bbbb2222"] = "Photos" };
        IReadOnlyDictionary<string, string> names = FolderNames.Assign([Library("aaaa1111", "Photos", LibraryKind.Mine)], previous);
        Harness.Equal("Photos (aaaa)", names["aaaa1111"], "a new library beside what is left of another one with its name");
    }

    private static void FollowsRenames()
    {
        Dictionary<string, string> previous = new() { ["aaaa1111"] = "Old name" };
        IReadOnlyDictionary<string, string> names = FolderNames.Assign([Library("aaaa1111", "New name", LibraryKind.Mine)], previous);
        Harness.Equal("New name", names["aaaa1111"], "folder name");
    }

    private static Library Library(string id, string name, LibraryKind kind, int? group = null, string? groupName = null) => new()
    {
        Id = id,
        Name = name,
        Kind = kind,
        GroupId = group,
        GroupName = groupName,
        CanWrite = true,
        FormatVersion = 1,
    };
}

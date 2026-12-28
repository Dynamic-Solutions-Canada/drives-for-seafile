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
        ("a library of one's own that is also shared stays one's own", Harness.Sync(KeepsOwnOnesOwn)),
        ("what others share is in a folder for each of them", Harness.Sync(NestsShared)),
        ("without anything shared there is no folder for it", Harness.Sync(AddsNoFolderForNothing)),
        ("people with the same name are told apart by their address", Harness.Sync(TellsNamesakesApart)),
        ("two libraries of one name from one person get folders of their own", Harness.Sync(NumbersNamesakesOfOnePerson)),
        ("departments of one name can share a folder", Harness.Sync(LetsDepartmentsShareFolder)),
        ("a sharer without a usable name still gets a folder", Harness.Sync(UsesOwnerWithoutName)),
        ("a library or folder of one's own keeps the name Shared with me", Harness.Sync(LeavesOwnFolderItsName)),
        ("a shared library keeps its place when a namesake appears", Harness.Sync(KeepsNestedPlaces)),
        ("a shared library follows its sharer's name, its owner and the language", Harness.Sync(FollowsSharers)),
        ("a place is split into its folder and its name", Harness.Sync(SplitsPlaces)),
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
            Shared("d8", "Archive", "jane@example.com", "Jane Smith"),
        ],
        Departments);

    private static void SortsIntoDrives() => Harness.Same(
        [
            "main: Archive, Documents, Handbook, Videos",
            "group-1: Dynamic Solutions",
            "group-2: Family Files, Family Photos and Video",
            "group-5: ",
            "group-9: Reading list",
        ],
        Example().Select(drive => $"{drive.Key}: {string.Join(", ", drive.Libraries.Select(library => library.Name))}"),
        "drives");

    private static void OnlyMainIsOn() =>
        Harness.Same(["main"], Example().Where(drive => drive.OnByDefault).Select(drive => drive.Key), "drives that are on");

    private static void Labels()
    {
        Harness.Same(
            ["Seafile", "Seafile - Dynamic Solutions", "Seafile - Family", "Seafile - New one", "Seafile - Book club"],
            Example().Select(drive => DriveLabels.For(drive)),
            "labels");
        Harness.Equal("Seafile (work) - Family", DriveLabels.For(Example()[2], "work"), "a second account's label");
    }

    private static void DropsRepeats()
    {
        Drive drive = DriveLayout.Arrange(
            [
                Library("aa", "Plans", LibraryKind.SharedWithMe) with { CanWrite = false },
                Library("aa", "Plans", LibraryKind.SharedWithMe) with { CanWrite = true },
            ],
            []).Single();
        Harness.Equal(1, drive.Libraries.Count, "libraries");
        Harness.Check(drive.Libraries[0].CanWrite, "the wider permission");
    }

    private static void KeepsOwnOnesOwn()
    {
        Drive drive = DriveLayout.Arrange(
            [
                Library("aa", "Plans", LibraryKind.SharedWithAll),
                Library("aa", "Plans", LibraryKind.Mine),
                Library("bb", "Handbook", LibraryKind.SharedWithAll) with { CanWrite = true },
                Shared("bb", "Handbook", "jane@example.com", "Jane Smith") with { CanWrite = false },
            ],
            []).Single();
        Harness.Same(["bb: SharedWithMe, True", "aa: Mine, True"], drive.Libraries.Select(library => $"{library.Id}: {library.Kind}, {library.CanWrite}"), "libraries");
    }

    private static void NestsShared() => Same(
        [
            "d1=Documents",
            "d2=Shared with me\\Jane Smith\\Documents",
            "d3=Shared with me\\Bob Lee\\Documents",
            "d4=Shared with me\\Everyone\\Handbook",
            "d5=Shared with me\\Family\\Photos",
        ],
        Places(
            Library("d1", "Documents", LibraryKind.Mine),
            Shared("d2", "Documents", "1@auth.local", "Jane Smith", "jane@example.com"),
            Shared("d3", "Documents", "2@auth.local", "Bob Lee", "bob@example.com"),
            Library("d4", "Handbook", LibraryKind.SharedWithAll),
            Shared("d5", "Photos", "3@seafile_group", "Family")));

    private static void AddsNoFolderForNothing() => Same(["d1=Documents"], Places(Library("d1", "Documents", LibraryKind.Mine)));

    private static void TellsNamesakesApart() => Same(
        [
            "d1=Shared with me\\Jane Smith (jane@example.com)\\Documents",
            "d2=Shared with me\\jane smith (smith@example.com)\\Documents",
            "d3=Shared with me\\Everyone (every@example.com)\\Documents",
            "d4=Shared with me\\Everyone\\Documents",
        ],
        Places(
            Shared("d1", "Documents", "1@auth.local", "Jane Smith", "jane@example.com"),
            Shared("d2", "Documents", "2@auth.local", "jane smith", "smith@example.com"),
            Shared("d3", "Documents", "3@auth.local", "Everyone", "every@example.com"),
            Library("d4", "Documents", LibraryKind.SharedWithAll)));

    private static void NumbersNamesakesOfOnePerson() => Same(
        ["aaaa1111=Shared with me\\Jane Smith\\Documents", "bbbb2222=Shared with me\\Jane Smith\\Documents (bbbb)"],
        Places(
            Shared("aaaa1111", "Documents", "1@auth.local", "Jane Smith", "jane@example.com"),
            Shared("bbbb2222", "Documents", "1@auth.local", "Jane Smith", "jane@example.com")));

    /// <summary>Two departments of one name have no address to tell them by. They share a folder, and nothing gets mixed up.</summary>
    private static void LetsDepartmentsShareFolder() => Same(
        ["aaaa1111=Shared with me\\Family\\Photos", "bbbb2222=Shared with me\\Family\\Photos (bbbb)"],
        Places(Shared("aaaa1111", "Photos", "1@seafile_group", "Family"), Shared("bbbb2222", "Photos", "2@seafile_group", "Family")));

    private static void UsesOwnerWithoutName() => Same(
        ["d1=Shared with me\\jane@example.com\\Documents", "d2=Shared with me\\A_B\\C_D"],
        Places(Shared("d1", "Documents", "jane@example.com", string.Empty), Shared("d2", "C/D", "2@auth.local", "A\\B")));

    private static void LeavesOwnFolderItsName()
    {
        Library shared = Shared("d1", "Documents", "1@auth.local", "Jane Smith");
        Same(
            ["d1=Shared with me (2)\\Jane Smith\\Documents", "d2=shared with me"],
            Places(shared, Library("d2", "shared with me", LibraryKind.Mine)));

        // Folders that are to become libraries, and what is left of a library that is gone, have their names too.
        Same(
            ["d1=Shared with me (3)\\Jane Smith\\Documents"],
            Assign([shared], new() { ["gone"] = "Shared with me" }, ["Shared with me (2)"]));
    }

    private static void KeepsNestedPlaces()
    {
        Library first = Shared("aaaa1111", "Documents", "1@auth.local", "Jane Smith");
        Library second = Shared("bbbb2222", "Documents", "1@auth.local", "Jane Smith");
        Same(
            ["aaaa1111=Shared with me\\Jane Smith\\Documents (aaaa)", "bbbb2222=Shared with me\\Jane Smith\\Documents"],
            Assign([first, second], new() { ["bbbb2222"] = "Shared with me\\Jane Smith\\Documents" }));

        // What is left of another library in the same folder keeps its name as well.
        Same(
            ["aaaa1111=Shared with me\\Jane Smith\\Documents (aaaa)"],
            Assign([first], new() { ["gone"] = "Shared with me\\Jane Smith\\Documents" }));
    }

    private static void FollowsSharers()
    {
        Dictionary<string, string> before = new() { ["d1"] = "Shared with me\\Jane Smith\\Documents" };
        Same(["d1=Shared with me\\Jane Lee\\Documents"], Assign([Shared("d1", "Documents", "1@auth.local", "Jane Lee")], before));

        // It was handed over to this account.
        Same(["d1=Documents"], Assign([Library("d1", "Documents", LibraryKind.Mine)], before));
        Same(["d1=Mit mir geteilt\\Jane Smith\\Documents"], Assign([Shared("d1", "Documents", "1@auth.local", "Jane Smith")], before, [], new("Mit mir geteilt", "Alle")));
    }

    private static void SplitsPlaces()
    {
        Harness.Equal("Shared with me\\Jane", LibraryPlaces.FolderOf("Shared with me\\Jane\\Documents"), "the folder around");
        Harness.Equal("Documents", LibraryPlaces.NameOf("Shared with me\\Jane\\Documents"), "the name");
        Harness.Equal(string.Empty, LibraryPlaces.FolderOf("Documents"), "the folder around one in the drive");
        Harness.Equal("Documents", LibraryPlaces.NameOf("Documents"), "its name");
    }

    private static IReadOnlyDictionary<string, string> Places(params Library[] libraries) => Assign(libraries, []);

    private static IReadOnlyDictionary<string, string> Assign(Library[] libraries, Dictionary<string, string> previous, string[]? loose = null, SharedFolderNames? names = null) =>
        LibraryPlaces.Assign(libraries, previous, loose ?? [], names ?? new("Shared with me", "Everyone"));

    private static void Same(string[] expected, IReadOnlyDictionary<string, string> places) =>
        Harness.Same(expected, places.OrderBy(place => place.Key, StringComparer.Ordinal).Select(place => $"{place.Key}={place.Value}"), "places");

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

    private static Library Shared(string id, string name, string owner, string ownerName, string email = "") =>
        Library(id, name, LibraryKind.SharedWithMe) with { Owner = owner, OwnerName = ownerName, OwnerEmail = email };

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

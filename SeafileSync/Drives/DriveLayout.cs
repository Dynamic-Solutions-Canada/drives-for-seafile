using SeafileSync.Web;

namespace SeafileSync.Drives;

/// <summary>What a drive holds.</summary>
public enum DriveKind
{
    /// <summary>The account's own libraries. Every account has this one.</summary>
    Main,

    Department,

    Group,

    SharedWithMe,

    SharedWithAll,
}

/// <summary>One possible entry in Explorer's sidebar and the libraries it would hold.</summary>
/// <param name="Key">Identifies the drive for good, whatever it or its department is renamed to.</param>
/// <param name="Kind">What the drive holds.</param>
/// <param name="GroupName">The department's or group's name. Empty for the other kinds.</param>
/// <param name="Libraries">Its libraries, each one once, by name.</param>
public sealed record Drive(string Key, DriveKind Kind, string GroupName, IReadOnlyList<Library> Libraries)
{
    /// <summary>The main drive is always there. The others wait until they are turned on in Settings.</summary>
    public bool OnByDefault => Kind == DriveKind.Main;
}

/// <summary>Sorts an account's libraries into drives.</summary>
public static class DriveLayout
{
    public const string MainKey = "main";
    public const string SharedWithMeKey = "shared-with-me";
    public const string SharedWithAllKey = "shared-with-all";

    /// <summary>
    /// Lists every drive the account could have. A department or group is listed even when it has no libraries yet,
    /// as far as the server tells us about it, so that it can be turned on beforehand.
    /// </summary>
    /// <returns>The main drive, then departments, groups and the shared drives, each set by name.</returns>
    public static IReadOnlyList<Drive> Arrange(IEnumerable<Library> libraries, IEnumerable<Department> departments)
    {
        ILookup<LibraryKind, Library> byKind = libraries.ToLookup(library => library.Kind);
        Dictionary<int, Department> known = departments.DistinctBy(department => department.Id).ToDictionary(department => department.Id);
        ILookup<int, Library> byGroup = byKind[LibraryKind.Group].ToLookup(library => library.GroupId ?? 0);

        IEnumerable<Drive> departmentDrives = known.Values
            .Select(department => new Drive(GroupKey(department.Id), DriveKind.Department, department.Name, Sorted(byGroup[department.Id])));

        IEnumerable<Drive> groupDrives = byGroup
            .Where(group => !known.ContainsKey(group.Key))
            .Select(group => new Drive(GroupKey(group.Key), DriveKind.Group, group.First().GroupName ?? string.Empty, Sorted(group)));

        List<Drive> drives =
        [
            new(MainKey, DriveKind.Main, string.Empty, Sorted(byKind[LibraryKind.Mine])),
            .. ByName(departmentDrives),
            .. ByName(groupDrives),
        ];

        AddIfAny(drives, SharedWithMeKey, DriveKind.SharedWithMe, byKind[LibraryKind.SharedWithMe]);
        AddIfAny(drives, SharedWithAllKey, DriveKind.SharedWithAll, byKind[LibraryKind.SharedWithAll]);
        return drives;
    }

    /// <summary>
    /// The key of a department's or group's drive. Both use the same form, so a group that is turned into a
    /// department on the server keeps its drive.
    /// </summary>
    public static string GroupKey(int groupId) => $"group-{groupId}";

    private static void AddIfAny(List<Drive> drives, string key, DriveKind kind, IEnumerable<Library> libraries)
    {
        IReadOnlyList<Library> sorted = Sorted(libraries);

        if (sorted.Count > 0)
        {
            drives.Add(new Drive(key, kind, string.Empty, sorted));
        }
    }

    private static IOrderedEnumerable<Drive> ByName(IEnumerable<Drive> drives) =>
        drives.OrderBy(drive => drive.GroupName, StringComparer.CurrentCultureIgnoreCase).ThenBy(drive => drive.Key, StringComparer.Ordinal);

    /// <summary>
    /// Orders libraries by name, dropping repeats: one shared with the account both directly and through a role is
    /// listed twice. Where the two differ, the one that allows changes wins.
    /// </summary>
    private static IReadOnlyList<Library> Sorted(IEnumerable<Library> libraries) =>
    [
        .. libraries
            .OrderByDescending(library => library.CanWrite)
            .DistinctBy(library => library.Id)
            .OrderBy(library => library.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(library => library.Id, StringComparer.Ordinal),
    ];
}

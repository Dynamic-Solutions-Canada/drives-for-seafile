namespace SeafileSync.Tests;

/// <summary>
/// Runs what was written for libraries in drives once more for ordinary folders, with real files on this machine's disk.
/// Everything that can happen to the one can happen to the other.
/// </summary>
internal static class OrdinaryFolders
{
    /// <summary>A folder in a library that is synced instead of all of it.</summary>
    private const string PartOfLibrary = "Work/My documents";

    /// <summary>What can only happen in a drive, by name.</summary>
    private static readonly HashSet<string> OnlyInDrives =
    [
        // Folders that were never opened, and files that are only shown.
        "a folder that was never opened can be moved",
        "a folder that is gone without having been opened comes back",
        "a folder nobody opened is deleted when someone meant it",
        "what is moved into a folder nobody opened is neither deleted nor put back",
        "a listing that was interrupted is finished",
        "a file that neither side has any more is not shown for ever",
        "what cannot be shown here is not taken for deleted",

        // Things on their way to another library of the same drive.
        "what is on its way to another library stays on the server until it is there",

        // Folders get no rights of their own here. What is changed in them anyway waits.
        "read-only folders are protected, except what may be changed in them",

        // This machine's disk cannot hold such a name.
        "a file whose name cannot be sent outlives its folder",

        // Counts requests, of which there are others when files are downloaded too.
        "many files are sent side by side, and trouble in between loses none",
    ];

    /// <summary>Everything there is for ordinary folders, on whichever machine this runs.</summary>
    public static IEnumerable<(string Name, Func<Task> Body)> All =>
    [
        .. With([.. SyncTests.All, .. TroubleTests.All, .. PlaceTests.All, .. SequenceTests.All, .. StopTests.All, .. DocumentTests.All, .. UnsentTests.All, .. PauseTests.All], string.Empty),
        .. With([.. SyncTests.All, .. TroubleTests.All, .. DocumentTests.All], PartOfLibrary),
        .. With(OrdinaryFolderTests.All, string.Empty),
        .. With([.. OrdinaryFolderTests.All, .. OrdinaryFolderTests.InPart], PartOfLibrary),
        .. With(RandomTests.All, string.Empty),
        .. With(RandomTests.All, PartOfLibrary),
        .. With(RandomTests.OfFolders, string.Empty),
    ];

    /// <param name="scenarios">The scenarios. Those that can only happen in a drive are left out.</param>
    /// <param name="place">The folder in the library that is synced. Empty for all of it.</param>
    private static IEnumerable<(string Name, Func<Task> Body)> With(IEnumerable<(string Name, Func<Task> Body)> scenarios, string place) =>
        scenarios.Where(scenario => !OnlyInDrives.Contains(scenario.Name)).Select(scenario => ($"{(place.Length == 0 ? "ordinary folder" : "part of a library")}: {scenario.Name}", InFolder(scenario.Body, place)));

    private static Func<Task> InFolder(Func<Task> body, string place) => () =>
    {
        Computer.PlaceOfOrdinaryFolder.Value = place;
        return body();
    };
}

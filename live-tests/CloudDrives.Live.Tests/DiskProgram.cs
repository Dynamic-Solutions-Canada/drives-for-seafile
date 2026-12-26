using SeafileSync.Tests;

namespace CloudDrives.Tests;

/// <summary>What the checking program runs.</summary>
internal static class DiskProgram
{
    /// <summary>Everything that is tested with a pretend server, for folders on this computer's disk.</summary>
    public static IEnumerable<(string Name, Func<Task> Body)> PretendComputers() => OrdinaryFolders.All;

    /// <summary>
    /// Leaves out what was not asked for. CLOUD_DRIVES_TEST_ONLY has words from the names of the scenarios to run, for working
    /// on some of them, with "|" between them. All run when it is not set.
    /// </summary>
    public static (string Name, Func<Task> Body)[] Choose(IEnumerable<(string Name, Func<Task> Body)> all)
    {
        string[] only = (Environment.GetEnvironmentVariable("CLOUD_DRIVES_TEST_ONLY") ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries);
        return [.. all.Where(scenario => only.Length == 0 || only.Any(words => scenario.Name.Contains(words, StringComparison.OrdinalIgnoreCase)))];
    }
}

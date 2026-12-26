namespace SeafileSync.Tests;

/// <summary>What differs between the machines that the tests run on. The tests for Windows have one of their own.</summary>
internal static class Machine
{
    /// <summary>The machine's disk.</summary>
    /// <param name="top">The folder that is synced.</param>
    public static IMachineDisk DiskFor(string top) => new LinuxDisk(top);
}

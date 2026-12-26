namespace CloudDrives.Tests;

/// <summary>The files both halves of the test share, all in one folder of the test VM.</summary>
internal static class TestFolder
{
    public const string Root = @"C:\cloud-drives-test";

    /// <summary>
    /// Where the drives' own folders are made. A new folder for each run, because one that was broken off leaves files
    /// that nothing can remove.
    /// </summary>
    public static readonly string Drives = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "CloudDrivesTest",
        DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// What the program that shows the drives needs: address, account and password of a throwaway server, and where to
    /// make the drives, a line each.
    /// </summary>
    public static readonly string SignIn = Path.Combine(Root, "sign-in.txt");

    public static readonly string State = Path.Combine(Root, "state.db");

    /// <summary>Which drives are turned on, so that this lasts when the program is started again.</summary>
    public static readonly string TurnedOn = Path.Combine(Root, "on.txt");

    /// <summary>The ordinary folders that are synced, so that this lasts when the program is started again.</summary>
    public static readonly string Pairs = Path.Combine(Root, "pairs.txt");

    public static readonly string Log = Path.Combine(Root, "host.log");
}

using System.Diagnostics;
using Microsoft.Win32;
using SeafileSync.Tests;

namespace CloudDrives.Tests;

/// <summary>What the scenarios share: finding things in the drives, waiting for them, and asking Windows about them.</summary>
/// <param name="host">The program that shows the drives.</param>
internal abstract class DriveUse(HostControl host)
{
    protected const FileAttributes AlwaysKeep = (FileAttributes)0x00080000;
    protected const FileAttributes OnlineOnly = (FileAttributes)0x00100000;
    protected const FileAttributes NotFullyHere = (FileAttributes)0x00400000;

    /// <summary>Long enough for anything to arrive that wrongly would.</summary>
    protected static readonly TimeSpan WouldHaveArrived = TimeSpan.FromSeconds(8);

    protected static readonly string Main = Path.Combine(TestFolder.Drives, "Seafile");

    /// <summary>Where the main drive has what others shared.</summary>
    protected static readonly string Shared = Path.Combine(Main, "Shared with me");

    protected HostControl Host => host;

    /// <summary>The folder in the main drive with what one person shared. It is there only while there is something in it.</summary>
    protected static async Task<string> SharedByAsync(TestServer owner) => Path.Combine(Shared, await owner.GetNameAsync());

    /// <summary>Makes a department with a library, so that there is another drive than the main one. It is not turned on.</summary>
    /// <param name="administrator">Who makes it.</param>
    /// <param name="member">Who has the drive.</param>
    /// <param name="library">The library's name.</param>
    protected static async Task<TestDepartment> AddDepartmentAsync(TestServer administrator, TestServer member, string library)
    {
        // Departments outlast a run, and the server allows each name once.
        string name = $"{library} {Guid.NewGuid().ToString("N")[..6]}";
        (int id, string libraryId) = await administrator.CreateDepartmentAsync(name, library, member);
        return new TestDepartment(id, "Seafile - " + name, library, libraryId);
    }

    /// <summary>Waits until a library is in the main drive, and returns its folder.</summary>
    protected async Task<string> LibraryAsync(string name)
    {
        string folder = Path.Combine(Main, name);
        await RefreshUntilAsync(() => Directory.Exists(folder), $"the library {name} is there");
        return folder;
    }

    /// <summary>Has the drives look at the server now, again and again, until something is so.</summary>
    protected Task RefreshUntilAsync(Func<bool> condition, string what) => RefreshUntilAsync(() => Task.FromResult(condition()), what);

    /// <inheritdoc cref="RefreshUntilAsync(Func{bool}, string)"/>
    protected Task RefreshUntilAsync(Func<Task<bool>> condition, string what) => Wait.UntilAsync(
        async () =>
        {
            if (await condition())
            {
                return true;
            }

            await host.SendAsync("refresh");
            await Task.Delay(400);
            return await condition();
        },
        what);

    /// <summary>Everything in a folder here, in the form of <see cref="TestServer.ReadAllAsync"/>. Downloads all of it.</summary>
    protected static IReadOnlyList<string> ReadAll(string folder) =>
    [
        .. Directory.EnumerateFileSystemEntries(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Select(path =>
            {
                string relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
                return Directory.Exists(path) ? relative + "/" : $"{relative} = {File.ReadAllText(path)}";
            })
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>Waits until a library is the same here and on the server.</summary>
    /// <returns>What is in it.</returns>
    protected async Task<IReadOnlyList<string>> SettleAsync(TestServer owner, string library, string folder)
    {
        IReadOnlyList<string> here = [];
        IReadOnlyList<string> there = [];

        try
        {
            await Wait.UntilAsync(
                async () =>
                {
                    there = await TryReadAllAsync(owner, library);
                    here = TryReadAll(folder);
                    return here.SequenceEqual(there) && await host.SendAsync("library " + Path.GetFileName(folder)) == "fine";
                },
                "both sides are the same",
                40);
        }
        catch (TimeoutException e)
        {
            string state = await host.SendAsync("library " + Path.GetFileName(folder));
            throw new InvalidOperationException($"{e.Message}: {state}\nonly here: {string.Join(", ", here.Except(there).Take(10))}\nonly there: {string.Join(", ", there.Except(here).Take(10))}");
        }

        return here;
    }

    /// <summary>Everything in a library on the server, or what went wrong while something in it changed.</summary>
    protected static async Task<IReadOnlyList<string>> TryReadAllAsync(TestServer owner, string library)
    {
        try
        {
            return await owner.ReadAllAsync(library);
        }
        catch (HttpRequestException e)
        {
            // It was listed and then gone, or somewhere else, before it could be read.
            return [e.Message];
        }
    }

    protected static IReadOnlyList<string> TryReadAll(string folder)
    {
        try
        {
            return ReadAll(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // It is changing at this moment.
            return [e.Message];
        }
    }

    /// <summary>Checks that Windows refuses something with a reason a program understands.</summary>
    protected static async Task RefusedAsync(Action action, string what)
    {
        try
        {
            await Task.Run(action);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            return;
        }

        throw new InvalidOperationException("Expected to be refused: " + what);
    }

    /// <summary>Has Windows' own copying program look at what it would mirror from a folder.</summary>
    protected static int Robocopy(string folder)
    {
        ProcessStartInfo start = new("robocopy.exe", [folder, Path.Combine(TestFolder.Root, "copy"), "/MIR", "/L", "/R:0", "/W:0"])
        {
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };

        using Process robocopy = Process.Start(start)!;
        robocopy.StandardOutput.ReadToEnd();
        robocopy.WaitForExit();
        return robocopy.ExitCode;
    }

    protected static string[] Names(string folder) =>
        [.. Directory.EnumerateFileSystemEntries(folder).Select(path => Path.GetFileName(path)!).Order(StringComparer.InvariantCultureIgnoreCase)];

    /// <summary>
    /// Whether Windows shows this as the same on both sides, as Explorer's icons do. Anything else is shown as waiting.
    /// </summary>
    protected static bool IsMarkedSynced(string path) =>
        ListedItem.In(Path.GetDirectoryName(path)!).FirstOrDefault(item => item.Name == Path.GetFileName(path)) is { IsPlaceholder: true, IsInSync: true };

    /// <summary>Writes a file, if that is allowed by now.</summary>
    protected static bool TryWrite(string path, string text)
    {
        try
        {
            File.WriteAllText(path, text);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    protected static bool IsReadOnly(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly);

    protected static bool IsRefused(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>A file's contents, or null while it is just being replaced.</summary>
    protected static string? ReadOrNothing(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            return null;
        }
    }

    protected static bool IsHere(string path) => File.Exists(path) && !File.GetAttributes(path).HasFlag(NotFullyHere);

    /// <summary>The labels of the drives Windows has on record.</summary>
    protected static string[] RegisteredLabels() => [.. OwnRoots().Select(root => root.Label).Order(StringComparer.Ordinal)];

    /// <summary>The labels Explorer shows in its sidebar for those drives.</summary>
    protected static string[] SidebarLabels() =>
    [
        .. OwnRoots()
            .Select(root => Registry.GetValue($@"HKEY_CURRENT_USER\Software\Classes\CLSID\{root.Sidebar}", string.Empty, null) as string ?? "(missing)")
            .Order(StringComparer.Ordinal),
    ];

    private static IEnumerable<(string Label, string Sidebar)> OwnRoots()
    {
        using RegistryKey roots = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager")!;

        foreach (string name in roots.GetSubKeyNames().Where(name => name.StartsWith("DrivesForSeafile!", StringComparison.Ordinal)))
        {
            using RegistryKey root = roots.OpenSubKey(name)!;
            yield return ((string)root.GetValue("DisplayNameResource")!, (string?)root.GetValue("NamespaceCLSID") ?? string.Empty);
        }
    }

    /// <summary>Every file in this person's recycle bin, without the notes Windows keeps on where each came from.</summary>
    protected static string[] RecycledFiles()
    {
        string own = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        EnumerationOptions everything = new() { RecurseSubdirectories = true, AttributesToSkip = 0 };
        return [.. Directory.EnumerateFiles($@"C:\$Recycle.Bin\{own}", "*.txt", everything).Where(path => !Path.GetFileName(path).StartsWith("$I", StringComparison.Ordinal))];
    }

    /// <summary>Makes the kind of link that needs no special rights, which .NET has no call for.</summary>
    protected static void Link(string path, string target)
    {
        using Process command = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"") { CreateNoWindow = true })!;
        command.WaitForExit();
        Harness.Equal(0, command.ExitCode, "making a link");
    }
}

/// <summary>A department with one library, and its drive.</summary>
/// <param name="Id">The department's number on the server.</param>
/// <param name="Label">The name of its drive.</param>
/// <param name="LibraryName">The library's name.</param>
/// <param name="Library">The library's ID.</param>
internal sealed record TestDepartment(int Id, string Label, string LibraryName, string Library)
{
    /// <summary>What the drive is turned on by.</summary>
    public string Key => $"group-{Id}";

    /// <summary>The drive's folder.</summary>
    public string Drive => Path.Combine(TestFolder.Drives, Label);

    /// <summary>The library's folder in it.</summary>
    public string Folder => Path.Combine(Drive, LibraryName);
}

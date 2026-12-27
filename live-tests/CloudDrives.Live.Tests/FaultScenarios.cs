using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using SeafileSync.Tests;
using static SeafileSync.Tests.Harness;

namespace CloudDrives.Tests;

/// <summary>Has the drives go through what other programs of this kind were found to do wrong. See docs/known-faults.md.</summary>
internal sealed class FaultScenarios(TestServer person, HostControl host) : DriveUse(host)
{
    public (string Name, Func<Task> Body)[] All =>
    [
        ("fault: a file that grows on the server arrives whole", GrowsWhole),
        ("fault: files in compressed and encrypted folders arrive whole", FillsCompressedFolders),
        ("fault: a file never seems to end early while it arrives", ReadsWholeWhileArrivingAsync),
        ("fault: a file whose space was freed stays once it is opened again", KeepsReopenedFiles),
        ("fault: a drive whose folder was renamed while the app was closed gets it back", BringsARenamedDriveBack),
    ];

    /// <summary>
    /// Windows updates from November 2026 on are known to damage files of another program in this case. Every way a file can be
    /// here is tried, each with sizes around those in which Windows and Seafile divide files.
    /// </summary>
    private async Task GrowsWhole()
    {
        (int Before, int After)[] sizes = [(0, 5000), (100, 4097), (4096, 4097), (65_536, 70_001), (1_000_000, 1_048_577), (3_000_000, 9_000_001), (20_000_000, 45_000_003)];
        string[] ways = ["whole", "part", "online", "kept"];
        string library = await person.CreateLibraryAsync("Growing");
        Dictionary<string, byte[]> contents = [];

        async Task PutAsync(Func<(int Before, int After), int> size)
        {
            foreach (string way in ways)
            {
                foreach ((int, int) pair in sizes)
                {
                    string name = $"{way} {pair.Item1}.bin";
                    contents[name] = RandomNumberGenerator.GetBytes(size(pair));
                    await person.UploadAsync(library, name, contents[name]);
                }
            }
        }

        void CheckAll(string folder, string what)
        {
            foreach ((string name, byte[] expected) in contents)
            {
                string path = Path.Combine(folder, name);
                Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(expected), $"{name} to be whole {what}");
                Check(ReadPastMemory(path).AsSpan().SequenceEqual(expected), $"{name} to be whole {what}, read from the disk itself");
            }
        }

        await PutAsync(pair => pair.Before);
        string folder = await LibraryAsync("Growing");
        await RefreshUntilAsync(() => Names(folder).Length == contents.Count, "all files are shown");

        foreach ((int before, int _) in sizes)
        {
            File.ReadAllBytes(Path.Combine(folder, $"whole {before}.bin"));
            string kept = Path.Combine(folder, $"kept {before}.bin");
            File.SetAttributes(kept, File.GetAttributes(kept) | AlwaysKeep);
            await using FileStream part = File.OpenRead(Path.Combine(folder, $"part {before}.bin"));
            _ = await part.ReadAsync(new byte[Math.Min(before, 4096)]);
        }

        await Wait.UntilAsync(() => sizes.All(pair => IsHere(Path.Combine(folder, $"kept {pair.Before}.bin"))), "the kept files are here");

        for (int time = 0; time < 2; time++)
        {
            int more = time;
            await PutAsync(pair => pair.After + (more * 12_345));
            await RefreshUntilAsync(() => contents.All(file => new FileInfo(Path.Combine(folder, file.Key)).Length == file.Value.Length), "the new sizes show");
            await RefreshUntilAsync(() => sizes.All(pair => IsHere(Path.Combine(folder, $"kept {pair.Before}.bin"))), "the kept files are here again");
            CheckAll(folder, $"after growing {time + 1} times");
        }

        // Changed here afterwards, the server gets all of it.
        string edited = "part 3000000.bin";
        contents[edited] = [.. contents[edited], .. "and more"u8];
        await using (FileStream file = new(Path.Combine(folder, edited), FileMode.Append))
        {
            file.Write("and more"u8);
        }

        await Wait.UntilAsync(async () => (await person.DownloadAsync(library, edited)).AsSpan().SequenceEqual(contents[edited]), "the changed file is whole on the server");
        await Host.StopAsync();
        CheckAll(folder, "while the app is closed");
        await Host.StartAsync();
    }

    private async Task FillsCompressedFolders()
    {
        foreach ((string name, string program, string[] arguments) in new[]
        {
            ("Compressed", "compact.exe", new[] { "/c", "/i", "/q" }),
            ("Encrypted", "cipher.exe", ["/e"]),
        })
        {
            byte[] contents = [.. Enumerable.Range(0, 3_000_000).Select(i => (byte)(i / 50))];
            string library = await person.CreateLibraryAsync(name);
            await person.UploadAsync(library, "In/here.bin", contents);
            await person.UploadAsync(library, "In/online.bin", contents);
            string folder = Path.Combine(await LibraryAsync(name), "In");
            await RefreshUntilAsync(() => Directory.Exists(folder) && Names(folder).Length == 2, "the files are shown");
            string here = Path.Combine(folder, "here.bin");
            Check(File.ReadAllBytes(here).AsSpan().SequenceEqual(contents), "the file is whole at first");

            Equal((0, 0), (Run(program, [.. arguments, here]), Run(program, [.. arguments, folder])), $"what {program} said");
            await SettleAsync(person, library, Path.GetDirectoryName(folder)!);
            File.SetAttributes(here, (File.GetAttributes(here) & ~AlwaysKeep) | OnlineOnly);

            await Wait.UntilAsync(() => !IsHere(here), "its space is freed");
            Check(ReadPastMemory(here).AsSpan().SequenceEqual(contents), "the file is whole after its space was freed");

            byte[] larger = [.. contents, .. contents];
            await person.UploadAsync(library, "In/here.bin", larger);
            await person.UploadAsync(library, "In/late.bin", contents);
            string late = Path.Combine(folder, "late.bin");
            await RefreshUntilAsync(() => File.Exists(late) && new FileInfo(here).Length == larger.Length, "the new files are shown");
            Check(ReadPastMemory(here).AsSpan().SequenceEqual(larger), "a new version is whole");
            Check(ReadPastMemory(late).AsSpan().SequenceEqual(contents), "a new file is whole");
            Check(ReadPastMemory(Path.Combine(folder, "online.bin")).AsSpan().SequenceEqual(contents), "a file that was only online is whole");
        }
    }

    /// <summary>
    /// Opens a file again and again whose space was freed. When Windows hands over parts before the file is whole, it says now
    /// and then that the file ends where the next part is still on its way: in an encrypted folder about once in ten times.
    /// </summary>
    private async Task ReadsWholeWhileArrivingAsync()
    {
        const int rounds = 40;
        byte[] contents = [.. Enumerable.Range(0, 3_000_000).Select(i => (byte)(i / 50))];
        string library = await person.CreateLibraryAsync("Read whole");
        await person.UploadAsync(library, "In/file.bin", contents);
        string folder = Path.Combine(await LibraryAsync("Read whole"), "In");
        await RefreshUntilAsync(() => Directory.Exists(folder) && Names(folder).Length == 1, "the file is shown");
        string path = Path.Combine(folder, "file.bin");
        File.ReadAllBytes(path);
        Equal((0, 0), (Run("cipher.exe", ["/e", path]), Run("cipher.exe", ["/e", folder])), "what cipher.exe said");
        await SettleAsync(person, library, Path.GetDirectoryName(folder)!);

        for (int i = 0; i < rounds; i++)
        {
            File.SetAttributes(path, (File.GetAttributes(path) & ~AlwaysKeep) | OnlineOnly);
            await Wait.UntilAsync(() => !IsHere(path), "its space is freed");
            Check(ReadInParts(path, isPastMemory: i % 2 == 0).AsSpan().SequenceEqual(contents), $"the file is whole, round {i}");
        }
    }

    private async Task KeepsReopenedFiles()
    {
        string library = await person.CreateLibraryAsync("Reopened");
        await person.UploadAsync(library, "In/a.txt", "a"u8.ToArray());
        string folder = Path.Combine(await LibraryAsync("Reopened"), "In");
        string path = Path.Combine(folder, "a.txt");
        await RefreshUntilAsync(() => File.Exists(path), "the file is shown");
        Equal("a", File.ReadAllText(path), "contents");

        // What Explorer does for "Free up space" on a folder.
        foreach (string item in (string[])[folder, path])
        {
            File.SetAttributes(item, (File.GetAttributes(item) & ~AlwaysKeep) | OnlineOnly);
        }

        await Wait.UntilAsync(() => !IsHere(path), "the contents are dropped");
        await Task.Delay(1000);
        Equal("a", File.ReadAllText(path), "contents, asked for again");
        File.WriteAllText(Path.Combine(folder, "new.txt"), "new");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "In/new.txt") == "new", "a new file is sent");
        await Host.SendAsync("refresh");
        await Task.Delay(5000);
        Check(IsHere(path), "the file that was opened again is still here");
        Check(IsHere(Path.Combine(folder, "new.txt")), "a new file in the folder is still here");
    }

    /// <summary>Windows refuses it while the app runs, and lets it happen while the app is closed.</summary>
    private async Task BringsARenamedDriveBack()
    {
        string library = await person.CreateLibraryAsync("Renamed drive");
        await person.UploadAsync(library, "here.txt", "here"u8.ToArray());
        await person.UploadAsync(library, "online.txt", "online"u8.ToArray());
        string folder = await LibraryAsync("Renamed drive");
        await RefreshUntilAsync(() => Names(folder).Length == 2, "both are shown");
        Equal("here", File.ReadAllText(Path.Combine(folder, "here.txt")), "contents");
        string renamed = Main + " renamed";
        Check(Attempt(() => Directory.Move(Main, renamed)) is IOException, "the drive's folder not to be renamed while the app runs");

        await Host.StopAsync();
        Directory.Move(Main, renamed);
        string inner = Path.Combine(renamed, "Renamed drive");
        File.WriteAllText(Path.Combine(inner, "unsent.txt"), "unsent");
        File.WriteAllText(Path.Combine(inner, "here.txt"), "changed");

        // Something in its old place that is not this app's stays, and keeps the drive from being shown.
        Directory.CreateDirectory(Main);
        File.WriteAllText(Path.Combine(Main, "other.txt"), "other");
        await Host.StartAsync();
        await Wait.UntilAsync(async () => await Host.SendAsync("obstacle main") == renamed, "the app says where the folder is");
        Equal("other", File.ReadAllText(Path.Combine(Main, "other.txt")), "what is in the old place");
        await Host.StopAsync();
        File.Delete(Path.Combine(Main, "other.txt"));
        await Host.StartAsync();

        await Wait.UntilAsync(async () => await person.ReadAsync(library, "unsent.txt") == "unsent" && await person.ReadAsync(library, "here.txt") == "changed", "what was done in the renamed folder is sent");
        Check(!Directory.Exists(renamed), "the folder to have its own name again");
        Same(["here.txt = changed", "online.txt = online", "unsent.txt = unsent"], ReadAll(folder), "the library here");
        Equal(string.Empty, await Host.SendAsync("left-over"), "folders left behind");
    }

    /// <summary>What Windows says against something, or null when it lets it happen.</summary>
    private static Exception? Attempt(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e;
        }
    }

    private static int Run(string program, string[] arguments)
    {
        ProcessStartInfo start = new(program, arguments) { RedirectStandardOutput = true, CreateNoWindow = true };
        using Process process = Process.Start(start)!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>Reads a file from the disk itself, and not what Windows still has of it in memory.</summary>
    private static byte[] ReadPastMemory(string path) => ReadInParts(path, isPastMemory: true);

    /// <summary>Reads a file one part after the other, and fails when it ends before its length.</summary>
    /// <param name="path">The file.</param>
    /// <param name="isPastMemory">Whether to read from the disk itself, and not what Windows still has of it in memory.</param>
    private static unsafe byte[] ReadInParts(string path, bool isPastMemory)
    {
        const FileOptions pastMemory = (FileOptions)0x20000000;
        const int portion = 1 << 20;
        using SafeFileHandle file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, isPastMemory ? pastMemory : FileOptions.None);
        byte[] contents = new byte[RandomAccess.GetLength(file)];
        void* aligned = NativeMemory.AlignedAlloc(portion, 4096);

        try
        {
            for (int at = 0; at < contents.Length;)
            {
                int read = RandomAccess.Read(file, new Span<byte>(aligned, portion), at);

                if (read == 0)
                {
                    throw new EndOfStreamException(path);
                }

                new Span<byte>(aligned, read).CopyTo(contents.AsSpan(at));
                at += read;
            }

            return contents;
        }
        finally
        {
            NativeMemory.AlignedFree(aligned);
        }
    }
}

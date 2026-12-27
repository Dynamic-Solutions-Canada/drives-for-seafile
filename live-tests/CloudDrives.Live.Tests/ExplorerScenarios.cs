using SeafileSync.Tests;
using static SeafileSync.Tests.Harness;

namespace CloudDrives.Tests;

/// <summary>What the app adds to Explorer, and what it tells and does when asked: pictures, commands, waiting changes, a pause.</summary>
internal sealed class ExplorerScenarios(TestServer person, HostControl host) : DriveUse(host)
{
    private static readonly (byte, byte, byte) Red = (200, 30, 30);
    private static readonly (byte, byte, byte) Blue = (30, 30, 200);

    public (string Name, Func<Task> Body)[] All =>
    [
        ("pictures of online files show without downloading them", ShowsPictures),
        ("many pictures leave nothing behind in the app", KeepsNoBitmaps),
        ("Explorer's menu knows a single file, folder or library", KnowsSingleItems),
        ("what is not on the server yet is listed with the reason", ListsUnsentChanges),
        ("a pause holds everything back, files still open, and then all arrives", Pauses),
        ("a large upload stops for a pause and goes on after it", PausesUploads),
    ];

    private async Task ShowsPictures()
    {
        string library = await person.CreateLibraryAsync("Pictures");
        await person.UploadAsync(library, "Summer/lake.bmp", TestPicture.Make(800, 400, Red));
        await person.UploadAsync(library, "Summer/small.bmp", TestPicture.Make(640, 640, Red));
        await person.UploadAsync(library, "Summer/broken.jpg", "no picture"u8.ToArray());
        await person.UploadAsync(library, "Summer/note.txt", "no picture"u8.ToArray());
        string folder = Path.Combine(await LibraryAsync("Pictures"), "Summer");
        Names(folder);
        string lake = Path.Combine(folder, "lake.bmp");

        Equal("red 256x128", AskedPicture.Of(lake), "the picture");
        Equal("none", AskedPicture.Of(Path.Combine(folder, "broken.jpg")), "the picture of a damaged file");
        Equal("none", AskedPicture.Of(Path.Combine(folder, "note.txt")), "the picture of a text");
        Check(!IsHere(lake) && !IsHere(Path.Combine(folder, "broken.jpg")), "nothing to be downloaded for that");

        // Edited here, the server's picture is of something else.
        await File.WriteAllBytesAsync(lake, TestPicture.Make(800, 400, Blue));
        string edited = AskedPicture.Of(lake);
        Check(!edited.StartsWith("red", StringComparison.Ordinal), $"never the old picture, but it is {edited}");
        await SettleAsync(person, library, Path.GetDirectoryName(folder)!);
        Equal("blue 256x128", AskedPicture.Of(lake), "the picture of a file that is on this computer");

        // Without the server there is none, and Windows does not have to wait for that.
        await Host.SendAsync("cut");
        File.SetAttributes(Path.Combine(folder, "small.bmp"), OnlineOnly);
        await Wait.UntilAsync(() => !IsHere(Path.Combine(folder, "small.bmp")), "the file is only online");
        long start = Environment.TickCount64;
        AskedPicture.Of(Path.Combine(folder, "small.bmp"));
        Check(Environment.TickCount64 - start < 5000, "a quick answer without the server");
        await Host.SendAsync("restore");
        await Host.WaitForAsync("UpToDate");
    }

    private async Task KeepsNoBitmaps()
    {
        const int count = 40;
        string library = await person.CreateLibraryAsync("Many pictures");
        await Parallel.ForEachAsync(
            Enumerable.Range(0, count),
            new ParallelOptions { MaxDegreeOfParallelism = 4 },
            async (i, _) => await person.UploadAsync(library, $"{i}.bmp", TestPicture.Make(300 + i, 300, Red)));
        string folder = await LibraryAsync("Many pictures");
        await RefreshUntilAsync(() => Names(folder).Length == count, "all are listed");
        AskedPicture.Of(Path.Combine(folder, "0.bmp"));
        int before = int.Parse(await Host.SendAsync("bitmaps"), System.Globalization.CultureInfo.InvariantCulture);

        foreach (string path in Directory.EnumerateFiles(folder))
        {
            Check(AskedPicture.Of(path).StartsWith("red", StringComparison.Ordinal), $"a picture of {path}");
        }

        int after = int.Parse(await Host.SendAsync("bitmaps"), System.Globalization.CultureInfo.InvariantCulture);
        Check(after < before + (count / 2), $"the bitmaps to be freed, but there were {before} and are {after}");
    }

    private async Task KnowsSingleItems()
    {
        string library = await person.CreateLibraryAsync("Single items");
        await person.UploadAsync(library, "Plans/a.txt", "a"u8.ToArray());
        await person.UploadAsync(library, "Plans/b.txt", "b"u8.ToArray());
        string folder = await LibraryAsync("Single items");
        string plans = Path.Combine(folder, "Plans");
        Names(plans);

        await ChosenIsAsync(Path.Combine(plans, "a.txt"), $"{library} 'Plans/a.txt' a.txt False True");
        await ChosenIsAsync(plans, $"{library} 'Plans' Plans True True");
        await ChosenIsAsync(folder, $"{library} '' Single items True True");
        Equal("(hidden)", TextFor(Path.Combine(plans, "a.txt"), Path.Combine(plans, "b.txt")), "for two files");
        Equal("(hidden)", TextFor(Main), "for the drive itself");
        Equal("(hidden)", TextFor(Environment.SystemDirectory), "for something in no drive");

        // Until a new name is sent, the server knows the file by the old one. A new file it does not know at all.
        await Host.SendAsync("pause 60");
        File.Move(Path.Combine(plans, "a.txt"), Path.Combine(plans, "c.txt"));
        await File.WriteAllTextAsync(Path.Combine(plans, "new.txt"), "new");
        await ChosenIsAsync(Path.Combine(plans, "c.txt"), $"{library} 'Plans/a.txt' c.txt False True");
        await ChosenIsAsync(Path.Combine(plans, "new.txt"), $"{library} 'Plans/new.txt' new.txt False False");
        await Host.SendAsync("resume");
        await SettleAsync(person, library, folder);
    }

    private async Task ListsUnsentChanges()
    {
        string library = await person.CreateLibraryAsync("Unsent");
        await person.UploadAsync(library, "Docs/a.txt", "a"u8.ToArray());
        await person.UploadAsync(library, "Docs/gone.txt", "g"u8.ToArray());
        string folder = await LibraryAsync("Unsent");
        Names(Path.Combine(folder, "Docs"));
        await Wait.UntilAsync(async () => await Host.SendAsync("unsent") == string.Empty, "nothing is listed");

        await using (FileStream open = new(Path.Combine(folder, "Docs", "open.txt"), FileMode.Create, FileAccess.Write, FileShare.None))
        {
            open.Write("open"u8);
            await open.FlushAsync();
            await UnsentIsAsync("Unsent/Docs/open.txt Added InUse");
        }

        await UnsentIsAsync(string.Empty);
        await Host.SendAsync("cut");
        await File.WriteAllTextAsync(Path.Combine(folder, "Docs", "a.txt"), "a2");
        File.Delete(Path.Combine(folder, "Docs", "gone.txt"));
        Directory.CreateDirectory(Path.Combine(Main, "Not a library yet"));
        await UnsentIsAsync("Unsent/Docs/a.txt Edited InLine|Unsent/Docs/gone.txt Deleted InLine|Not a library yet Added InLine");
        Directory.Delete(Path.Combine(Main, "Not a library yet"));
        await Host.SendAsync("restore");
        await UnsentIsAsync(string.Empty);
        Same(["Docs/", "Docs/a.txt = a2", "Docs/open.txt = open"], await person.ReadAllAsync(library), "the server by then");
    }

    private async Task Pauses()
    {
        string library = await person.CreateLibraryAsync("Paused");
        await person.UploadAsync(library, "online.txt", "online"u8.ToArray());
        await person.UploadAsync(library, "edited.txt", "first"u8.ToArray());
        await person.UploadAsync(library, "kept.txt", "kept"u8.ToArray());
        string folder = await LibraryAsync("Paused");
        await RefreshUntilAsync(() => Names(folder).Length == 3, "all are listed");

        await Host.SendAsync("pause 3600");
        await Host.WaitForAsync("Paused");
        await File.WriteAllTextAsync(Path.Combine(folder, "edited.txt"), "second");
        await person.UploadAsync(library, "theirs.txt", "theirs"u8.ToArray());
        File.SetAttributes(Path.Combine(folder, "kept.txt"), AlwaysKeep);
        Equal("online", await File.ReadAllTextAsync(Path.Combine(folder, "online.txt")), "an online file during the pause");

        // Looking again on request does not end a pause either.
        await Host.SendAsync("refresh");
        await Task.Delay(TimeSpan.FromSeconds(8));
        Equal("first", await person.ReadAsync(library, "edited.txt"), "the server during the pause");
        Same(["edited.txt", "kept.txt", "online.txt"], Names(folder), "the folder during the pause");
        Check(!IsHere(Path.Combine(folder, "kept.txt")), "nothing to be downloaded by itself during the pause");
        Equal("Paused/edited.txt Edited InLine", await Host.SendAsync("unsent"), "what is listed during the pause");

        // It ends by itself.
        await Host.SendAsync("pause 3");
        await Wait.UntilAsync(async () => await person.ReadAsync(library, "edited.txt") == "second", "the change is sent after the pause");
        await Wait.UntilAsync(() => File.Exists(Path.Combine(folder, "theirs.txt")) && IsHere(Path.Combine(folder, "kept.txt")), "the rest arrives here");
        await Host.WaitForAsync("UpToDate");

        // On time as well, though Windows can wake the app a moment before the end. The change comes long before that, because
        // noticing it wakes the app too. Before, one pause in a few lasted half a minute longer.
        for (int i = 0; i < 10; i++)
        {
            await Host.SendAsync("pause 3600");
            await File.WriteAllTextAsync(Path.Combine(folder, "edited.txt"), $"after pause {i}");
            await Task.Delay(TimeSpan.FromSeconds(3));
            await Host.SendAsync("pause 1");
            await Wait.UntilAsync(async () => await person.ReadAsync(library, "edited.txt") == $"after pause {i}", $"pause {i} ends on time", 10);
        }
    }

    private async Task PausesUploads()
    {
        string library = await person.CreateLibraryAsync("Large upload");
        string folder = await LibraryAsync("Large upload");
        Names(folder);
        byte[] contents = new byte[60 * 1024 * 1024];
        new Random(5).NextBytes(contents);

        try
        {
            // Each part takes half a second, so there is time to pause in the middle.
            await Host.AnswerAsync("slow", "/block/");
            await File.WriteAllBytesAsync(Path.Combine(folder, "large.bin"), contents);
            await Wait.UntilAsync(async () => await Host.SendAsync("unsent") == "Large upload/large.bin Added Sending", "it is being sent");
            await Host.SendAsync("pause 3600");
            await Wait.UntilAsync(async () => await Host.SendAsync("unsent") is not "Large upload/large.bin Added Sending", "sending stops", 5);
            Equal("Large upload/large.bin Added InLine", await Host.SendAsync("unsent"), "what is listed once sending stopped");
            Same([], await person.ListAsync(library, "/"), "the server during the pause");
        }
        finally
        {
            await Host.AnswerAsUsualAsync();
            await Host.SendAsync("resume");
        }

        await Wait.UntilAsync(async () => (await person.ListAsync(library, "/")).Count == 1, "it is sent after all", 60);
        byte[] arrived = await person.DownloadAsync(library, "large.bin");
        Check(contents.AsSpan().SequenceEqual(arrived), "the server to have every byte of it");
        await Host.WaitForAsync("UpToDate");
    }

    private Task UnsentIsAsync(string expected) =>
        Wait.UntilAsync(async () => await Host.SendAsync("unsent") == expected, $"the list of unsent changes is '{expected}'", 40);

    private static string TextFor(params string[] paths) => AskedMenu.TextFor(DriveHost.ShareCommandId, paths);

    private async Task ChosenIsAsync(string path, string expected)
    {
        Equal("Share", TextFor(path), $"the menu for {path}");
        AskedMenu.Choose(DriveHost.ShareCommandId, [path]);
        await Wait.UntilAsync(async () => await Host.SendAsync("chosen") == expected, $"it is chosen for '{expected}'");
    }
}

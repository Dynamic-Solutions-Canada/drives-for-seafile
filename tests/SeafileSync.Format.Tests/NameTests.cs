using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Sync;
using SeafileSync.Trees;

namespace SeafileSync.Tests;

internal static class NameTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("names Windows cannot hold are recognised", Harness.Sync(RecognisesProblems)),
        ("ordinary names are let through", Harness.Sync(AllowsOrdinaryNames)),
        ("a folder leaves out what cannot be shown and says so", Harness.Sync(ListsHiddenItems)),
        ("Windows' own per-folder files are left out quietly", Harness.Sync(LeavesOutPerComputerFiles)),
        ("databases and the like are only sent once they are closed", Harness.Sync(WaitsForDatabases)),
        ("second copies get names that always fit and that are free", Harness.Sync(NamesSecondCopies)),
        ("a second copy is recognised by its name", Harness.Sync(RecognisesSecondCopies)),
    ];

    private static void RecognisesProblems()
    {
        Expect(NameProblem.ForbiddenCharacter, "a:b.txt", "what?", "a\\b", "tab\there", "");
        Expect(NameProblem.TrailingDotOrSpace, "report.", "report ");
        Expect(NameProblem.ReservedName, "CON", "con.txt", "nul", "Com1.log", "LPT\u00B2", "aux .txt");
        Expect(NameProblem.TooLong, new string('a', 256));
    }

    private static void AllowsOrdinaryNames() =>
        Expect(NameProblem.None, "Été.txt", "a.b.c", ".gitignore", "console.log", "COM10", "COM0", "~$draft.docx", "日本語", new string('a', 255));

    private static void ListsHiddenItems()
    {
        FolderView view = FolderView.Of("Trips", Trees.Folder(Trees.File("b.txt"), Trees.File("B.txt"), Trees.File("a:b"), Trees.File("ok.txt")));
        Harness.Same(["B.txt", "ok.txt"], view.Items.Keys, "shown");
        Harness.Same(
            [new HiddenItem("Trips", "a:b", NameProblem.ForbiddenCharacter), new HiddenItem("Trips", "b.txt", NameProblem.DiffersOnlyInCase)],
            view.Hidden,
            "hidden");
    }

    private static void LeavesOutPerComputerFiles()
    {
        FolderObject folder = Trees.Folder(Trees.File("Desktop.ini"), Trees.File("thumbs.db"), Trees.File("notes.txt"));
        FolderView view = FolderView.Of(string.Empty, folder);
        Harness.Same(["notes.txt"], view.Items.Keys, "shown");
        Harness.Equal(0, view.Hidden.Count, "reported");
    }

    private static void WaitsForDatabases()
    {
        string[] closed = ["Mail.pst", "Mail.OST", "Shop.accdb", "app.db", "app.db-wal", "app.sqlite-journal", "Notes.one", "PC.vhdx", "Books.QBW", "secret.hc"];
        string[] open = ["Report.docx", "Budget.xlsx", "notes.txt", "db", "one", "Drawing.dwg", "wal.txt"];
        Harness.Same(closed, closed.Concat(open).Where(LocalNames.IsSentOnceClosed), "what is only sent once it is closed");

        PretendClock clock = new();
        SettledContents settled = new(clock);

        foreach ((string name, bool isSent) in new[] { ("Report.docx", true), ("app.db", false) })
        {
            string path = Path.Combine("folder", name);
            Harness.Check(settled.Read(path, 3, Contents) is null, $"{name} to wait at the first look");
            clock.Now += TimeSpan.FromMinutes(1);
            Harness.Equal(isSent, settled.Read(path, 3, Contents) is not null, $"whether {name} is sent while it is open");
        }

        static Stream Contents() => new MemoryStream([1, 2, 3]);
    }

    private static void NamesSecondCopies()
    {
        const string mark = " (SFConflict PC 2026-12-24-22-15-03)";
        Harness.Equal($"Plan.docx{mark}.docx", Copy("Plan.docx"), "an ordinary name");
        Harness.Equal($"Folder{mark}", Copy("Folder"), "a name without an ending");
        Harness.Equal($".gitignore{mark}.gitignore", Copy(".gitignore"), "a name that is only an ending");
        Harness.Equal($"a.txt (SFConflict PC 2026-12-24-22-15-03 3).txt", Copy("a.txt", $"a.txt{mark}.txt", $"a.txt (SFConflict PC 2026-12-24-22-15-03 2).txt"), "the third copy");

        // The names that go wrong first: as long as can be, with a long ending, and cut inside a character.
        foreach (string name in new[] { new string('a', 255), new string('a', 250) + ".txt", "a." + new string('b', 253), string.Concat(Enumerable.Repeat("\U0001F600", 127)) + "a" })
        {
            string copy = Copy(name);
            Harness.Equal(NameProblem.None, LocalNames.Check(copy), $"'{copy}'");
            Harness.Check(!copy.Any(char.IsSurrogate) || copy.EnumerateRunes().All(rune => rune != System.Text.Rune.ReplacementChar), $"no half characters in '{copy}'");
            Harness.Check(ConflictNames.IsCopyOf(copy, name), $"'{copy}' to be a copy of '{name}'");
        }
    }

    private static void RecognisesSecondCopies()
    {
        Harness.Check(ConflictNames.IsCopyOf(Copy("Plan.docx"), "plan.DOCX"), "capital letters not to matter");
        Harness.Check(!ConflictNames.IsCopyOf(Copy("Plan 2.docx"), "Plan.docx"), "another file's copy not to be this one's");
        Harness.Check(!ConflictNames.IsCopyOf(Copy("Plan"), "Plan.docx"), "a copy of a shorter name not to be this one's");
        Harness.Check(!ConflictNames.IsCopyOf("Plan.docx", "Plan.docx"), "a file not to be its own copy");
    }

    private static string Copy(string name, params string[] taken) =>
        ConflictNames.For(name, "PC", new DateTimeOffset(2026, 12, 24, 22, 15, 3, TimeSpan.Zero), taken.Contains);

    private static void Expect(NameProblem problem, params string[] names)
    {
        foreach (string name in names)
        {
            Harness.Equal(problem, LocalNames.Check(name), $"'{name}'");
        }
    }
}

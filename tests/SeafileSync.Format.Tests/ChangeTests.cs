using SeafileSync.Local;
using SeafileSync.Objects;
using SeafileSync.Sync;
using SeafileSync.Trees;

namespace SeafileSync.Tests;

internal static class ChangeTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("added, removed and changed files are told apart", Harness.Sync(TellsApart)),
        ("a rename is one move, not a removal and an addition", Harness.Sync(PairsRenames)),
        ("a change of capitals only is a move", Harness.Sync(PairsCaseChanges)),
        ("of several copies, the one that kept its name is the origin of a move", Harness.Sync(PrefersSameName)),
        ("empty files are never taken for each other", Harness.Sync(IgnoresEmptyFiles)),
        ("an item that cannot be shown is not a removal", Harness.Sync(HiddenIsNotRemoved)),
    ];

    private static void TellsApart() => Harness.Same(
        ["changed notes.txt", "removed old.txt", "added new.txt"],
        Compare(
            Trees.Folder(Trees.File("old.txt"), Trees.File("notes.txt", "first"), Trees.File("same.txt")),
            Trees.Folder(Trees.File("new.txt"), Trees.File("notes.txt", "second"), Trees.File("same.txt"))),
        "changes");

    private static void PairsRenames() => Harness.Same(
        ["moved draft.docx to final.docx"],
        Compare(Trees.Folder(Trees.File("draft.docx", "text")), Trees.Folder(Trees.File("final.docx", "text"))),
        "changes");

    private static void PairsCaseChanges() => Harness.Same(
        ["moved Notes.txt to notes.txt"],
        Compare(Trees.Folder(Trees.File("Notes.txt", "text")), Trees.Folder(Trees.File("notes.txt", "text"))),
        "changes");

    private static void PrefersSameName()
    {
        RemoteChange[] changes =
        [
            new ItemRemoved(new SyncedItem(11, 1, Trees.File("copy.txt", "text"))),
            new ItemRemoved(new SyncedItem(12, 2, Trees.File("original.txt", "text"))),
            new ItemAdded(3, Trees.File("original.txt", "text")),
        ];
        Harness.Same(["moved original.txt to original.txt", "removed copy.txt"], RemoteChange.PairMoves(changes).Select(Describe), "changes");
    }

    private static void IgnoresEmptyFiles()
    {
        FolderEntry Empty(string name) => new(name, ObjectId.Empty, false, 0, 1, string.Empty);
        Harness.Same(["removed a.txt", "added b.txt"], Compare(Trees.Folder(Empty("a.txt")), Trees.Folder(Empty("b.txt"))), "changes");
    }

    private static void HiddenIsNotRemoved() => Harness.Same(
        [],
        Compare(Trees.Folder(Trees.File("a:b"), Trees.File("desktop.ini", "one")), Trees.Folder(Trees.File("desktop.ini", "two"))),
        "changes");

    private static IEnumerable<string> Compare(FolderObject before, FolderObject after)
    {
        SyncedItem[] known = [.. FolderView.Of(string.Empty, before).Items.Values.Select((entry, index) => new SyncedItem(index + 1, SyncedTree.Top, entry))];
        return RemoteChange.PairMoves([.. RemoteChange.Between(SyncedTree.Top, known, FolderView.Of(string.Empty, after))]).Select(Describe);
    }

    private static string Describe(RemoteChange change) => change switch
    {
        ItemAdded added => "added " + added.Item.Name,
        ItemRemoved removed => "removed " + removed.Item.Name,
        ItemChanged changed => "changed " + changed.After.Name,
        ItemMoved moved => $"moved {moved.Item.Name} to {moved.After.Name}",
        _ => throw new InvalidOperationException(change.ToString()),
    };
}

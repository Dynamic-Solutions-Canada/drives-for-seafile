using SeafileSync.Http;
using SeafileSync.Local;
using SeafileSync.Sync;

namespace SeafileSync.Tests;

/// <summary>Documents that are locked while they are open, and items that others have locked.</summary>
internal static class DocumentTests
{
    private static readonly TimeSpan HalfMinute = TimeSpan.FromSeconds(30);

    public static readonly (string, Func<Task>)[] All =
    [
        ("the document behind an owner file is found, whichever program made it", Harness.Sync(FindsDocuments)),
        ("a document is locked while it is open", LocksWhileOpen),
        ("a lock ends only after the last changes are saved", UnlocksAfterSaving),
        ("a new document is locked once the server has it", LocksNewDocument),
        ("a lock set by hand stays when the document is closed", LeavesLocksOfOthers),
        ("a menu offers for a file what can be done about its lock", OffersLocks),
        ("of two documents that fit, the one in use is locked", LocksTheOneInUse),
        ("a document renamed or deleted after it was closed leaves no lock", FollowsRenamedDocument),
        ("after a crash, locks of closed documents end and the others stay", CleansUpAfterCrash),
        ("an owner file left over from a crash locks nothing", IgnoresOldOwnerFiles),
        ("without the server a document opens, and is locked later", LocksOnceOnline),
        ("a document someone else locked first is noticed", NoticesLockOfOthers),
        ("a lock that ran out is renewed, one that was taken away is not", RenewsExpiredLock),
        ("taking a library away ends its locks", EndsAllLocks),
        ("what others locked is read-only here until the lock ends", ProtectsLockedFiles),
        ("read-only folders are protected, except what may be changed in them", ProtectsReadOnlyFolders),
        ("protection ends after a restart too", FreesAfterRestart),
    ];

    private static void FindsDocuments()
    {
        string[] names = ["Report.docx", "Reports.docx", "Yearly plan.docx", "Weekly plan.docx", "Budget 2026.xlsx", "a.odt", "b.wps", "~$old.docx"];
        Expect("~$Report.docx", "Report.docx");
        Expect("~$eports.docx", "Reports.docx");
        Expect("~$arly plan.docx", "Yearly plan.docx");
        Expect("~$ekly plan.docx", "Weekly plan.docx");
        Expect("~$Budget 2026.xlsx", "Budget 2026.xlsx");
        Expect("~$dget 2026.xlsx", "Budget 2026.xlsx");
        Expect("~$BUDGET 2026.XLSX", "Budget 2026.xlsx");
        Expect(".~lock.a.odt#", "a.odt");
        Expect(".~b.wps", "b.wps");
        Expect("~$port.docx");
        Expect("~$nothing.docx");
        Expect("Report.docx");
        names = ["Monthly.docx", "Bonthly.docx"];
        Expect("~$onthly.docx", "Monthly.docx", "Bonthly.docx");

        void Expect(string owner, params string[] documents) => Harness.Same(documents, OwnerFiles.DocumentsOf(owner, names), $"the documents of {owner}");
    }

    private static async Task LocksWhileOpen()
    {
        using Computer pc = await WithFilesAsync("Work/plan.docx");
        pc.OpenDocument("Work/plan.docx", "Work/~$plan.docx");
        await pc.CheckAsync();
        await pc.CheckAsync();
        Expect(pc, "lock Work/plan.docx");
        pc.CloseDocument("Work/plan.docx", "Work/~$plan.docx");
        await pc.CheckAsync();
        await pc.CheckAsync();
        Expect(pc, "lock Work/plan.docx", "unlock Work/plan.docx");
        Harness.Equal(0, pc.Server.Saves, "saves for only looking at it");
    }

    private static async Task UnlocksAfterSaving()
    {
        using Computer pc = await WithFilesAsync("plan.docx");
        pc.OpenDocument("plan.docx", "~$plan.docx");
        await pc.CheckAsync();
        pc.Folder.Replace("plan.docx", "changed");
        pc.CloseDocument("plan.docx", "~$plan.docx");
        await pc.Documents.UpdateAsync(pc.AskRules());
        Expect(pc, "lock plan.docx");
        pc.Server.IsOffline = true;
        await Harness.FailsAsync<SeafileException>(pc.CheckAsync, "a round without the server");
        await pc.Documents.UpdateAsync(pc.AskRules());
        pc.Server.IsOffline = false;
        Expect(pc, "lock plan.docx");
        await pc.CheckAsync();
        Expect(pc, "lock plan.docx", "unlock plan.docx");
        Harness.Same(["plan.docx = changed"], pc.Server.Shown, "the server");
    }

    private static async Task LocksNewDocument()
    {
        using Computer pc = await WithFilesAsync("other.txt");
        pc.Folder.Write("new.docx", "first");
        pc.OpenDocument("new.docx", "~$new.docx");
        await pc.Documents.UpdateAsync(pc.AskRules());
        Expect(pc);
        pc.Folder.InUse.Remove("new.docx");
        await pc.CheckAsync();
        Expect(pc, "lock new.docx");
    }

    private static async Task LeavesLocksOfOthers()
    {
        using Computer pc = await WithFilesAsync("plan.docx", "own.docx", "free.docx");
        await pc.Documents.SetByHandAsync("plan.docx", isLock: true);
        await Session("plan.docx", "~$plan.docx");
        Expect(pc, "lock plan.docx");

        // Locking an open document by hand makes the lock one that stays.
        pc.OpenDocument("own.docx", "~$own.docx");
        await pc.CheckAsync();
        await pc.Documents.SetByHandAsync("own.docx", isLock: true);
        pc.CloseDocument("own.docx", "~$own.docx");
        await pc.CheckAsync();
        Harness.Check(pc.Server.LockedByMe.SetEquals(["plan.docx", "own.docx"]), "both to stay locked");

        // Unlocking an open one by hand means that others may have it.
        pc.OpenDocument("free.docx", "~$free.docx");
        await pc.CheckAsync();
        await pc.Documents.SetByHandAsync("free.docx", isLock: false);
        await pc.CheckAsync();
        Harness.Check(!pc.Server.LockedByMe.Contains("free.docx"), "the unlocked document to stay unlocked");

        async Task Session(string path, string owner)
        {
            await pc.CheckAsync();
            pc.OpenDocument(path, owner);
            await pc.CheckAsync();
            pc.CloseDocument(path, owner);
            await pc.CheckAsync();
        }
    }

    private static async Task LocksTheOneInUse()
    {
        using Computer pc = await WithFilesAsync("Monthly.docx", "Bonthly.docx");
        pc.OpenDocument("Bonthly.docx", "~$onthly.docx");
        await pc.CheckAsync();
        Expect(pc, "lock Bonthly.docx");
    }

    private static async Task FollowsRenamedDocument()
    {
        using Computer pc = await WithFilesAsync("a.docx", "b.docx");
        pc.OpenDocument("a.docx", "~$a.docx");
        pc.OpenDocument("b.docx", "~$b.docx");
        await pc.CheckAsync();
        pc.CloseDocument("a.docx", "~$a.docx");
        pc.CloseDocument("b.docx", "~$b.docx");
        pc.Folder.MoveTo("a.docx", "renamed.docx");
        pc.Folder.Delete("b.docx");

        // The pretend server does not move locks along as the real one does.
        pc.Server.LockedByMe.Clear();
        pc.Server.LockedByMe.Add("renamed.docx");
        await pc.CheckAsync();
        Harness.Same(["lock a.docx", "lock b.docx", "unlock renamed.docx"], pc.Server.LockRequests.Order(StringComparer.Ordinal), "requests");
        Harness.Check(!pc.Documents.HasWork, "nothing left to look after");
    }

    private static async Task CleansUpAfterCrash()
    {
        using Computer pc = await WithFilesAsync("closed.docx", "Work/open.docx");
        pc.OpenDocument("closed.docx", "~$closed.docx");
        pc.OpenDocument("Work/open.docx", "Work/~$open.docx");
        await pc.CheckAsync();
        pc.Folder.InUse.ExceptWith(["closed.docx", "~$closed.docx"]);
        pc.Restart();
        pc.Server.LockRequests.Clear();
        await pc.CheckAsync();
        Expect(pc, "unlock closed.docx");
        pc.CloseDocument("Work/open.docx", "Work/~$open.docx");
        await pc.CheckAsync();
        Expect(pc, "unlock closed.docx", "unlock Work/open.docx");
    }

    private static async Task IgnoresOldOwnerFiles()
    {
        using Computer pc = await WithFilesAsync("plan.docx");
        pc.Folder.Write("~$plan.docx", "me");
        pc.Documents.NoticeFolder(string.Empty);
        await pc.CheckAsync();
        Expect(pc);

        // One that appears now counts, but not for long when nothing has the document open.
        pc.Documents.NoticeCreated("~$plan.docx");
        await pc.CheckAsync();
        pc.Wait(HalfMinute);
        await pc.CheckAsync();
        Expect(pc, "lock plan.docx", "unlock plan.docx");
    }

    private static async Task LocksOnceOnline()
    {
        using Computer pc = await WithFilesAsync("plan.docx");
        pc.OpenDocument("plan.docx", "~$plan.docx");
        pc.Server.IsOffline = true;
        await pc.Documents.UpdateAsync(pc.AskRules());
        pc.Server.IsOffline = false;
        Expect(pc);
        pc.Wait(HalfMinute);
        await pc.CheckAsync();
        Expect(pc, "lock plan.docx");
    }

    private static async Task OffersLocks()
    {
        using Computer pc = await WithFilesAsync("free.txt", "mine.txt", "theirs.txt", "Fixed/read.txt");
        pc.Server.LockedByMe.Add("mine.txt");
        pc.Server.Locked.Add("theirs.txt");
        ChangeRules rules = new([new("mine.txt", true), new("theirs.txt", false)], [new("Fixed", false, true)]);
        pc.Folder.Write("new.txt", "not on the server yet");

        Dictionary<string, LockOffer> expected = new()
        {
            ["free.txt"] = LockOffer.Lock,
            ["mine.txt"] = LockOffer.Unlock,
            ["theirs.txt"] = LockOffer.Wait,
            ["Fixed/read.txt"] = LockOffer.None,
            ["Fixed"] = LockOffer.None,
            ["new.txt"] = LockOffer.None,
        };

        foreach ((string path, LockOffer offer) in expected)
        {
            Harness.Equal(offer, pc.Documents.OfferFor(rules, path), path);
        }

        Harness.Equal(LockOffer.Lock, LockChoice.ForAll([LockOffer.Lock, LockOffer.Lock]), "two that can be locked");
        Harness.Equal(LockOffer.None, LockChoice.ForAll([LockOffer.Lock, LockOffer.Unlock]), "two that differ");
        Harness.Equal(LockOffer.None, LockChoice.ForAll([]), "nothing");
    }

    private static async Task NoticesLockOfOthers()
    {
        using Computer pc = await WithFilesAsync("plan.docx");
        ChangeRules before = pc.AskRules();
        pc.Server.Locked.Add("plan.docx");
        pc.OpenDocument("plan.docx", "~$plan.docx");
        Harness.Check(await pc.Documents.UpdateAsync(before), "the lock to be news");
        await pc.CheckAsync();
        Harness.Equal(ItemAccess.ReadOnly, pc.Folder.Access.GetValueOrDefault("plan.docx"), "what programs may do");
        pc.CloseDocument("plan.docx", "~$plan.docx");
        await pc.CheckAsync();
        Expect(pc);
        Harness.Check(pc.Server.Locked.Contains("plan.docx"), "their lock to stay");
    }

    private static async Task RenewsExpiredLock()
    {
        using Computer pc = await WithFilesAsync("plan.docx");
        pc.OpenDocument("plan.docx", "~$plan.docx");
        await pc.CheckAsync();
        pc.Server.LockedByMe.Clear();
        pc.Wait(HalfMinute);
        await pc.CheckAsync();
        Expect(pc, "lock plan.docx");
        pc.Wait(TimeSpan.FromHours(12));
        await pc.CheckAsync();
        Expect(pc, "lock plan.docx", "lock plan.docx");
    }

    private static async Task EndsAllLocks()
    {
        using Computer pc = await WithFilesAsync("a.docx", "b.docx");
        await pc.Documents.SetByHandAsync("b.docx", isLock: true);
        pc.OpenDocument("a.docx", "~$a.docx");
        await pc.CheckAsync();
        await pc.Documents.EndAllAsync();
        Expect(pc, "lock b.docx", "lock a.docx", "unlock a.docx");
    }

    private static async Task ProtectsLockedFiles()
    {
        using Computer pc = await WithFilesAsync("Work/plan.docx", "Work/other.docx");
        pc.Server.Locked.UnionWith(["Work/plan.docx", "Work/gone.docx"]);
        await pc.CheckAsync();
        Access(pc, "Work/plan.docx ReadOnly");
        pc.Server.Locked.Clear();
        await pc.CheckAsync();
        Access(pc);
    }

    private static async Task ProtectsReadOnlyFolders()
    {
        using Computer pc = await WithFilesAsync("Fixed/a.txt", "Fixed/Ours/b.txt", "Open/c.txt");
        ChangeRules rules = new([], [new("Fixed", CanWrite: false, IsPersonal: false), new("Fixed/Ours", CanWrite: true, IsPersonal: false)]);
        pc.Protection.Update(rules);
        Access(pc, "Fixed ReadOnly", "Fixed/Ours Writable");
        pc.Protection.Update(new ChangeRules([], [new("Fixed/Ours", CanWrite: false, IsPersonal: false)]));
        Access(pc, "Fixed/Ours ReadOnly");
        pc.Protection.Update(ChangeRules.None);
        Access(pc);
    }

    private static async Task FreesAfterRestart()
    {
        using Computer pc = await WithFilesAsync("plan.docx");
        pc.Server.Locked.Add("plan.docx");
        await pc.CheckAsync();
        pc.Restart();
        pc.Server.Locked.Clear();
        await pc.CheckAsync();
        Access(pc);
    }

    private static async Task<Computer> WithFilesAsync(params string[] paths)
    {
        Computer pc = new();
        pc.Server.Edit(all =>
        {
            foreach (string path in paths)
            {
                all[path] = path;
            }
        });
        await pc.OpenAllAsync();
        return pc;
    }

    private static void Expect(Computer pc, params string[] requests) => Harness.Same(requests, pc.Server.LockRequests, "requests");

    private static void Access(Computer pc, params string[] expected) =>
        Harness.Same(expected, pc.Folder.Access.Select(item => $"{item.Key} {item.Value}").Order(StringComparer.Ordinal), "what programs may do");
}

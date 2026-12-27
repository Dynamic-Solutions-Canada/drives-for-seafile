using SeafileSync.Tests;

return await Harness.RunAsync(
[
    .. FormatTests.All,
    .. AddressTests.All,
    .. DriveTests.All,
    .. NameTests.All,
    .. ChangeTests.All,
    .. BlockCacheTests.All,
    .. ClientTests.All,
    .. PieceTests.All,
    .. StateTests.All,
    .. SyncTests.All,
    .. RandomTests.All,
    .. TroubleTests.All,
    .. PlaceTests.All,
    .. SequenceTests.All,
    .. SequenceTests.OfDrives,
    .. StopTests.All,
    .. DocumentTests.All,
    .. UnsentTests.All,
    .. PauseTests.All,
    .. MovedTests.All,
    .. ItemTests.All,
    .. ChoiceTests.All,
    .. ShortcutTests.All,
    .. OrdinaryFolders.All,
]);

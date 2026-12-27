using SeafileSync.Tests;

await using TestServer server = await TestServer.ConnectAsync();

// Every scenario has a library of its own, so the groups run side by side.
int[] results = await Task.WhenAll(
    Harness.RunAsync(new AccountScenarios(server).All),
    Harness.RunAsync(new LibraryScenarios(server).All),
    Harness.RunAsync(new SyncScenarios(server).All),
    Harness.RunAsync(new ItemScenarios(server).All),
    Harness.RunAsync(new SavingScenarios(server).All),
    Harness.RunAsync(new MessageScenarios(server).All));

return results.Max();

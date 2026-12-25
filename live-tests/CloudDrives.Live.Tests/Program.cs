using CloudDrives.Explorer;
using CloudDrives.Tests;
using SeafileSync.Tests;

// Windows starts the packaged program without arguments: that one shows the drives. The test script starts a second
// one, outside the package, with "check": that one uses them.
// Windows itself starts the packaged one with this argument, when Explorer's menu opens and no drives are shown.
if (args.Contains(ExplorerParts.Argument))
{
    ExplorerParts.AnswerForClosedApp([DriveHost.LockCommandId, DriveHost.ShareCommandId], DriveHost.ThumbnailsId);
    return 0;
}

if (args is not ["check"])
{
    return await DriveHost.RunAsync();
}

ProgramView.ShowPlaceholders();
await using TestServer administrator = await TestServer.ConnectAsync();
await using TestServer person = await administrator.AddPersonAsync("windows");
await using HostControl host = new(person);
await host.StartAsync();

// Words from the names of the scenarios to run, for working on some of them, with "|" between them. All when not set.
string[] only = (Environment.GetEnvironmentVariable("CLOUD_DRIVES_TEST_ONLY") ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries);
(string Name, Func<Task> Body)[] all = [.. new DriveScenarios(administrator, person, host).All, .. new EditingScenarios(person, host).All, .. new SafetyScenarios(administrator, person, host).All, .. new LockScenarios(administrator, person, host).All, .. new ExplorerScenarios(person, host).All];

return await Harness.RunAsync(only.Length == 0 ? all : [.. all.Where(scenario => only.Any(words => scenario.Name.Contains(words, StringComparison.OrdinalIgnoreCase)))]);

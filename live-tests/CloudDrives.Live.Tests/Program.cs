using CloudDrives.Explorer;
using CloudDrives.Tests;
using SeafileSync.Tests;

// Windows starts the packaged program without arguments: that one shows the drives. The test script starts a second
// one, outside the package, with "check": that one uses them.
// Windows itself starts the packaged one with this argument, when Explorer's menu opens and no drives are shown.
if (args.Contains(ExplorerParts.Argument))
{
    ExplorerParts.AnswerForClosedApp(DriveHost.MenuId, DriveHost.ThumbnailsId);
    return 0;
}

// The test script runs this outside the package. It needs neither the server nor the drives.
if (args is ["disk"])
{
    ProgramView.ShowPlaceholders();
    return await Harness.RunAsync(DiskProgram.Choose([.. new DiskScenarios().All, .. DiskProgram.PretendComputers()]));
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

return await Harness.RunAsync(DiskProgram.Choose([.. new DriveScenarios(administrator, person, host).All, .. new EditingScenarios(person, host).All, .. new SafetyScenarios(administrator, person, host).All, .. new LockScenarios(administrator, person, host).All, .. new ExplorerScenarios(person, host).All, .. new FolderScenarios(administrator, person, host).All, .. new FaultScenarios(person, host).All]));

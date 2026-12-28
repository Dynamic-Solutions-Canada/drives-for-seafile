using System.Net.Http.Headers;
using SeafileSync.Drives;
using SeafileSync.Http;
using SeafileSync.Web;

namespace SeafileSync.Tests;

/// <summary>Signing in and finding out what an account has.</summary>
internal sealed class AccountScenarios(TestServer server)
{
    public static readonly ProductInfoHeaderValue Product = new("SeafileSyncLiveTests", "1.0");

    private static readonly Device ThisDevice = new(Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()) + "00000000", "Live test PC", "1.0.0");

    public (string, Func<Task>)[] All =>
    [
        ("the server says what it is", DescribesServer),
        ("signing in lists this computer on the server", SignsIn),
        ("a wrong password is refused as such", RefusesWrongPassword),
        ("a signed-out token stops working", SignsOut),
        ("an address with no server behind it is offline", ReportsOffline),
        ("own, department and shared libraries end up in the right drives", ArrangesDrives),
    ];

    private async Task DescribesServer()
    {
        using SeafileHttp http = new(server.Address, Product);
        ServerInfo info = await new AccountClient(http).GetServerInfoAsync();
        Harness.Check(info.IsProfessional && info.Version.StartsWith("13.", StringComparison.Ordinal), $"Professional 13, not {info}");
    }

    private async Task SignsIn()
    {
        using SeafileHttp http = new(server.Address, Product);
        string token = await new AccountClient(http).SignInAsync(server.User, server.Password, null, ThisDevice);
        Account account = await new AccountClient(http, token).GetAccountAsync();
        Harness.Equal(server.User, account.Id, "account");
        Harness.Check((await server.GetDeviceNamesAsync()).Contains(ThisDevice.Name), "this computer among the linked devices");
    }

    private async Task RefusesWrongPassword()
    {
        await using TestServer person = await server.AddPersonAsync("wrong");
        using SeafileHttp http = new(server.Address, Product);
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => new AccountClient(http).SignInAsync(person.User, "not it", null, ThisDevice), "a wrong password");
        Harness.Equal(SeafileError.SignInRejected, e.Error, "reason");
    }

    private async Task SignsOut()
    {
        using SeafileHttp http = new(server.Address, Product);
        AccountClient client = new(http, await new AccountClient(http).SignInAsync(server.User, server.Password, null, ThisDevice));
        await client.GetAccountAsync();
        await client.SignOutAsync();
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => client.GetAccountAsync(), "a token that was signed out");
        Harness.Equal(SeafileError.SignInRejected, e.Error, "reason");
    }

    private static async Task ReportsOffline()
    {
        using SeafileHttp http = new(new Uri("http://127.0.0.1:9/"), Product);
        SeafileException e = await Harness.FailsAsync<SeafileException>(() => new AccountClient(http).GetServerInfoAsync(), "nothing listening");
        Harness.Equal(SeafileError.Offline, e.Error, "reason");
    }

    private async Task ArrangesDrives()
    {
        string mark = Guid.NewGuid().ToString("N")[..6];
        string own = await server.CreateLibraryAsync($"Own {mark}");
        (int department, string departmentLibrary) = await server.CreateDepartmentAsync($"Family {mark}", $"Family files {mark}");

        await using TestServer friend = await server.AddPersonAsync("friend");
        string shared = await friend.CreateLibraryAsync($"Shared {mark}");
        await friend.ShareAsync(shared, server, "r");
        string encrypted = await server.CreateEncryptedLibraryAsync($"Encrypted {mark}", "a password for nothing");

        using SeafileHttp http = new(server.Address, Product);
        AccountClient client = new(http, await new AccountClient(http).SignInAsync(server.User, server.Password, null, ThisDevice));
        IReadOnlyList<Drive> drives = DriveLayout.Arrange(await client.GetLibrariesAsync(), await client.GetDepartmentsAsync());

        Library FindIn(string key, string id) => drives.Single(drive => drive.Key == key).Libraries.Single(library => library.Id == id);

        Harness.Check(FindIn(DriveLayout.MainKey, own) is { CanWrite: true, IsSupported: true }, "the own library in the main drive");
        Harness.Check(FindIn(DriveLayout.MainKey, encrypted) is { Encrypted: true, IsSupported: false }, "the encrypted library, which cannot be opened yet");
        Harness.Check(FindIn(DriveLayout.GroupKey(department), departmentLibrary).CanWrite, "the department's library in its drive");
        Library fromFriend = FindIn(DriveLayout.MainKey, shared);
        Harness.Check(!fromFriend.CanWrite, "the shared library, read only");
        Harness.Equal(LibraryKind.SharedWithMe, fromFriend.Kind, "its kind");
        Harness.Equal(await friend.GetNameAsync(), fromFriend.OwnerName, "who shared it");
        Harness.Check(fromFriend.OwnerEmail.StartsWith("friend-", StringComparison.Ordinal), $"their address, not {fromFriend.OwnerEmail}");
        Harness.Check(FindIn(DriveLayout.MainKey, own) is { OwnerName: "", OwnerEmail: "" }, "no sharer for an own library");

        Drive family = drives.Single(drive => drive.Key == DriveLayout.GroupKey(department));
        Harness.Equal(DriveKind.Department, family.Kind, "kind");
        Harness.Equal($"Seafile - Family {mark}", DriveLabels.For(family), "label");
    }
}

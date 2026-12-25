using SeafileSync.Http;

namespace SeafileSync.Tests;

internal static class AddressTests
{
    public static readonly (string, Func<Task>)[] All =
    [
        ("a typed server address is understood", Harness.Sync(Understands)),
        ("something that is not a server address is refused", Harness.Sync(Refuses)),
    ];

    private static void Understands()
    {
        Expect("files.example.com", "https://files.example.com/");
        Expect("  https://files.example.com  ", "https://files.example.com/");
        Expect("https://example.com/seafile", "https://example.com/seafile/");
        Expect("https://files.example.com:8443/?next=/library/#top", "https://files.example.com:8443/");
        Expect("http://192.168.0.10:8000", "http://192.168.0.10:8000/");
    }

    private static void Refuses()
    {
        foreach (string? text in new[] { null, "", "   ", "ftp://example.com", "https://user:pass@example.com", "file:///c:/", "http://" })
        {
            Harness.Check(!ServerAddress.TryParse(text, out _), $"'{text}' to be refused");
        }
    }

    private static void Expect(string text, string expected)
    {
        Harness.Check(ServerAddress.TryParse(text, out Uri? address), $"'{text}' to be accepted");
        Harness.Equal(expected, address!.AbsoluteUri, text);
    }
}

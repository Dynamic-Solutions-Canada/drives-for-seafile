namespace SeafileSync.Web;

/// <summary>An address that opens one file or folder for anybody who has it, without an account.</summary>
/// <param name="Token">The server's name for it.</param>
/// <param name="Address">What to pass on.</param>
/// <param name="Password">What visitors have to enter first. Null when nothing.</param>
/// <param name="Expires">When it stops working. Null when it never does.</param>
/// <param name="IsExpired">Whether it stopped working already.</param>
public sealed record ShareLink(string Token, string Address, string? Password, DateTimeOffset? Expires, bool IsExpired);

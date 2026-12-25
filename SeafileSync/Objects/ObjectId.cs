using System.Security.Cryptography;

namespace SeafileSync.Objects;

/// <summary>
/// The names Seafile gives to everything it stores. Each is the SHA-1 of the thing's own contents, as 40
/// lower-case hexadecimal digits, so the same contents always have the same name and never change.
/// </summary>
public static class ObjectId
{
    public const int Length = 40;

    /// <summary>Stands for an empty file or an empty folder, neither of which is stored.</summary>
    public const string Empty = "0000000000000000000000000000000000000000";

    public static bool IsValid(string? id) =>
        id is { Length: Length } && id.AsSpan().IndexOfAnyExcept("0123456789abcdef") < 0;

    /// <summary>The name the given contents have.</summary>
    public static string For(ReadOnlySpan<byte> contents)
    {
        // SHA-1 is Seafile's format, not a choice made here, and names contents rather than protecting anything.
        Span<byte> hash = stackalloc byte[SHA1.HashSizeInBytes];
        SHA1.HashData(contents, hash);
        return Convert.ToHexStringLower(hash);
    }
}

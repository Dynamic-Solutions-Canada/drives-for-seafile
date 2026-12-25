using System.Text.Json.Serialization;

namespace SeafileSync.Protocol;

/// <summary>A file that somebody keeps to themselves on the server for a while.</summary>
/// <param name="Path">The file, with forward slashes and none at the start.</param>
/// <param name="IsMine">Whether this account locked it, on this computer or another.</param>
public sealed record FileLock(string Path, bool IsMine);

/// <summary>What an account may do in one folder of a library and below it, where that differs from the library.</summary>
/// <param name="Path">The folder, with forward slashes and none at the start.</param>
/// <param name="CanWrite">Whether it may change something there.</param>
/// <param name="IsPersonal">Whether it is meant for this account itself, which counts for more than for a group it is in.</param>
public sealed record FolderRight(string Path, bool CanWrite, bool IsPersonal)
{
    /// <summary>
    /// Whether what is in the folder may only be looked at on the server's website, or not even that. The server then
    /// wants no program to keep a copy.
    /// </summary>
    public bool IsWebsiteOnly { get; init; }
}

/// <summary>One library in a question about several.</summary>
/// <param name="RepoId">The library.</param>
/// <param name="Token">What opens it.</param>
/// <param name="Ts">When the server last answered, by its own word, to be told only of news. Zero asks for everything.</param>
internal sealed record RulesQuestionJson(string RepoId, string Token, long Ts);

internal sealed record LocksJson(string? RepoId, LockedFileJson[]? LockedFiles);

internal sealed record LockedFileJson(string? Path, int ByMe);

internal sealed record FolderRightsJson(string? RepoId, FolderRightJson[]? UserPerms, FolderRightJson[]? GroupPerms);

internal sealed record FolderRightJson(string? Path, string? Permission);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(RulesQuestionJson[]))]
[JsonSerializable(typeof(LocksJson[]))]
[JsonSerializable(typeof(FolderRightsJson[]))]
internal sealed partial class RulesJson : JsonSerializerContext;

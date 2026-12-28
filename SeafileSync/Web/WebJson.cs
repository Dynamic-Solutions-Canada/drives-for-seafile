using System.Text.Json.Serialization;

namespace SeafileSync.Web;

// The web interface's answers, holding only the fields that are used.

/// <summary>Why a request was refused, in the server's own words.</summary>
internal sealed record RefusalAnswer(string? ErrorMsg);

internal sealed record TokenAnswer(string? Token);

internal sealed record ServerInfoAnswer(string? Version, string[]? Features);

internal sealed record AccountAnswer(string? Email, string? Name, string? ContactEmail);

internal sealed record DepartmentAnswer(int Id, string? Name);

internal sealed record NewLibraryAnswer(string? RepoId);

internal sealed record ShareLinkAnswer(string? Token, string? Link, string? Password, string? ExpireDate, bool IsExpired);

/// <summary>A file or folder in a list of what is in a folder.</summary>
internal sealed record ItemAnswer(string? Type, string? Name);

internal sealed record LibraryAnswer
{
    public string? Type { get; init; }

    public string? Id { get; init; }

    public string? Name { get; init; }

    // Spelled as one word by the server, unlike its other names.
    [JsonPropertyName("groupid")]
    public int? GroupId { get; init; }

    public string? GroupName { get; init; }

    public string? Owner { get; init; }

    public string? OwnerName { get; init; }

    public string? OwnerContactEmail { get; init; }

    public string? Permission { get; init; }

    // Written as true, 1 or "" by different server versions.
    [JsonConverter(typeof(LooseBooleanConverter))]
    public bool Encrypted { get; init; }

    public int Version { get; init; }

    public long? Size { get; init; }

    public string? HeadCommitId { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(TokenAnswer))]
[JsonSerializable(typeof(ServerInfoAnswer))]
[JsonSerializable(typeof(AccountAnswer))]
[JsonSerializable(typeof(DepartmentAnswer[]))]
[JsonSerializable(typeof(LibraryAnswer[]))]
[JsonSerializable(typeof(NewLibraryAnswer))]
[JsonSerializable(typeof(ItemAnswer[]))]
[JsonSerializable(typeof(ShareLinkAnswer))]
[JsonSerializable(typeof(ShareLinkAnswer[]))]
[JsonSerializable(typeof(RefusalAnswer))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(string))]
internal sealed partial class WebJson : JsonSerializerContext;

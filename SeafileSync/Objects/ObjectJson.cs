using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SeafileSync.Objects;

// Seafile's stored formats, holding only the fields that are read. RecordText writes them.

internal sealed record FolderJson(int Type, EntryJson[]? Dirents);

internal sealed record EntryJson(string? Id, int Mode, string? Modifier, long Mtime, string? Name, long Size);

internal sealed record FileJson(int Type, long Size, string[]? BlockIds);

internal sealed record CommitJson(string? CommitId, string? RootId, string? RepoName, string? ParentId, string? SecondParentId, long Ctime);

internal sealed record HeadJson(string? HeadCommitId, int IsCorrupted);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(FolderJson))]
[JsonSerializable(typeof(FileJson))]
[JsonSerializable(typeof(CommitJson))]
[JsonSerializable(typeof(HeadJson))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(long[]))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class ObjectJson : JsonSerializerContext;

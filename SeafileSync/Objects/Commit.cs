using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SeafileSync.Http;

namespace SeafileSync.Objects;

/// <summary>One saved state of a library. Every change on the server makes a new one.</summary>
/// <param name="Id">The commit's own ID.</param>
/// <param name="RootId">The library's top folder at that moment.</param>
/// <param name="LibraryName">The library's name at that moment.</param>
/// <param name="ParentId">The state before it. Null for a library's first commit.</param>
/// <param name="Created">When it was made, in seconds since 1970 (UTC).</param>
/// <param name="Contents">The record as the server stores it.</param>
public sealed record Commit(string Id, string RootId, string LibraryName, string? ParentId, long Created, byte[] Contents)
{
    /// <summary>The other state this one joins, when two people saved at the same moment. Otherwise null.</summary>
    public string? SecondParentId { get; init; }

    /// <summary>What describes one commit and must not be carried over to the next.</summary>
    private static readonly string[] OwnFields = ["conflict", "new_merge", "repaired", "device_name", "client_version"];

    /// <summary>
    /// How far a computer's clock may be behind a state's time for that time to be believed, in seconds: 90 days. A state
    /// from further ahead comes from a computer whose clock is wrong.
    /// </summary>
    private const long MostBehind = 90L * 24 * 60 * 60;

    /// <exception cref="SeafileException">The contents are not a commit.</exception>
    public static Commit Parse(ReadOnlySpan<byte> json)
    {
        CommitJson commit = SeafileHttp.ParseJson(json, ObjectJson.Default.CommitJson);

        if (!ObjectId.IsValid(commit.CommitId) || !ObjectId.IsValid(commit.RootId))
        {
            throw new SeafileException(SeafileError.UnexpectedAnswer, "A saved state of the library cannot be read.");
        }

        return new Commit(commit.CommitId!, commit.RootId!, commit.RepoName ?? string.Empty, commit.ParentId, commit.Ctime, json.ToArray()) { SecondParentId = commit.SecondParentId };
    }

    /// <summary>
    /// When to say that a state was made that follows this one. A server that keeps history for a limited time drops
    /// everything before the first state that is older than that, so one from a computer whose clock is behind could cost
    /// everyone the versions before it.
    /// </summary>
    /// <param name="now">This computer's time, in seconds since 1970 (UTC).</param>
    /// <returns>
    /// That time, or a second after this state if that is later. One far in the future is a fault that must not spread. Two
    /// states never get the same time, because one that brings back the contents of an earlier one would also get its ID.
    /// </returns>
    public long TimeAfter(long now) => Created >= now && Created - now <= MostBehind ? Created + 1 : now;

    /// <summary>Describes a new state that follows this one.</summary>
    /// <param name="rootId">The new top folder.</param>
    /// <param name="author">Who made the change, and on which computer.</param>
    /// <param name="description">What changed, for the library's history on the server.</param>
    /// <param name="created">When, in seconds since 1970 (UTC).</param>
    public Commit Next(string rootId, Author author, string description, long created)
    {
        // The newest commit also carries the library's name and settings, so everything else is taken over as it is.
        JsonObject record = JsonNode.Parse(Contents)!.AsObject();

        foreach (string field in OwnFields)
        {
            record.Remove(field);
        }

        string id = IdOf(rootId, author, description, created);
        record["commit_id"] = id;
        record["root_id"] = rootId;
        record["creator_name"] = author.Account;
        record["creator"] = author.DeviceId;
        record["description"] = description;
        record["ctime"] = created;
        record["parent_id"] = Id;
        record["second_parent_id"] = null;
        record["device_name"] = author.DeviceName;
        record["client_version"] = author.AppVersion;
        return new Commit(id, rootId, LibraryName, Id, created, JsonSerializer.SerializeToUtf8Bytes(record, ObjectJson.Default.JsonObject));
    }

    /// <summary>A commit's ID is made from these fields rather than from the whole record.</summary>
    private static string IdOf(string rootId, Author author, string description, long created)
    {
        byte[] time = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(time, created);
        return ObjectId.For([.. Encoding.UTF8.GetBytes(rootId + author.DeviceId + author.Account + description), .. time]);
    }
}

/// <summary>Who a change is saved under, as the library's history on the server shows it.</summary>
/// <param name="Account">The server's own name for the account.</param>
/// <param name="DeviceId">This computer's 40 hexadecimal digits.</param>
/// <param name="DeviceName">The name people recognise this computer by.</param>
/// <param name="AppVersion">This app's version, as three numbers.</param>
public sealed record Author(string Account, string DeviceId, string DeviceName, string AppVersion);

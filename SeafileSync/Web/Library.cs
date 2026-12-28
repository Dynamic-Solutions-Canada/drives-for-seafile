namespace SeafileSync.Web;

/// <summary>How a library comes to be visible to an account.</summary>
public enum LibraryKind
{
    /// <summary>The account owns it.</summary>
    Mine,

    /// <summary>Another person shared it with this account directly.</summary>
    SharedWithMe,

    /// <summary>It belongs to, or is shared with, a department or group the account is in.</summary>
    Group,

    /// <summary>It is shared with everyone on the server.</summary>
    SharedWithAll,
}

/// <summary>
/// One library as the server lists it. The same library is listed once for every way the account can see it, so
/// one that its owner also shared with a group appears twice, with the same <see cref="Id"/>.
/// </summary>
public sealed record Library
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required LibraryKind Kind { get; init; }

    /// <summary>The department or group, for <see cref="LibraryKind.Group"/>.</summary>
    public int? GroupId { get; init; }

    public string? GroupName { get; init; }

    /// <summary>The owner's sign-in name, for telling apart people with the same name.</summary>
    public string Owner { get; init; } = string.Empty;

    /// <summary>
    /// The name of the person, or of the department, that shared it. Only for <see cref="LibraryKind.SharedWithMe"/>, and empty
    /// when the server does not say.
    /// </summary>
    public string OwnerName { get; init; } = string.Empty;

    /// <summary>The address that people know the owner by. Empty for a department, and when the server does not say.</summary>
    public string OwnerEmail { get; init; } = string.Empty;

    /// <summary>Who shared it, as well as the server says.</summary>
    public string SharerName => OwnerName.Length > 0 ? OwnerName : Owner;

    public bool CanWrite { get; init; }

    public bool Encrypted { get; init; }

    /// <summary>The storage format. Version 0 dates from before 2014 and stores folders in another way.</summary>
    public int FormatVersion { get; init; }

    public long Size { get; init; }

    /// <summary>The commit the library was at when it was listed.</summary>
    public string HeadCommitId { get; init; } = string.Empty;

    /// <summary>
    /// True when the server lets this account open the library on its website only, because a folder in it is hidden from
    /// the account or may only be looked at there. The list of libraries does not say so; it takes a question about each.
    /// </summary>
    public bool IsWebsiteOnly { get; init; }

    /// <summary>
    /// False for libraries this app cannot open: encrypted ones, the oldest storage format, and those that the server
    /// keeps to its website.
    /// </summary>
    public bool IsSupported => !Encrypted && FormatVersion >= 1 && !IsWebsiteOnly;
}

/// <summary>A department the account belongs to. Seafile calls any other shared group simply a group.</summary>
public sealed record Department(int Id, string Name);

/// <summary>The signed-in person, as the server knows them.</summary>
/// <param name="Id">The server's own name for the account, which may not be an address that receives mail.</param>
/// <param name="Name">The display name.</param>
/// <param name="ContactEmail">The address the person knows the account by. Empty when the server has none.</param>
public sealed record Account(string Id, string Name, string ContactEmail);

/// <summary>What a server says about itself before anyone signs in.</summary>
public sealed record ServerInfo(string Version, bool IsProfessional);

/// <summary>This computer, as it is shown in the account's list of linked devices on the server.</summary>
/// <param name="Id">40 hexadecimal digits, made up once per installation and kept.</param>
/// <param name="Name">The name people recognise the computer by.</param>
/// <param name="AppVersion">This app's version, as three numbers such as "1.0.0". The server refuses any other form.</param>
public sealed record Device(string Id, string Name, string AppVersion);

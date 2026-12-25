namespace DrivesForSeafile.Services;

/// <summary>An account as it is kept between runs. Saved encrypted, so members may be added but never renamed.</summary>
public sealed class SavedAccount
{
    /// <summary>Made up when the account is added, and in the ID of every drive Windows has on record for it.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The server's address.</summary>
    public string Server { get; set; } = string.Empty;

    /// <summary>What the person signed in with.</summary>
    public string User { get; set; } = string.Empty;

    /// <summary>The server's own name for the account, which changes are listed under in a library's history.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>The name on the server.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Stands for the sign-in. The password itself is never kept.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// Tells this account's drives from those of the others in Explorer, as in "Seafile (work)". Null for the first
    /// account.
    /// </summary>
    public string? DriveSuffix { get; set; }

    /// <summary>The drives the person turned on or off. A drive that is missing here has its default.</summary>
    public Dictionary<string, bool> DriveChoices { get; set; } = [];
}

/// <summary>Everything in the protected file.</summary>
public sealed class SavedAccounts
{
    /// <summary>40 hexadecimal digits that tell a server this is the same computer as before.</summary>
    public string DeviceId { get; set; } = string.Empty;

    public List<SavedAccount> Accounts { get; set; } = [];

    /// <summary>
    /// The folder in which the drives' folder is made. Null for the person's own folder. It is here because resetting the
    /// settings must not move the drives.
    /// </summary>
    public string? DrivesPlace { get; set; }
}

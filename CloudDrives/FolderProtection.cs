using System.Security.AccessControl;
using System.Security.Principal;

namespace CloudDrives;

/// <summary>
/// Decides what may be made in a folder, with a rule on the folder that refuses the signed-in person. Placeholders
/// still appear and download, because Windows makes those itself.
/// </summary>
/// <remarks>
/// Deleting is never refused here. The rule stays on the folder when the app is uninstalled, and Windows could then
/// not clean up the placeholders. While the app runs, <see cref="DriveConnection"/> refuses deletions instead.
/// </remarks>
internal static class FolderProtection
{
    private const FileSystemRights NewItems = FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories;

    private const FileSystemRights Changes = NewItems | FileSystemRights.WriteExtendedAttributes;

    /// <summary>Refuses new files directly in this folder, but not inside the folders it has.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="foldersToo">Whether to refuse new folders in it as well.</param>
    public static void RefuseNewItems(string folder, bool foldersToo) =>
        Apply(folder, foldersToo ? NewItems : FileSystemRights.CreateFiles, InheritanceFlags.None);

    /// <summary>
    /// Refuses anything new, and changes to any file, in this folder and everything below it.
    /// </summary>
    public static void RefuseChanges(string folder) => Apply(folder, Changes, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);

    /// <summary>
    /// Allows changes in this folder and everything below it, although a folder around it refuses them. A folder's own rule
    /// counts for more with Windows than one it has from the folders around it.
    /// </summary>
    public static void AllowChanges(string folder) =>
        Apply(folder, Changes, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, AccessControlType.Allow);

    /// <summary>Whether <see cref="RefuseNewItems"/> was last used on a folder, for files and folders.</summary>
    public static bool RefusesNewItems(string folder) =>
        OwnRules(new DirectoryInfo(folder).GetAccessControl()).Any(rule =>
            rule.AccessControlType == AccessControlType.Deny
            && rule.InheritanceFlags == InheritanceFlags.None
            && (rule.FileSystemRights & ~FileSystemRights.Synchronize) == NewItems);

    /// <summary>Whether <see cref="RefuseChanges"/> was last used on a folder.</summary>
    public static bool RefusesChanges(string folder) =>
        OwnRules(new DirectoryInfo(folder).GetAccessControl()).Any(rule =>
            rule.AccessControlType == AccessControlType.Deny && (rule.FileSystemRights & ~FileSystemRights.Synchronize) == Changes);

    /// <summary>
    /// Whether nothing may be made in a folder, by a rule on it or on a folder around it. A rule that allows it again, nearer to
    /// the folder, counts for more.
    /// </summary>
    public static bool RefusesNewIn(string folder)
    {
        SecurityIdentifier user = CurrentUser();

        // Windows gives them in the order in which it applies them.
        return new DirectoryInfo(folder).GetAccessControl()
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>()
            .FirstOrDefault(rule => rule.IdentityReference.Equals(user) && (rule.FileSystemRights & FileSystemRights.CreateDirectories) != 0)
            ?.AccessControlType == AccessControlType.Deny;
    }

    /// <summary>Takes this app's rule off a folder.</summary>
    public static void Clear(string folder)
    {
        DirectoryInfo directory = new(folder);
        DirectorySecurity security = directory.GetAccessControl();
        FileSystemAccessRule[] own = [.. OwnRules(security)];

        if (own.Length == 0)
        {
            return;
        }

        foreach (FileSystemAccessRule rule in own)
        {
            security.RemoveAccessRuleSpecific(rule);
        }

        directory.SetAccessControl(security);
    }

    /// <summary>
    /// Puts one rule in place of any this app set before. Leaves a folder that already has it alone, because Windows
    /// goes through everything below the folder to change it.
    /// </summary>
    private static void Apply(string folder, FileSystemRights rights, InheritanceFlags inheritance, AccessControlType type = AccessControlType.Deny)
    {
        DirectoryInfo directory = new(folder);
        DirectorySecurity security = directory.GetAccessControl();
        FileSystemAccessRule[] own = [.. OwnRules(security)];

        if (own.Length == 1
            && (own[0].FileSystemRights & ~FileSystemRights.Synchronize) == rights
            && own[0].InheritanceFlags == inheritance
            && own[0].AccessControlType == type)
        {
            return;
        }

        foreach (FileSystemAccessRule rule in own)
        {
            security.RemoveAccessRuleSpecific(rule);
        }

        security.AddAccessRule(new FileSystemAccessRule(CurrentUser(), rights, inheritance, PropagationFlags.None, type));
        directory.SetAccessControl(security);
    }

    /// <summary>
    /// The rules this app set on the folder itself. Nobody else refuses the signed-in person anything there, and what they
    /// are allowed otherwise comes from the folders around it, or is more than this.
    /// </summary>
    private static IEnumerable<FileSystemAccessRule> OwnRules(DirectorySecurity security)
    {
        SecurityIdentifier user = CurrentUser();
        return security
            .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>()
            .Where(rule => rule.IdentityReference.Equals(user)
                && (rule.AccessControlType == AccessControlType.Deny || (rule.FileSystemRights & ~FileSystemRights.Synchronize) == Changes));
    }

    private static SecurityIdentifier CurrentUser()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new InvalidOperationException("The signed-in account has no identifier.");
    }
}

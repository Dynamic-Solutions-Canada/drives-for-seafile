using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using NLog;
using Windows.Storage;
using Windows.Storage.Provider;
using Windows.Win32;
using Windows.Win32.Storage.CloudFilters;

namespace CloudDrives;

/// <summary>A drive as it is registered with Windows.</summary>
/// <param name="Id">Identifies it for good. See <see cref="SyncRoots.IdFor"/>.</param>
/// <param name="Folder">The folder its files are in.</param>
/// <param name="Label">The name in Explorer's sidebar.</param>
internal sealed record RegisteredRoot(string Id, string Folder, string Label);

/// <summary>
/// Registers folders with Windows as cloud drives, which gives each an entry of its own in Explorer's sidebar.
/// </summary>
/// <remarks>
/// Unregistering a drive makes Windows delete everything in it that was not downloaded. Registering it again under the
/// same ID changes its label or icon and touches nothing else.
/// </remarks>
internal static class SyncRoots
{
    /// <summary>The start of every ID this app registers. Never change it: installed copies would lose their drives.</summary>
    private const string Provider = "DrivesForSeafile";

    private const int Attempts = 5;

    private static readonly Guid ProviderId = new("5B0E0B1C-6B53-4E0C-9E3B-8A6C1C2E7F45");

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1.5);

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <summary>
    /// Makes a drive's ID. Windows requires the middle part to be the signed-in person's own identifier.
    /// </summary>
    /// <param name="accountId">The account the drive belongs to.</param>
    /// <param name="driveKey">The drive.</param>
    public static string IdFor(string accountId, string driveKey)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return $"{Provider}!{identity.User}!{accountId}.{driveKey}";
    }

    /// <summary>Lists the drives this app registered.</summary>
    public static IReadOnlyList<RegisteredRoot> GetAll()
    {
        List<RegisteredRoot> roots = [];

        foreach (StorageProviderSyncRootInfo root in StorageProviderSyncRootManager.GetCurrentSyncRoots())
        {
            if (root.Id.StartsWith(Provider + "!", StringComparison.Ordinal))
            {
                roots.Add(new RegisteredRoot(root.Id, root.Path?.Path ?? string.Empty, root.DisplayNameResource));
            }
        }

        return roots;
    }

    /// <summary>Finds a drive that Windows has and whose folder is there. Null for any other.</summary>
    /// <param name="id">Its <see cref="IdFor"/>.</param>
    public static RegisteredRoot? Find(string id) => GetAll().FirstOrDefault(root => root.Id == id && root.Folder.Length > 0);

    /// <summary>
    /// Whether a folder is in a drive as far as Windows is concerned. It stops being so when anything unregisters the drive,
    /// and everything that was not downloaded disappears with that.
    /// </summary>
    public static unsafe bool IsInDrive(string folder)
    {
        CF_SYNC_ROOT_BASIC_INFO info;
        uint length;

        fixed (char* path = folder)
        {
            return PInvoke.CfGetSyncRootInfoByPath(path, CF_SYNC_ROOT_INFO_CLASS.CF_SYNC_ROOT_INFO_BASIC, &info, (uint)sizeof(CF_SYNC_ROOT_BASIC_INFO), &length).Succeeded;
        }
    }

    /// <summary>Registers a drive, or changes the label of one that is registered.</summary>
    /// <param name="root">The drive.</param>
    /// <param name="icon">Its icon, as "file,index".</param>
    /// <param name="cancellation">Stops trying again.</param>
    public static async Task RegisterAsync(RegisteredRoot root, string icon, CancellationToken cancellation)
    {
        StorageProviderSyncRootInfo info = new()
        {
            Id = root.Id,
            Path = await StorageFolder.GetFolderFromPathAsync(root.Folder),
            DisplayNameResource = root.Label,
            IconResource = icon,
            Version = "1.0",
            ProviderId = ProviderId,
            // A program that opens a file waits until all of it is here. With "Progressive" it would get each part as soon as that
            // arrives, but Windows then says now and then that the file ends where the next part is still on its way. A program
            // that believes this and saves the file cuts it short. The cost: a video starts once it is downloaded.
            HydrationPolicy = StorageProviderHydrationPolicy.Full,
            // Windows may free up space from files that have not been used for a while.
            HydrationPolicyModifier = StorageProviderHydrationPolicyModifier.AutoDehydrationAllowed,
            // A folder's contents are asked for when it is first opened, so a large library appears at once.
            PopulationPolicy = StorageProviderPopulationPolicy.Full,
            // Folders are left out: every change in one would show it as waiting, although nothing about it is.
            InSyncPolicy = StorageProviderInSyncPolicy.FileLastWriteTime,
            HardlinkPolicy = StorageProviderHardlinkPolicy.None,
            // With this off, each drive gets a sidebar entry of its own.
            ShowSiblingsAsGroup = false,
        };

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                StorageProviderSyncRootManager.Register(info);
                Logger.Info("Registered a drive, attempt {0}", attempt);
                return;
            }
            catch (COMException e) when (attempt < Attempts)
            {
                // Explorer refuses now and then with "not found" for no reason it gives. Trying again works.
                Logger.Info("Registering a drive failed with 0x{0:X8}, attempt {1}", e.HResult, attempt);
                await Task.Delay(RetryDelay, cancellation).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The address that opens a drive in Explorer as the sidebar does: under its own name, and marked in the sidebar.
    /// Opening its folder works too, but shows the folders around it instead.
    /// </summary>
    /// <returns>The address, or null when Windows has none for the drive.</returns>
    public static string? AddressOf(string id)
    {
        using RegistryKey? root = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager\{id}");
        return root?.GetValue("NamespaceCLSID") is string { Length: > 0 } entry ? $"shell:::{entry}" : null;
    }

    /// <summary>Removes a drive from Windows. Everything in it that was not downloaded disappears.</summary>
    public static void Unregister(string id)
    {
        StorageProviderSyncRootManager.Unregister(id);
        Logger.Info("Unregistered a drive");
    }
}

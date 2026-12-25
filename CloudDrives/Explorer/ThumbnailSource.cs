using System.Collections.Concurrent;
using NLog;
using SeafileSync.Http;
using SeafileSync.Web;

namespace CloudDrives.Explorer;

/// <summary>
/// Gets pictures of files that are not on this computer from the server, so that Explorer can show them without
/// downloading the files.
/// </summary>
/// <param name="accounts">The accounts whose drives are shown, each with what asks its server. Asked from any thread.</param>
public sealed class ThumbnailSource(Func<IEnumerable<(AccountDrives Drives, ItemClient Server)>> accounts)
{
    /// <summary>How many pictures to ask for side by side. The server makes each on request, which is work for it.</summary>
    private const int SideBySide = 4;

    /// <summary>
    /// The two sizes to ask for, in pixels: large icons, and the preview pane. The server keeps every size it was asked for,
    /// so asking for each size Explorer comes up with would fill it.
    /// </summary>
    private const int UsualSize = 256;
    private const int LargeSize = 1024;

    /// <summary>How long Explorer may wait for one picture. It shows the file's icon meanwhile.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>How many files without a picture to remember, before starting over.</summary>
    private const int MostRemembered = 10_000;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private readonly SemaphoreSlim _slots = new(SideBySide, SideBySide);

    /// <summary>Contents the server has no picture of, so that it is not asked each time their folder opens.</summary>
    private readonly ConcurrentDictionary<string, bool> _without = [];

    /// <summary>Finds a picture. Never fails.</summary>
    /// <param name="fullPath">The file.</param>
    /// <param name="size">How large it is to be shown, in pixels.</param>
    /// <returns>An image file, or null when there is none now.</returns>
    internal byte[]? Find(string fullPath, int size)
    {
        try
        {
            return FindAsync(fullPath, size).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is SeafileException or OperationCanceledException or ObjectDisposedException || PlaceholderFolder.IsExpected(e))
        {
            Logger.Info("A file's picture could not be had: {0}", e.Message);
            return null;
        }
    }

    private async Task<byte[]?> FindAsync(string fullPath, int size)
    {
        if (!Pictures.MayHaveOne(fullPath))
        {
            return null;
        }

        foreach ((AccountDrives drives, ItemClient server) in accounts())
        {
            // What was edited here looks different on the server.
            if (drives.FindItem(fullPath) is not { IsFolder: false, IsOnServer: true, UnchangedContents: { } contents } item)
            {
                continue;
            }

            if (drives.Status is DrivesStatus.Offline or DrivesStatus.SignedOut || _without.ContainsKey(contents))
            {
                return null;
            }

            using CancellationTokenSource stop = new(Patience);
            await _slots.WaitAsync(stop.Token).ConfigureAwait(false);

            try
            {
                byte[]? picture = await server
                    .GetThumbnailAsync(item.LibraryId, item.Path, size <= UsualSize ? UsualSize : LargeSize, stop.Token)
                    .ConfigureAwait(false);

                if (picture is null)
                {
                    Remember(contents);
                }

                return picture;
            }
            finally
            {
                _slots.Release();
            }
        }

        return null;
    }

    private void Remember(string contents)
    {
        if (_without.Count >= MostRemembered)
        {
            _without.Clear();
        }

        _without.TryAdd(contents, true);
    }
}

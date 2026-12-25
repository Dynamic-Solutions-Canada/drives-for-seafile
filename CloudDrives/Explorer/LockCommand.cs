using NLog;
using SeafileSync.Http;
using SeafileSync.Sync;

namespace CloudDrives.Explorer;

/// <summary>The command that locks files for everyone else, or ends that. Which of the two it is depends on the files.</summary>
public static class LockCommand
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    /// <param name="classId">What the app's package manifest calls the command.</param>
    /// <param name="accounts">The accounts whose drives are shown. Asked from any thread.</param>
    /// <param name="textFor">The command's text for each thing that can be done.</param>
    /// <param name="failed">Told, on any thread, when the server refused or could not be reached, and whether it was to lock.</param>
    public static MenuCommand Create(
        Guid classId,
        Func<IEnumerable<AccountDrives>> accounts,
        Func<LockOffer, string> textFor,
        Action<SeafileException, bool> failed)
    {
        return new MenuCommand(
            classId,
            paths => Find(paths) is { Offer: not LockOffer.None } found ? new MenuEntry(textFor(found.Offer), found.Offer != LockOffer.Wait) : null,
            paths => _ = Task.Run(() => SetAsync(paths)));

        (AccountDrives? Drives, LockOffer Offer) Find(IReadOnlyList<string> paths) => accounts()
            .Select(drives => ((AccountDrives?)drives, drives.FindLockOffer(paths)))
            .FirstOrDefault(found => found.Item2 != LockOffer.None);

        async Task SetAsync(IReadOnlyList<string> paths)
        {
            // Looked up again, because the menu may have been open for a while.
            (AccountDrives? drives, LockOffer offer) = Find(paths);

            if (drives is null || offer is not (LockOffer.Lock or LockOffer.Unlock))
            {
                return;
            }

            try
            {
                await drives.SetLocksAsync(paths, offer == LockOffer.Lock).ConfigureAwait(false);
            }
            catch (SeafileException e)
            {
                Logger.Info("A lock could not be changed: {0} {1}", e.Error, e.Message);
                failed(e, offer == LockOffer.Lock);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
                // The app is closing.
            }
        }
    }
}

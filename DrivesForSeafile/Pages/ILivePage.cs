namespace DrivesForSeafile.Pages;

/// <summary>A page that changes with the accounts while it is shown.</summary>
internal interface ILivePage
{
    /// <summary>
    /// Stops following the accounts, once the page is no longer shown. The window calls it as it closes, because Windows does
    /// not reliably tell the page then. May be called more than once.
    /// </summary>
    void Detach();
}

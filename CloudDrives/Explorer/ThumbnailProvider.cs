using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using NLog;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace CloudDrives.Explorer;

/// <summary>Answers Explorer's question for one file's picture. Explorer makes one of these for each.</summary>
/// <param name="find">Finds the picture of a file, as an image file, for a size in pixels. Null when there is none.</param>
[GeneratedComClass]
internal sealed unsafe partial class ThumbnailProvider(Func<string, int, byte[]?> find) : IInitializeWithItem, IThumbnailProvider
{
    /// <summary>The largest picture to make, in pixels.</summary>
    private const int LargestSize = 1024;

    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    private string? _path;

    public int Initialize(nint item, uint mode)
    {
        try
        {
            ((IShellItem*)item)->GetDisplayName(SIGDN.SIGDN_FILESYSPATH, out PWSTR path);
            _path = path.ToString();
            Marshal.FreeCoTaskMem((nint)path.Value);
            return HRESULT.S_OK;
        }
        catch (Exception e)
        {
            // An exception must not reach Windows.
            Logger.Warn(e, "Explorer asked for a picture of something that is no file");
            return HRESULT.E_FAIL;
        }
    }

    public int GetThumbnail(uint size, out nint bitmap, out uint alpha)
    {
        (bitmap, alpha) = (0, 0);

        try
        {
            int side = (int)Math.Clamp(size, 1, LargestSize);

            if (_path is null || find(_path, side) is not { } picture)
            {
                return HRESULT.E_FAIL;
            }

            // Explorer frees it.
            bitmap = ThumbnailBitmap.Make(picture, side);
            alpha = ThumbnailBitmap.HasAlpha;
            return HRESULT.S_OK;
        }
        catch (Exception e)
        {
            Logger.Info("A file's picture could not be shown: {0}", e.Message);
            return HRESULT.E_FAIL;
        }
    }
}

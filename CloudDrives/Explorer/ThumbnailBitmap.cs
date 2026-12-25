using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace CloudDrives.Explorer;

/// <summary>Turns an image file into the kind of bitmap that Explorer takes.</summary>
internal static class ThumbnailBitmap
{
    /// <summary>Windows' WTSAT_ARGB: the bitmap has transparency, already multiplied into its colours.</summary>
    public const uint HasAlpha = 2;

    private const int BytesPerPixel = 4;

    /// <param name="image">The file. Windows recognises its format.</param>
    /// <param name="side">How long the longer side may be at most, in pixels.</param>
    /// <returns>A bitmap handle that belongs to the caller.</returns>
    public static unsafe nint Make(byte[] image, int side)
    {
        (byte[] pixels, int width, int height) = DecodeAsync(image, side).GetAwaiter().GetResult();
        BITMAPINFO format = new()
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = width,
                // Negative, so that the first line is the top one.
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 8 * BytesPerPixel,
            },
        };

        void* bits;
        HBITMAP bitmap = PInvoke.CreateDIBSection(default, &format, DIB_USAGE.DIB_RGB_COLORS, &bits, default, 0);

        if (bitmap.IsNull)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        Marshal.Copy(pixels, 0, (nint)bits, width * height * BytesPerPixel);
        return (nint)bitmap.Value;
    }

    private static async Task<(byte[] Pixels, int Width, int Height)> DecodeAsync(byte[] image, int side)
    {
        using InMemoryRandomAccessStream stream = new();
        await stream.WriteAsync(image.AsBuffer()).AsTask().ConfigureAwait(false);
        stream.Seek(0);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask().ConfigureAwait(false);
        double scale = Math.Min(1, (double)side / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        uint width = Math.Max(1, (uint)(decoder.PixelWidth * scale));
        uint height = Math.Max(1, (uint)(decoder.PixelHeight * scale));

        // The server has turned photos upright already, so what they say about that is not followed again.
        PixelDataProvider pixels = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            new BitmapTransform { ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Fant },
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.ColorManageToSRgb).AsTask().ConfigureAwait(false);
        return (pixels.DetachPixelData(), (int)width, (int)height);
    }
}

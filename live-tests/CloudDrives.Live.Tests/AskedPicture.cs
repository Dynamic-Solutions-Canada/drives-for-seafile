using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace CloudDrives.Tests;

/// <summary>Asks Windows for the picture of a file the way Explorer's windows do, from another program.</summary>
internal static partial class AskedPicture
{
    /// <summary>Windows' SIIGBF_THUMBNAILONLY: fail instead of giving the icon of the file's kind.</summary>
    private const int OnlyPictures = 0x8;

    private static readonly StrategyBasedComWrappers Wrappers = new();

    /// <summary>The colour in the middle of a file's picture, as "red", "blue" or what else it is, and its size.</summary>
    /// <param name="path">The file.</param>
    /// <param name="size">How large the picture may be, in pixels.</param>
    /// <returns>"none" when Windows has no picture.</returns>
    public static string Of(string path, int size = 256)
    {
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, 0, typeof(IShellItemImageFactory).GUID, out nint item));

        try
        {
            IShellItemImageFactory factory = (IShellItemImageFactory)Wrappers.GetOrCreateObjectForComInstance(item, CreateObjectFlags.UniqueInstance);

            if (factory.GetImage(new Size(size, size), OnlyPictures, out nint bitmap) < 0)
            {
                return "none";
            }

            try
            {
                return Describe(bitmap);
            }
            finally
            {
                DeleteObject(bitmap);
            }
        }
        finally
        {
            Marshal.Release(item);
        }
    }

    private static string Describe(nint bitmap)
    {
        GetObject(bitmap, Marshal.SizeOf<Bitmap>(), out Bitmap about);
        nint screen = CreateCompatibleDC(0);
        nint before = SelectObject(screen, bitmap);
        uint colour = GetPixel(screen, about.Width / 2, about.Height / 2);
        SelectObject(screen, before);
        DeleteDC(screen);
        (uint red, uint green, uint blue) = (colour & 0xFF, (colour >> 8) & 0xFF, (colour >> 16) & 0xFF);
        string name = (red > 150, green > 150, blue > 150) switch
        {
            (true, false, false) => "red",
            (false, false, true) => "blue",
            _ => $"{red},{green},{blue}",
        };
        return $"{name} {about.Width}x{about.Height}";
    }

    [GeneratedComInterface]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    internal partial interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(Size size, int flags, out nint bitmap);
    }

    internal readonly record struct Size(int Width, int Height);

    [StructLayout(LayoutKind.Sequential)]
    private struct Bitmap
    {
        public int Type;
        public int Width;
        public int Height;
        public int LineBytes;
        public short Planes;
        public short BitsPerPixel;
        public nint Bits;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint context, in Guid interfaceId, out nint item);

    [LibraryImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static partial int GetObject(nint handle, int size, out Bitmap about);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint like);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint context, nint handle);

    [LibraryImport("gdi32.dll")]
    private static partial uint GetPixel(nint context, int x, int y);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteDC(nint context);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(nint handle);
}

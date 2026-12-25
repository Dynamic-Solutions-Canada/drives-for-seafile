namespace SeafileSync.Tests;

/// <summary>Makes image files for tests without needing anything that draws.</summary>
public static class TestPicture
{
    /// <summary>A bitmap file of one colour.</summary>
    /// <param name="width">Its width in pixels.</param>
    /// <param name="height">Its height in pixels.</param>
    /// <param name="colour">Red, green and blue.</param>
    public static byte[] Make(int width, int height, (byte Red, byte Green, byte Blue) colour)
    {
        const int headers = 54;
        int line = ((width * 3) + 3) / 4 * 4;
        using MemoryStream file = new();
        using BinaryWriter writer = new(file);
        writer.Write("BM"u8);
        writer.Write(headers + (line * height));
        writer.Write(0);
        writer.Write(headers);
        writer.Write(40);
        writer.Write(width);
        writer.Write(height);
        writer.Write((short)1);
        writer.Write((short)24);
        writer.Write(new byte[24]);

        for (int y = 0; y < height; y++)
        {
            byte[] pixels = new byte[line];

            for (int x = 0; x < width; x++)
            {
                (pixels[x * 3], pixels[(x * 3) + 1], pixels[(x * 3) + 2]) = (colour.Blue, colour.Green, colour.Red);
            }

            writer.Write(pixels);
        }

        writer.Flush();
        return file.ToArray();
    }
}

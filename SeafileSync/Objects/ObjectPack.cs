using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SeafileSync.Http;

namespace SeafileSync.Objects;

/// <summary>
/// Reads and writes the bundle that folder and file objects travel in. Each object is its 40-digit ID, its compressed
/// length as a big-endian 32-bit number, and its zlib-compressed contents.
/// </summary>
internal static class ObjectPack
{
    private const int HeaderLength = ObjectId.Length + sizeof(uint);

    /// <summary>
    /// The largest single folder or file object accepted, unpacked. A folder this size would hold over a million
    /// files; anything larger is taken for a damaged or hostile answer rather than unpacked into memory.
    /// </summary>
    private const int LargestObject = 256 * 1024 * 1024;

    /// <summary>Unpacks every object, checking each against its own ID.</summary>
    /// <exception cref="SeafileException">The bundle is cut short or an object does not match its ID.</exception>
    public static Dictionary<string, byte[]> Read(ReadOnlyMemory<byte> pack)
    {
        Dictionary<string, byte[]> objects = [];
        ReadOnlyMemory<byte> rest = pack;

        while (!rest.IsEmpty)
        {
            if (rest.Length < HeaderLength)
            {
                throw Damaged("The server's answer was cut short.");
            }

            string id = Encoding.ASCII.GetString(rest.Span[..ObjectId.Length]);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(rest.Span[ObjectId.Length..]);

            if (length > rest.Length - HeaderLength)
            {
                throw Damaged("The server's answer was cut short.");
            }

            byte[] contents = Unpack(rest.Slice(HeaderLength, (int)length));

            if (ObjectId.For(contents) != id)
            {
                throw Damaged("A folder or file record does not match its checksum.");
            }

            objects[id] = contents;
            rest = rest[(HeaderLength + (int)length)..];
        }

        return objects;
    }

    /// <summary>Adds one object to a bundle.</summary>
    public static void Append(Stream pack, string id, byte[] contents)
    {
        using MemoryStream compressed = new();

        using (ZLibStream zlib = new(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(contents);
        }

        byte[] length = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)compressed.Length);
        pack.Write(Encoding.ASCII.GetBytes(id));
        pack.Write(length);
        compressed.WriteTo(pack);
    }

    private static byte[] Unpack(ReadOnlyMemory<byte> compressed)
    {
        using MemoryStream source = new(compressed.ToArray(), writable: false);
        using ZLibStream zlib = new(source, CompressionMode.Decompress);
        using MemoryStream unpacked = new();
        byte[] buffer = new byte[64 * 1024];

        try
        {
            int read;

            while ((read = zlib.Read(buffer)) > 0)
            {
                unpacked.Write(buffer, 0, read);

                if (unpacked.Length > LargestObject)
                {
                    throw Damaged("A folder record is too large to be real.");
                }
            }
        }
        catch (InvalidDataException e)
        {
            throw new SeafileException(SeafileError.UnexpectedAnswer, "A folder or file record could not be unpacked.", e);
        }

        return unpacked.ToArray();
    }

    private static SeafileException Damaged(string message) => new(SeafileError.UnexpectedAnswer, message);
}

using System.Buffers.Binary;
using System.Text;

namespace SeafileSync.Local;

/// <summary>
/// Tells shortcuts to programs from those to documents, folders and websites, by reading the shortcut itself. Its format is
/// described in Microsoft's [MS-SHLLINK].
/// </summary>
public static class ProgramShortcut
{
    /// <summary>A longer shortcut than this, in bytes, is none that Windows made.</summary>
    public const int LongestFile = 1024 * 1024;

    private const string LinkExtension = ".lnk";
    private const string AddressExtension = ".url";

    /// <summary>What programs that are installed from a website put on the desktop. It leads to nothing else.</summary>
    private const string OnlineProgramExtension = ".appref-ms";

    /// <summary>What a shortcut to a program leads to.</summary>
    private static readonly string[] ProgramExtensions = [".exe", ".com", ".bat", ".cmd", ".msi", ".msc", ".cpl", ".scr", ".pif"];

    /// <summary>What addresses of websites and files begin with. Any other belongs to a program, as "steam:" does.</summary>
    private static readonly string[] AddressSchemes = ["http", "https", "ftp", "file", "mailto"];

    /// <summary>Whether a file can be one at all, which its name says.</summary>
    public static bool CanBe(string name) => HasExtension(name, LinkExtension) || HasExtension(name, AddressExtension) || HasExtension(name, OnlineProgramExtension);

    /// <summary>
    /// Whether a shortcut leads to a program, or to a part of this computer such as a printer. Anything that cannot be
    /// understood is not taken for one, so that no file stays behind unnoticed.
    /// </summary>
    /// <param name="name">The file's name.</param>
    /// <param name="contents">What it holds.</param>
    public static bool Is(string name, ReadOnlySpan<byte> contents)
    {
        if (HasExtension(name, OnlineProgramExtension))
        {
            return true;
        }

        if (HasExtension(name, AddressExtension))
        {
            return LeadsToProgramAddress(contents);
        }

        try
        {
            return HasExtension(name, LinkExtension) && LinkReader.LeadsToProgram(contents);
        }
        catch (ArgumentOutOfRangeException)
        {
            // Cut short, or no shortcut at all.
            return false;
        }
    }

    private static bool HasExtension(string name, string extension) => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private static bool IsProgram(string path) => ProgramExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static bool LeadsToProgramAddress(ReadOnlySpan<byte> contents)
    {
        const string key = "URL=";

        // The scheme and the key are plain letters in every encoding that Windows writes such a file in.
        string? address = Encoding.Latin1.GetString(contents)
            .Split('\n')
            .Select(line => line.Trim())
            .FirstOrDefault(line => line.StartsWith(key, StringComparison.OrdinalIgnoreCase))?[key.Length..];
        int end = address?.IndexOf(':', StringComparison.Ordinal) ?? -1;

        // One letter is a disk, as in "C:\Letters".
        return end > 1 && !AddressSchemes.Contains(address![..end], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Reads as much of a ".lnk" file as it takes to know where it leads.</summary>
    /// <param name="file">The whole file. Reading past its end throws <see cref="ArgumentOutOfRangeException"/>.</param>
    private ref struct LinkReader(ReadOnlySpan<byte> file)
    {
        private const int HeaderLength = 0x4C;

        /// <summary>The ID that follows the header's length in every shortcut.</summary>
        private static readonly Guid LinkId = new("00021401-0000-0000-C000-000000000046");

        private readonly ReadOnlySpan<byte> _file = file;

        /// <summary>How far it was read. The parts have no fixed places, so each has to be passed over to find the next.</summary>
        private int _at = HeaderLength;

        /// <summary>Which parts the file has, in the order in which they come, and what else its header says.</summary>
        [Flags]
        private enum Has : uint
        {
            ItemList = 0x1,
            Place = 0x2,
            Name = 0x4,
            RelativePath = 0x8,
            StartFolder = 0x10,
            Arguments = 0x20,
            Icon = 0x40,
            WideText = 0x80,

            /// <summary>It leads to a program by the installer's name for it, which is no path.</summary>
            InstalledProgram = 0x1000,
        }

        public static bool LeadsToProgram(ReadOnlySpan<byte> file) => new LinkReader(file).LeadsToProgram();

        private bool LeadsToProgram()
        {
            if (NumberAt(0) != HeaderLength || new Guid(_file.Slice(4, 16)) != LinkId)
            {
                return false;
            }

            Has has = (Has)NumberAt(0x14);
            FileAttributes target = (FileAttributes)NumberAt(0x18);

            if (has.HasFlag(Has.InstalledProgram))
            {
                return true;
            }

            if (target.HasFlag(FileAttributes.Directory))
            {
                return false;
            }

            // Without any path it leads to something that is no file: an app from the Store, a printer, the Control Panel.
            return FindPath(has) is { Length: > 0 } path ? IsProgram(path) : has.HasFlag(Has.ItemList);
        }

        /// <summary>Finds the path it leads to, or only the last part of it. Null when there is none.</summary>
        private string? FindPath(Has has)
        {
            if (has.HasFlag(Has.ItemList))
            {
                _at += 2 + ShortAt(_at);
            }

            string place = has.HasFlag(Has.Place) ? ReadPlace() : string.Empty;

            if (place.Length > 0)
            {
                return place;
            }

            string? relative = null;

            foreach (Has part in new[] { Has.Name, Has.RelativePath, Has.StartFolder, Has.Arguments, Has.Icon })
            {
                string? text = has.HasFlag(part) ? ReadText(has.HasFlag(Has.WideText)) : null;
                relative = part == Has.RelativePath ? text : relative;
            }

            return relative ?? ReadPathWithVariables();
        }

        /// <summary>
        /// Reads where on a disk or in a network it leads. A path can be in two parts, and then the end of it, which has the
        /// extension, is in the second.
        /// </summary>
        private string ReadPlace()
        {
            int start = _at;
            int first = NumberAt(start + 0x10);
            int second = NumberAt(start + 0x18);
            _at += NumberAt(start);
            string end = second == 0 ? string.Empty : PlainText(start + second, _at);
            return end.Length > 0 || first == 0 ? end : PlainText(start + first, _at);
        }

        private string ReadText(bool isWide)
        {
            int length = ShortAt(_at) * (isWide ? 2 : 1);
            ReadOnlySpan<byte> text = _file.Slice(_at + 2, length);
            _at += 2 + length;
            return isWide ? Encoding.Unicode.GetString(text) : Encoding.Latin1.GetString(text);
        }

        /// <summary>Looks in the blocks at the end for a path such as "%windir%\explorer.exe". Null when there is none.</summary>
        private string? ReadPathWithVariables()
        {
            const uint pathWithVariables = 0xA0000001;
            const int smallestBlock = 8;
            const int plainLength = 260;

            while (_at + smallestBlock <= _file.Length && NumberAt(_at) is >= smallestBlock and int length)
            {
                if ((uint)NumberAt(_at + 4) == pathWithVariables)
                {
                    return PlainText(_at + smallestBlock, _at + smallestBlock + plainLength);
                }

                _at += length;
            }

            return null;
        }

        /// <summary>Reads text that ends with a zero. The extensions looked for are plain letters in every encoding.</summary>
        private readonly string PlainText(int start, int end)
        {
            ReadOnlySpan<byte> text = _file[start..end];
            int zero = text.IndexOf((byte)0);
            return Encoding.Latin1.GetString(zero < 0 ? text : text[..zero]);
        }

        private readonly int NumberAt(int at) => BinaryPrimitives.ReadInt32LittleEndian(_file.Slice(at, 4));

        private readonly int ShortAt(int at) => BinaryPrimitives.ReadUInt16LittleEndian(_file.Slice(at, 2));
    }
}

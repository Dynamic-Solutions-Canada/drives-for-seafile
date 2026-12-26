using System.Buffers;
using System.Text;

namespace SeafileSync.Local;

/// <summary>Why something on the server cannot appear in a folder on Windows.</summary>
public enum NameProblem
{
    None,

    /// <summary>It contains a character Windows does not allow, such as a colon or a question mark.</summary>
    ForbiddenCharacter,

    /// <summary>It is a name Windows keeps for devices, such as CON or COM1.</summary>
    ReservedName,

    /// <summary>It ends in a full stop or a space, which Windows drops without a word.</summary>
    TrailingDotOrSpace,

    /// <summary>It is longer than the 255 characters Windows allows.</summary>
    TooLong,

    /// <summary>Another item in the same folder has the same name apart from capital letters.</summary>
    DiffersOnlyInCase,
}

/// <summary>What Windows accepts as a name. Servers accept more, because they run on Linux.</summary>
public static class LocalNames
{
    private const int LongestName = 255;

    private static readonly SearchValues<char> ForbiddenCharacters = SearchValues.Create(
        [.. "<>:\"/\\|?*", .. Enumerable.Range(0, 32).Select(code => (char)code)]);

    /// <summary>
    /// Files that belong to one computer rather than to the person: Windows writes its own in every folder, so
    /// sharing them makes computers overwrite each other's and produces conflict copies.
    /// </summary>
    private static readonly HashSet<string> PerComputerFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini",
        "Thumbs.db",
        ".DS_Store",
    };

    /// <summary>
    /// The files with which AutoCAD, Access and InDesign tell others on a shared disk that a document is open. They say
    /// nothing true on another computer.
    /// </summary>
    private static readonly string[] OpenMarkExtensions = [".dwl", ".dwl2", ".laccdb", ".ldb", ".idlk"];

    /// <summary>
    /// What browsers call a file until all of it was downloaded, and AutoCAD what it saves by itself in between. Half a file
    /// is of no use on other computers, but nobody else may delete it either.
    /// </summary>
    private static readonly string[] UnfinishedExtensions = [".crdownload", ".opdownload", ".partial", ".part", ".sv$", ".ac$"];

    /// <summary>
    /// Files that a program goes on changing in many places for as long as it runs: mailboxes, databases, notebooks and the
    /// disks of virtual computers. A copy that is made meanwhile looks whole and can be damaged, because part of a change is
    /// in it and the rest is not.
    /// </summary>
    private static readonly HashSet<string> ChangedInPlaceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Outlook.
        ".pst", ".ost",

        // Access, SQLite, SQL Server, FileMaker, dBase and Firebird.
        ".mdb", ".accdb", ".mde", ".accde", ".db", ".db3", ".sqlite", ".sqlite3", ".s3db", ".sl3", ".mdf", ".ndf", ".ldf", ".fmp12", ".dbf", ".fdb", ".gdb",

        // QuickBooks, Quicken, Microsoft Money and Lightroom keep theirs under names of their own.
        ".qbw", ".tlg", ".qdf", ".mny", ".lrcat",

        // OneNote.
        ".one", ".onetoc2",

        // Virtual disks, and the disks of VeraCrypt.
        ".vhd", ".vhdx", ".avhdx", ".vmdk", ".vmem", ".vdi", ".qcow2", ".hc",
    };

    /// <summary>What SQLite puts after a database's whole name for the files it keeps beside it. Each fits only the others.</summary>
    private static readonly string[] DatabaseCompanions = ["-wal", "-shm", "-journal"];

    /// <summary>
    /// Whether a file is only sent once no program has it open. Any other is also sent while it is open, as soon as its
    /// contents have settled.
    /// </summary>
    public static bool IsSentOnceClosed(string name) =>
        ChangedInPlaceExtensions.Contains(Path.GetExtension(name)) || Array.Exists(DatabaseCompanions, end => name.EndsWith(end, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a file is by its name one that a program made for a moment. People can choose to have these sent.</summary>
    public static bool IsTemporary(string name) => Path.GetExtension(name).Equals(".tmp", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether opening such a file is enough for Windows or a mail program to give it a new date. A new date alone then
    /// says nothing.
    /// </summary>
    public static bool IsDatedByReading(string name) => Path.GetExtension(name).Equals(".eml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks a name on its own. <see cref="NameProblem.DiffersOnlyInCase"/> needs the whole folder.</summary>
    public static NameProblem Check(string name)
    {
        if (name.Length == 0 || name.AsSpan().ContainsAny(ForbiddenCharacters))
        {
            return NameProblem.ForbiddenCharacter;
        }

        if (name[^1] is '.' or ' ')
        {
            return NameProblem.TrailingDotOrSpace;
        }

        if (name.Length > LongestName)
        {
            return NameProblem.TooLong;
        }

        return IsReserved(name) ? NameProblem.ReservedName : NameProblem.None;
    }

    /// <summary>True for files that are left alone on both sides, without reporting it as a problem.</summary>
    public static bool IsPerComputerFile(string name) => PerComputerFiles.Contains(name);

    /// <summary>
    /// True for files that mean nothing by themselves: those of one computer, and the ones that programs keep beside an
    /// open document, such as Word's "~$Report.docx". They stay here, and go when their folder goes.
    /// </summary>
    public static bool IsLeftover(string name) =>
        IsPerComputerFile(name)
        || OwnerFiles.IsOwnerFile(name)
        || OpenMarkExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase)
        || (name.StartsWith('~') && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether a new file is one that belongs on the server. Left out are leftovers, files that are not finished, and names
    /// that Windows itself cannot open again but that Linux programs can make here.
    /// </summary>
    public static bool IsToBeSent(string name) =>
        !IsLeftover(name) && !UnfinishedExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) && IsUsable(name);

    /// <summary>Whether every computer can show something with this name.</summary>
    public static bool IsUsable(string name) => Check(name) == NameProblem.None && !HasBrokenCharacter(name);

    /// <summary>Windows accepts half of a two-part character, which cannot be written in the form servers use.</summary>
    private static bool HasBrokenCharacter(string name) => name.EnumerateRunes().Any(rune => rune == Rune.ReplacementChar) && !name.Contains('\uFFFD', StringComparison.Ordinal);

    /// <summary>
    /// Makes a library's name usable as a folder name, by putting an underscore where Windows allows no such
    /// character. Only for libraries, whose folder is found by ID; a file's name has to survive the way back.
    /// </summary>
    public static string ToFolderName(string libraryName)
    {
        string cleaned = string.Concat(libraryName.Select(c => ForbiddenCharacters.Contains(c) ? '_' : c)).TrimEnd('.', ' ');

        if (cleaned.Length > LongestName)
        {
            cleaned = cleaned[..LongestName].TrimEnd('.', ' ');
        }

        return cleaned.Length == 0 || IsReserved(cleaned) ? "_" + cleaned : cleaned;
    }

    /// <summary>
    /// Windows keeps these names whatever extension follows, and also accepts the superscript digits 1 to 3 in them.
    /// </summary>
    private static bool IsReserved(string name)
    {
        ReadOnlySpan<char> stem = name.AsSpan();
        int dot = stem.IndexOf('.');
        stem = (dot < 0 ? stem : stem[..dot]).TrimEnd(' ');

        if (stem.Length == 3)
        {
            return stem.Equals("CON", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase);
        }

        return stem.Length == 4
            && (stem[3] is >= '1' and <= '9' or '\u00B9' or '\u00B2' or '\u00B3')
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase));
    }
}

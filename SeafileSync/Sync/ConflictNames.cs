using System.Globalization;
using SeafileSync.Local;

namespace SeafileSync.Sync;

/// <summary>Names the second copy when the same file was changed in two places.</summary>
public static class ConflictNames
{
    private const int LongestName = 255;
    private const string Mark = " (SFConflict ";

    /// <summary>What looks like a longer ending than this is a full stop somewhere in the name.</summary>
    private const int LongestExtension = 32;

    /// <summary>
    /// Makes a name in the form Seafile itself uses, "Plan.docx (SFConflict Laptop 2026-12-24-22-15-03).docx", so that
    /// the copies from every program look alike and can be searched for.
    /// </summary>
    /// <param name="name">The file's or folder's own name.</param>
    /// <param name="who">Whose copy it is: this computer's name.</param>
    /// <param name="when">When both copies were found, in the person's own time.</param>
    /// <param name="isTaken">Whether a name is in use already.</param>
    public static string For(string name, string who, DateTimeOffset when, Func<string, bool> isTaken)
    {
        string extension = Path.GetExtension(name) is { Length: <= LongestExtension } ending ? ending : string.Empty;
        string time = when.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture);

        for (int count = 1; ; count++)
        {
            string number = count == 1 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" {count}");
            string addition = $"{Mark}{LocalNames.ToFolderName(who)} {time}{number}){extension}";
            string candidate = Shorten(name, LongestName - addition.Length) + addition;

            if (!isTaken(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>Whether a name was made by <see cref="For"/> for a second copy of something.</summary>
    /// <param name="candidate">The name in question.</param>
    /// <param name="name">The something's own name.</param>
    public static bool IsCopyOf(string candidate, string name)
    {
        int length = candidate.LastIndexOf(Mark, StringComparison.OrdinalIgnoreCase);

        // A long name is cut to make room, and then its copy is about as long as names can be.
        return length > 0
            && name.StartsWith(candidate[..length], StringComparison.OrdinalIgnoreCase)
            && (length == name.Length || candidate.Length >= LongestName - 1);
    }

    /// <summary>Cuts a name, but never through the middle of a character that takes two places.</summary>
    private static string Shorten(string name, int length)
    {
        if (name.Length <= length)
        {
            return name;
        }

        return name[..(char.IsHighSurrogate(name[length - 1]) ? length - 1 : length)];
    }
}

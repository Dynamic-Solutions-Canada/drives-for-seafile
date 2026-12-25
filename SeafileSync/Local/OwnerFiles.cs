namespace SeafileSync.Local;

/// <summary>
/// The small hidden files that Office programs put beside a document for as long as it is open, to tell others who has
/// it. They are the only sign of an open document that does not take watching programs.
/// </summary>
public static class OwnerFiles
{
    private const string MicrosoftStart = "~$";
    private const string LibreOfficeStart = ".~lock.";
    private const char LibreOfficeEnd = '#';
    private const string WpsStart = ".~";

    /// <summary>The length of a name without its extension from which Word replaces its first two characters.</summary>
    private const int LongName = 8;

    /// <summary>Whether a file is one of these.</summary>
    public static bool IsOwnerFile(string name) =>
        name.StartsWith(MicrosoftStart, StringComparison.Ordinal) || name.StartsWith(WpsStart, StringComparison.Ordinal);

    /// <summary>
    /// The documents that an owner file may belong to. There can be several, because Word leaves out the start of a long
    /// name: both "Report.docx" with an X before it and with a Y get the same one.
    /// </summary>
    /// <param name="ownerFile">The owner file's name.</param>
    /// <param name="names">The files in the same folder.</param>
    public static IReadOnlyList<string> DocumentsOf(string ownerFile, IEnumerable<string> names)
    {
        if (ownerFile.StartsWith(LibreOfficeStart, StringComparison.Ordinal) && ownerFile[^1] == LibreOfficeEnd)
        {
            return Named(ownerFile[LibreOfficeStart.Length..^1], names);
        }

        if (ownerFile.StartsWith(WpsStart, StringComparison.Ordinal))
        {
            return Named(ownerFile[WpsStart.Length..], names);
        }

        return ownerFile.StartsWith(MicrosoftStart, StringComparison.Ordinal)
            ? [.. names.Where(name => !IsOwnerFile(name) && IsMicrosoftOwner(ownerFile[MicrosoftStart.Length..], name))]
            : [];
    }

    private static IReadOnlyList<string> Named(string document, IEnumerable<string> names) =>
        [.. names.Where(name => name.Equals(document, StringComparison.OrdinalIgnoreCase))];

    /// <summary>
    /// Excel and PowerPoint put the mark before the whole name. Word does so for short names only: from seven characters
    /// on it replaces one, and from eight on two, so that the owner file's name is no longer than the document's.
    /// </summary>
    private static bool IsMicrosoftOwner(string rest, string name)
    {
        int stem = Path.GetFileNameWithoutExtension(name).Length;
        int replaced = stem >= LongName ? 2 : stem == LongName - 1 ? 1 : 0;
        return rest.Equals(name, StringComparison.OrdinalIgnoreCase) || rest.AsSpan().Equals(name.AsSpan(replaced), StringComparison.OrdinalIgnoreCase);
    }
}

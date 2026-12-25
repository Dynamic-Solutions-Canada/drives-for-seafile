using System.Globalization;
using System.Text;
using SeafileSync.Objects;

namespace SeafileSync.Tests;

/// <summary>Builds made-up folders for the tests.</summary>
internal static class Trees
{
    /// <summary>A file whose contents are stood for by some text: the same text is the same contents.</summary>
    public static FolderEntry File(string name, string? contents = null, long modified = 1) =>
        new(name, ObjectId.For(Encoding.UTF8.GetBytes(contents ?? name)), false, 10, modified, "someone");

    public static FolderObject Folder(params FolderEntry[] entries)
    {
        IEnumerable<string> records = entries.Select(entry => string.Create(
            CultureInfo.InvariantCulture,
            $$"""{"id": "{{entry.Id}}", "mode": {{(entry.IsFolder ? 16384 : 33188)}}, "modifier": "{{entry.ModifiedBy}}", "mtime": {{entry.Modified}}, "name": "{{entry.Name}}", "size": {{entry.Size}}}"""));
        return FolderObject.Parse(Encoding.UTF8.GetBytes($$"""{"dirents": [{{string.Join(", ", records)}}], "type": 3, "version": 1}"""));
    }
}

using System.Globalization;

namespace SeafileSync.Sync;

/// <summary>
/// Describes a saved change in one or more lines, for the library's history on the server. The wording is the server's
/// own, because its web page recognises these sentences and translates them.
/// </summary>
internal sealed class ChangeSummary
{
    private readonly List<(string Verb, List<string> Names)> _lines =
    [
        ("Added", []),
        ("Added directory", []),
        ("Modified", []),
        ("Renamed", []),
        ("Moved", []),
        ("Deleted", []),
        ("Removed directory", []),
    ];

    public void Added(string name, bool isFolder) => Names(isFolder ? "Added directory" : "Added").Add(name);

    public void Modified(string name) => Names("Modified").Add(name);

    public void Moved(string name, bool sameFolder) => Names(sameFolder ? "Renamed" : "Moved").Add(name);

    public void Deleted(string name, bool isFolder) => Names(isFolder ? "Removed directory" : "Deleted").Add(name);

    public override string ToString()
    {
        IEnumerable<string> lines = _lines
            .Where(line => line.Names.Count > 0)
            .Select(line => line.Names.Count == 1
                ? $"{line.Verb} \"{line.Names[0]}\"."
                : string.Create(CultureInfo.InvariantCulture, $"{line.Verb} \"{line.Names[0]}\" and {line.Names.Count - 1} more {Things(line.Verb)}."));
        return string.Join('\n', lines);
    }

    private static string Things(string verb) => verb.EndsWith("directory", StringComparison.Ordinal) ? "directories" : "files";

    private List<string> Names(string verb) => _lines.Find(line => line.Verb == verb).Names;
}

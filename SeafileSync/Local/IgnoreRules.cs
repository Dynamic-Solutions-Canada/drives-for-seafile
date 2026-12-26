using System.Text;
using System.Text.RegularExpressions;

namespace SeafileSync.Local;

/// <summary>
/// What a library's "seafile-ignore.txt" says to leave out. It has one pattern in each line and is the same file that the
/// official programs read, so a folder that they synced before goes on with the same rules.
/// </summary>
/// <remarks>
/// It only keeps new files on this computer from being sent. What is on the server already stays there, and goes on being
/// synced.
/// </remarks>
public sealed class IgnoreRules
{
    /// <summary>The file's name. It is at the top of the library.</summary>
    public const string FileName = "seafile-ignore.txt";

    /// <summary>A longer file than this, in bytes, is not one that a person wrote.</summary>
    public const int LongestFile = 256 * 1024;

    /// <summary>Leaves nothing out.</summary>
    public static readonly IgnoreRules None = new([], string.Empty);

    private readonly Regex[] _patterns;
    private readonly string _folder;

    private IgnoreRules(Regex[] patterns, string folder)
    {
        (_patterns, _folder) = (patterns, folder);
    }

    /// <summary>Reads the patterns.</summary>
    /// <param name="text">What the file says.</param>
    /// <param name="folder">The folder in the library that <see cref="Matches"/> is asked about. Empty for all of it.</param>
    public static IgnoreRules Parse(string text, string folder)
    {
        Regex[] patterns = [.. text
            .Split('\n')
            .Select(line => line.Trim('\r', ' ', '\t', '\uFEFF'))
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(ToExpression)];
        return patterns.Length == 0 ? None : new IgnoreRules(patterns, folder);
    }

    /// <summary>Leaves out what either of two lists says.</summary>
    public IgnoreRules With(IgnoreRules other)
    {
        Regex[] added = [.. other._patterns.Where(theirs => !Array.Exists(_patterns, ours => ours.ToString() == theirs.ToString()))];
        return _patterns.Length == 0 ? other : added.Length == 0 ? this : new IgnoreRules([.. _patterns, .. added], _folder);
    }

    /// <summary>Whether another list leaves out the same.</summary>
    public bool IsSameAs(IgnoreRules other) =>
        _patterns.Select(pattern => pattern.ToString()).ToHashSet().SetEquals(other._patterns.Select(pattern => pattern.ToString()));

    /// <summary>Whether to leave something out, together with everything in it.</summary>
    /// <param name="path">Where it is, relative to the folder and with forward slashes.</param>
    /// <param name="isFolder">Whether it is a folder.</param>
    public bool Matches(string path, bool isFolder)
    {
        if (_patterns.Length == 0)
        {
            return false;
        }

        string full = (_folder.Length == 0 ? path : $"{_folder}/{path}") + (isFolder ? "/" : string.Empty);
        return Array.Exists(_patterns, pattern => pattern.IsMatch(full));
    }

    /// <summary>
    /// A star stands for anything, slashes included, and a question mark for one character. A pattern that ends with a slash
    /// means a folder and all that is in it, and one without either means files only.
    /// </summary>
    private static Regex ToExpression(string pattern)
    {
        StringBuilder expression = new("^");

        foreach (char c in pattern.TrimStart('/'))
        {
            expression.Append(c switch
            {
                '*' => ".*",
                '?' => "[^/]",
                _ => Regex.Escape(c.ToString()),
            });
        }

        expression.Append(pattern.EndsWith('/') ? ".*$" : "$");

        // Without backtracking no pattern can take long, whatever someone writes.
        return new Regex(expression.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Singleline);
    }
}

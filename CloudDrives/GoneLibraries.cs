namespace CloudDrives;

/// <summary>
/// Finds out which libraries are certainly gone from the server. Taking a library's folder away also removes what was
/// downloaded, so a list that is short by mistake must not be enough.
/// </summary>
/// <param name="isRefused">Asks the server whether a library is not there or not for this account.</param>
/// <param name="believeAfter">
/// How long the server has to go on saying so. One that is just starting, or a page put up in its place, says the same for a
/// moment.
/// </param>
internal sealed class GoneLibraries(Func<string, Task<bool>> isRefused, TimeSpan believeAfter)
{
    /// <summary>The libraries that the server says are gone, and since when it does.</summary>
    private readonly Dictionary<string, long> _since = [];

    /// <summary>Whether the server said lately that a library is gone, for long enough or not.</summary>
    public bool IsSuspected(string libraryId) => _since.ContainsKey(libraryId);

    /// <summary>Asks about libraries that are used here and not listed.</summary>
    /// <param name="used">The libraries that are used here.</param>
    /// <param name="listed">Those the server lists.</param>
    /// <returns>Those that are gone, and whether to ask again soon because of others.</returns>
    public async Task<(HashSet<string> Gone, bool IsUndecided)> FindAsync(IEnumerable<string> used, HashSet<string> listed)
    {
        HashSet<string> gone = [];
        bool isUndecided = false;

        foreach (string libraryId in used.Distinct().Where(id => !listed.Contains(id)).ToArray())
        {
            if (!await isRefused(libraryId).ConfigureAwait(false))
            {
                _since.Remove(libraryId);
                continue;
            }

            _since.TryAdd(libraryId, Environment.TickCount64);

            if (Environment.TickCount64 - _since[libraryId] >= believeAfter.TotalMilliseconds)
            {
                gone.Add(libraryId);
            }
            else
            {
                isUndecided = true;
            }
        }

        foreach (string back in _since.Keys.Where(listed.Contains).ToArray())
        {
            _since.Remove(back);
        }

        return (gone, isUndecided);
    }
}

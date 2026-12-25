namespace SeafileSync.Protocol;

/// <summary>
/// Supplies the token that opens one library. The server can end a token at any time, so a new one can be asked for.
/// </summary>
public interface ILibraryToken
{
    /// <summary>Returns the token in use, fetching one the first time.</summary>
    ValueTask<string> GetAsync(CancellationToken cancellation);

    /// <summary>Replaces a token the server refused.</summary>
    /// <param name="refused">
    /// The token that was refused. When another request has already replaced it, the newer one is returned as it is.
    /// </param>
    /// <param name="cancellation">Stops the request.</param>
    ValueTask<string> RenewAsync(string refused, CancellationToken cancellation);
}

/// <summary>Keeps one library's token, fetching and replacing it as needed. Safe to use from several threads.</summary>
/// <param name="fetch">Gets a new token from the server.</param>
/// <param name="saved">The token kept from last time, if any.</param>
/// <param name="save">Told every new token, so that it can be kept for next time.</param>
public sealed class LibraryToken(
    Func<CancellationToken, Task<string>> fetch,
    string? saved = null,
    Action<string>? save = null) : ILibraryToken
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _current = saved;

    public async ValueTask<string> GetAsync(CancellationToken cancellation) =>
        Volatile.Read(ref _current) ?? await ReplaceAsync(null, cancellation).ConfigureAwait(false);

    public ValueTask<string> RenewAsync(string refused, CancellationToken cancellation) =>
        new(ReplaceAsync(refused, cancellation));

    private async Task<string> ReplaceAsync(string? refused, CancellationToken cancellation)
    {
        await _gate.WaitAsync(cancellation).ConfigureAwait(false);

        try
        {
            // Several requests are usually refused together; only the first of them fetches a new token.
            if (_current is not null && _current != refused)
            {
                return _current;
            }

            string token = await fetch(cancellation).ConfigureAwait(false);
            Volatile.Write(ref _current, token);
            save?.Invoke(token);
            return token;
        }
        finally
        {
            _gate.Release();
        }
    }
}

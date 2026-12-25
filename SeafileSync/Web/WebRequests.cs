using System.Net.Http.Headers;
using System.Text.Json.Serialization.Metadata;
using SeafileSync.Http;

namespace SeafileSync.Web;

/// <summary>Makes and sends requests to the server's web interface.</summary>
/// <param name="http">The connection to the server.</param>
/// <param name="signInToken">What stands for the sign-in. Null before signing in.</param>
internal sealed class WebRequests(SeafileHttp http, string? signInToken)
{
    public HttpRequestMessage Make(HttpMethod method, string path)
    {
        HttpRequestMessage request = new(method, new Uri(http.Server, path));

        if (signInToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Token", signInToken);
        }

        return request;
    }

    /// <summary>Asks for something and reads the answer as JSON.</summary>
    public Task<T> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellation) =>
        SendAsync(HttpMethod.Get, path, null, type, cancellation);

    /// <summary>Sends a form, or nothing, and reads the answer as JSON.</summary>
    public async Task<T> SendAsync<T>(
        HttpMethod method,
        string path,
        IEnumerable<KeyValuePair<string, string>>? form,
        JsonTypeInfo<T> type,
        CancellationToken cancellation)
    {
        using HttpRequestMessage request = Make(method, path);
        request.Content = form is null ? null : new FormUrlEncodedContent(form);
        return await http.SendForJsonAsync(request, type, cancellation).ConfigureAwait(false);
    }

    /// <summary>Sends a request without a form and returns the whole answer.</summary>
    public async Task<byte[]> SendAsync(HttpMethod method, string path, CancellationToken cancellation)
    {
        using HttpRequestMessage request = Make(method, path);
        return await http.SendForBytesAsync(request, cancellation).ConfigureAwait(false);
    }
}

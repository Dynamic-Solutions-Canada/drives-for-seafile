using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace SeafileSync.Http;

/// <summary>
/// The one place requests to a server are sent from. It gives every request the same time limits and turns
/// every failure into a <see cref="SeafileException"/>, so callers never see raw network errors.
/// </summary>
public sealed class SeafileHttp : IDisposable
{
    /// <summary>
    /// How long the server may stay silent, before its first byte or between two parts of an answer. It is not
    /// a limit on the whole answer: a large file over a slow line may take as long as it needs.
    /// </summary>
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long it may take until the server answers to something large. The last of it can still be on its way over a slow
    /// line when this computer has handed over everything.
    /// </summary>
    private static readonly TimeSpan SilenceAfterSending = TimeSpan.FromMinutes(3);

    /// <summary>What is longer than this, in bytes, counts as large.</summary>
    private const int LargeBody = 256 * 1024;

    /// <summary>Where the sync requests of every Seafile server are.</summary>
    private const string SyncPath = "/seafhttp/";

    private const int ReadSize = 128 * 1024;

    /// <summary>
    /// How often to ask over a connection that stays open whether the server is still there, and how long to wait for its
    /// answer. A connection that broke without a word, as when a laptop changes networks, is noticed that way.
    /// </summary>
    private static readonly TimeSpan SocketCheck = TimeSpan.FromSeconds(30);

    /// <summary>How much of an explanation to read, in bytes. It names one file at most.</summary>
    private const int LongestReason = 8 * 1024;

    private readonly HttpClient _client;
    private readonly TimeSpan _silenceLimit;

    /// <param name="server">The server's address, from <see cref="ServerAddress"/>.</param>
    /// <param name="product">The app's name and version, sent as the user agent.</param>
    public SeafileHttp(Uri server, ProductInfoHeaderValue product)
        : this(server, product, CreateHandler())
    {
    }

    /// <summary>Lets a test answer in the server's place.</summary>
    /// <param name="server">The server's address.</param>
    /// <param name="product">The app's name and version.</param>
    /// <param name="handler">What answers.</param>
    /// <param name="silenceLimit">Another limit than <see cref="SilenceLimit"/>.</param>
    internal SeafileHttp(Uri server, ProductInfoHeaderValue product, HttpMessageHandler handler, TimeSpan? silenceLimit = null)
    {
        _silenceLimit = silenceLimit ?? SilenceLimit;
        Server = server;
        _client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.Add(product);
    }

    public Uri Server { get; }

    public void Dispose() => _client.Dispose();

    /// <summary>Sends a request and returns the successful answer with its body still to be read.</summary>
    /// <exception cref="SeafileException">The server could not be reached or refused the request.</exception>
    internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        using CancellationTokenSource silence = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        silence.CancelAfter(_silenceLimit);
        HttpResponseMessage response;

        if (request.Content is { } body)
        {
            bool isLarge = body.Headers.ContentLength > LargeBody;
            request.Content = new WatchedContent(body, isLast => silence.CancelAfter(isLast && isLarge && _silenceLimit < SilenceAfterSending ? SilenceAfterSending : _silenceLimit));
        }

        try
        {
            response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, silence.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (IsConnectionFailure(e, cancellation))
        {
            throw Unreachable(e);
        }

        if (response.IsSuccessStatusCode)
        {
            if (IsWebPage(request, response))
            {
                response.Dispose();
                throw new SeafileException(SeafileError.Offline, "Something else answered in the server's place.");
            }

            return response;
        }

        using (response)
        {
            throw await RefusedAsync(request, response, silence.Token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Whether a web page came back where files are sent. A hotel's sign-in page or a firewall can answer to anything with
    /// one, and taking that for a success would save files whose contents never arrived. An empty answer is none, whatever a
    /// server in between calls it.
    /// </summary>
    private static bool IsWebPage(HttpRequestMessage request, HttpResponseMessage response) =>
        request.Method != HttpMethod.Get
        && request.RequestUri?.AbsolutePath.Contains(SyncPath, StringComparison.Ordinal) == true
        && response.Content.Headers.ContentLength != 0
        && response.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml";

    /// <summary>Sends a request and returns the whole answer.</summary>
    /// <param name="request">The request. The caller disposes of it.</param>
    /// <param name="cancellation">Stops the request.</param>
    internal async Task<byte[]> SendForBytesAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        using HttpResponseMessage response = await SendAsync(request, cancellation).ConfigureAwait(false);
        return await ReadBodyAsync(response, cancellation).ConfigureAwait(false);
    }

    /// <summary>Sends a request and reads its answer as JSON.</summary>
    internal async Task<T> SendForJsonAsync<T>(
        HttpRequestMessage request,
        JsonTypeInfo<T> type,
        CancellationToken cancellation)
    {
        byte[] body = await SendForBytesAsync(request, cancellation).ConfigureAwait(false);
        return ParseJson(body, type);
    }

    /// <summary>Opens a connection over which the server can send something at any time. The caller disposes of it.</summary>
    /// <param name="path">Where, below the server's address.</param>
    /// <param name="cancellation">Stops connecting. It does nothing to a connection that is open.</param>
    /// <exception cref="SeafileException">The server could not be reached, or offers no such connection there.</exception>
    internal async Task<WebSocket> OpenSocketAsync(string path, CancellationToken cancellation)
    {
        UriBuilder address = new(new Uri(Server, path)) { Scheme = Server.Scheme == Uri.UriSchemeHttps ? Uri.UriSchemeWss : Uri.UriSchemeWs };
        ClientWebSocket socket = new();
        socket.Options.KeepAliveInterval = SocketCheck;
        socket.Options.KeepAliveTimeout = SocketCheck;

        using CancellationTokenSource silence = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        silence.CancelAfter(_silenceLimit);

        try
        {
            await socket.ConnectAsync(address.Uri, _client, silence.Token).ConfigureAwait(false);
            return socket;
        }
        catch (Exception e)
        {
            socket.Dispose();
            cancellation.ThrowIfCancellationRequested();

            if (e is WebSocketException { InnerException: null })
            {
                throw new SeafileException(SeafileError.NotFound, "The server offers no such connection.", e);
            }

            if (e is WebSocketException || IsConnectionFailure(e, cancellation))
            {
                throw Unreachable(e.InnerException ?? e);
            }

            throw;
        }
    }

    /// <summary>Reads JSON from the server, reporting anything unreadable as an unexpected answer.</summary>
    internal static T ParseJson<T>(ReadOnlySpan<byte> body, JsonTypeInfo<T> type)
    {
        try
        {
            return JsonSerializer.Deserialize(body, type)
                ?? throw new SeafileException(SeafileError.UnexpectedAnswer, "The server sent an empty answer.");
        }
        catch (JsonException e)
        {
            throw new SeafileException(SeafileError.UnexpectedAnswer, "The server's answer could not be read.", e);
        }
    }

    /// <summary>
    /// Reads an answer's body, giving up when the server goes silent rather than after a fixed total time.
    /// </summary>
    private async Task<byte[]> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        long? expected = response.Content.Headers.ContentLength;
        using MemoryStream body = new((int)Math.Min(expected ?? 0, 32 * 1024 * 1024));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ReadSize);

        try
        {
            using CancellationTokenSource silence = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            silence.CancelAfter(_silenceLimit);

            using Stream stream = await response.Content.ReadAsStreamAsync(silence.Token).ConfigureAwait(false);

            while (true)
            {
                silence.CancelAfter(_silenceLimit);
                int read = await stream.ReadAsync(buffer, silence.Token).ConfigureAwait(false);

                if (read == 0)
                {
                    return body.ToArray();
                }

                body.Write(buffer, 0, read);
            }
        }
        catch (Exception e) when (IsConnectionFailure(e, cancellation))
        {
            throw Unreachable(e);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static SocketsHttpHandler CreateHandler() => new()
    {
        // A redirect would carry the library token, which is not a standard header, to whatever host it names.
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(20),
        // Drop connections now and then so that a changed DNS record is noticed by an app that runs for weeks.
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        UseCookies = false,

        // For a company's proxy that wants to know who asks. Windows answers it with the person's own sign-in.
        DefaultProxyCredentials = CredentialCache.DefaultCredentials,
    };

    /// <summary>
    /// True for any way a connection can fail, including our own silence limit, but not for the caller cancelling.
    /// </summary>
    private static bool IsConnectionFailure(Exception e, CancellationToken cancellation) =>
        e is HttpRequestException or IOException
        || (e is OperationCanceledException && !cancellation.IsCancellationRequested);

    private static SeafileException Unreachable(Exception e) => e is HttpRequestException { InnerException: AuthenticationException }
        ? new(SeafileError.NotSecure, "The server's certificate is not valid, or this computer's clock is wrong.", e)
        : new(SeafileError.Offline, "The server could not be reached.", e);

    /// <summary>What comes before a share link's token in an address. Whoever has the token can open what is shared.</summary>
    private const string BeforeLinkToken = "/share-links/";

    /// <summary>The path of a request as it may be logged: without a share link's token.</summary>
    private static string? LoggedPath(Uri? address)
    {
        string? path = address?.AbsolutePath;
        int links = path?.IndexOf(BeforeLinkToken, StringComparison.Ordinal) ?? -1;
        return links < 0 ? path : path![..(links + BeforeLinkToken.Length)];
    }

    /// <summary>
    /// Describes a refused request. Only the path is included: query strings can name files, and headers hold tokens.
    /// </summary>
    private static async Task<SeafileException> RefusedAsync(HttpRequestMessage request, HttpResponseMessage response, CancellationToken cancellation)
    {
        string what = $"{request.Method} {LoggedPath(request.RequestUri)} answered {(int)response.StatusCode}.";

        if (response.Headers.TryGetValues("X-Seafile-OTP", out _))
        {
            return new SeafileException(SeafileError.TwoFactorRequired, what);
        }

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            (SeafileError error, string? item) = RefusalText.Read(await ReadStartAsync(response, cancellation).ConfigureAwait(false));
            return new SeafileException(error, what) { Item = item };
        }

        string? reason = response.StatusCode == HttpStatusCode.BadRequest
            ? RefusalText.ReadReason(await ReadStartAsync(response, cancellation).ConfigureAwait(false))
            : null;
        return new SeafileException(SeafileException.ErrorFor(response.StatusCode), what) { MovedTo = MovedTo(request, response), Reason = reason };
    }

    /// <summary>The address in a redirect, in full. Null for any other answer.</summary>
    private static Uri? MovedTo(HttpRequestMessage request, HttpResponseMessage response) =>
        (int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location && request.RequestUri is { } asked
            ? new Uri(asked, location)
            : null;

    /// <summary>
    /// The first part of an answer that explains a refusal. The refusal counts without it, so trouble reading it is
    /// ignored.
    /// </summary>
    private static async Task<string> ReadStartAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        try
        {
            using Stream stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            byte[] start = new byte[LongestReason];
            int length = await stream.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, cancellation).ConfigureAwait(false);
            return Encoding.UTF8.GetString(start, 0, length);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
        {
            return string.Empty;
        }
    }
}

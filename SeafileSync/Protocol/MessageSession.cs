using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using SeafileSync.Http;

namespace SeafileSync.Protocol;

/// <summary>One connection over which the server says what changed in the libraries it was asked about.</summary>
internal sealed class MessageSession : IDisposable
{
    /// <summary>Where the server's messages come from.</summary>
    private const string Address = "notification";

    /// <summary>The longest message to read, in bytes. Real ones have a few hundred.</summary>
    private const int LongestMessage = 64 * 1024;

    /// <summary>
    /// A server that ends a token this soon will never accept one. Without this, a server that was set up wrongly would be
    /// asked for a new token over and over.
    /// </summary>
    private static readonly TimeSpan ShortestLife = TimeSpan.FromMinutes(5);

    private readonly WebSocket _socket;
    private readonly Func<IReadOnlyDictionary<string, SyncClient>> _wanted;
    private readonly Signal _isDue;
    private readonly Action _onNews;

    /// <summary>The libraries the server was asked about, and since when.</summary>
    private readonly ConcurrentDictionary<string, long> _asked = [];

    /// <summary>The libraries it will not tell about. They are left alone for as long as this connection lasts.</summary>
    private readonly ConcurrentDictionary<string, bool> _refused = [];

    private MessageSession(WebSocket socket, Func<IReadOnlyDictionary<string, SyncClient>> wanted, Signal isDue, Action onNews) =>
        (_socket, _wanted, _isDue, _onNews) = (socket, wanted, isDue, onNews);

    /// <summary>Raised once, when the server was first asked about a library.</summary>
    public event Action? Subscribed;

    /// <param name="http">The server.</param>
    /// <param name="wanted">Gives the libraries to be told about, by ID.</param>
    /// <param name="isDue">Set whenever those may be others.</param>
    /// <param name="onNews">Called for every message that says that something changed.</param>
    /// <param name="cancellation">Stops connecting.</param>
    /// <exception cref="SeafileException">The server cannot be reached, or has no messages.</exception>
    public static async Task<MessageSession> OpenAsync(
        SeafileHttp http,
        Func<IReadOnlyDictionary<string, SyncClient>> wanted,
        Signal isDue,
        Action onNews,
        CancellationToken cancellation) =>
        new(await http.OpenSocketAsync(Address, cancellation).ConfigureAwait(false), wanted, isDue, onNews);

    public void Dispose() => _socket.Dispose();

    /// <summary>
    /// Goes on until no library is wanted any more. Reading never waits for anything else: the server asks every second
    /// whether this computer is still there, and that is only answered while something reads.
    /// </summary>
    /// <exception cref="Exception">The connection ended, or the server tells about none of the libraries.</exception>
    public async Task RunAsync(CancellationToken cancellation)
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Task reading = ReadAsync(stop.Token);
        Task asking = AskAsync(stop.Token);
        Task first = await Task.WhenAny(reading, asking).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);

        // The other one ends because of that, however it does.
        await Task.WhenAll(reading, asking).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await first.ConfigureAwait(false);
    }

    /// <summary>Keeps what the server was asked about the same as what is wanted.</summary>
    private async Task AskAsync(CancellationToken cancellation)
    {
        bool isTold = false;

        while (_wanted() is { Count: > 0 } wanted)
        {
            foreach (string id in _asked.Keys.Where(id => !wanted.ContainsKey(id)))
            {
                _asked.TryRemove(id, out _);
                await SendAsync("unsubscribe", new MessageLibraryJson(id, null), cancellation).ConfigureAwait(false);
            }

            foreach (SyncClient library in wanted.Values.Where(library => !_asked.ContainsKey(library.LibraryId) && !_refused.ContainsKey(library.LibraryId)))
            {
                if (await GetTokenAsync(library, cancellation).ConfigureAwait(false) is { } token)
                {
                    _asked[library.LibraryId] = Environment.TickCount64;
                    await SendAsync("subscribe", new MessageLibraryJson(library.LibraryId, token), cancellation).ConfigureAwait(false);
                }
            }

            if (_asked.IsEmpty)
            {
                throw new SeafileException(SeafileError.PermissionDenied, "The server sends no messages about any library.");
            }

            if (!isTold)
            {
                isTold = true;
                Subscribed?.Invoke();
            }

            await _isDue.WaitAsync(Timeout.InfiniteTimeSpan, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>Asks for what lets this account be told about a library. Null when there is none now.</summary>
    private async Task<string?> GetTokenAsync(SyncClient library, CancellationToken cancellation)
    {
        try
        {
            return await library.GetMessageTokenAsync(cancellation).ConfigureAwait(false);
        }
        catch (SeafileException e)
        {
            if (!e.IsTemporary)
            {
                _refused[library.LibraryId] = true;
            }

            return null;
        }
    }

    private async Task ReadAsync(CancellationToken cancellation)
    {
        byte[] buffer = new byte[4 * 1024];
        using MemoryStream message = new();

        while (true)
        {
            ValueWebSocketReceiveResult part = await _socket.ReceiveAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false);

            if (part.MessageType == WebSocketMessageType.Close || message.Length + part.Count > LongestMessage)
            {
                throw new SeafileException(SeafileError.Offline, "The server ended its messages.");
            }

            message.Write(buffer, 0, part.Count);

            if (part.EndOfMessage)
            {
                Take(message.GetBuffer().AsSpan(0, (int)message.Length));
                message.SetLength(0);
            }
        }
    }

    /// <summary>Acts on one message. Kinds this app does not know are none of its business.</summary>
    private void Take(ReadOnlySpan<byte> json)
    {
        MessageJson message = SeafileHttp.ParseJson(json, MessagesJson.Default.MessageJson);

        switch (message.Type)
        {
            case "repo-update" or "file-lock-changed" or "folder-perm-changed":
                _onNews();
                break;
            case "jwt-expired" when message.Content?.RepoId is { } id && _asked.TryRemove(id, out long since):
                if (Environment.TickCount64 - since < ShortestLife.TotalMilliseconds)
                {
                    _refused[id] = true;
                }

                _isDue.Set();
                break;
        }
    }

    private async Task SendAsync(string type, MessageLibraryJson library, CancellationToken cancellation)
    {
        byte[] message = JsonSerializer.SerializeToUtf8Bytes(new MessageRequestJson(type, new MessageLibrariesJson([library])), MessagesJson.Default.MessageRequestJson);
        await _socket.SendAsync(message.AsMemory(), WebSocketMessageType.Text, endOfMessage: true, cancellation).ConfigureAwait(false);
    }
}

/// <summary>What the server sends.</summary>
/// <param name="Type">What happened.</param>
/// <param name="Content">What it is about.</param>
internal sealed record MessageJson(string? Type, MessageContentJson? Content);

internal sealed record MessageContentJson(string? RepoId);

/// <summary>What the server is sent.</summary>
/// <param name="Type">"subscribe" or "unsubscribe". It ends the connection for anything else.</param>
/// <param name="Content">The libraries.</param>
internal sealed record MessageRequestJson(string Type, MessageLibrariesJson Content);

internal sealed record MessageLibrariesJson(MessageLibraryJson[] Repos);

/// <param name="Id">The library.</param>
/// <param name="JwtToken">What shows that the account may read it. Not needed to unsubscribe.</param>
internal sealed record MessageLibraryJson(string Id, string? JwtToken);

/// <summary>The answer to a request for such a token.</summary>
internal sealed record MessageTokenJson(string? JwtToken);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MessageJson))]
[JsonSerializable(typeof(MessageRequestJson))]
[JsonSerializable(typeof(MessageTokenJson))]
internal sealed partial class MessagesJson : JsonSerializerContext;

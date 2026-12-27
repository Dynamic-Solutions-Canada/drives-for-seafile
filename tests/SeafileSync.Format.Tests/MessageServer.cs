using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using SeafileSync.Http;
using SeafileSync.Protocol;

namespace SeafileSync.Tests;

/// <summary>A small server on this computer that sends messages about libraries, and does what a scenario tells it.</summary>
internal sealed class MessageServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Task _work;
    private int _tokens;
    private volatile WebSocket? _socket;

    public MessageServer()
    {
        using TcpListener free = new(IPAddress.Loopback, 0);
        free.Start();
        Address = new Uri($"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}/");
        free.Stop();
        _listener.Prefixes.Add(Address.ToString());
        _listener.Start();
        _work = Task.Run(AnswerAsync);
    }

    public Uri Address { get; }

    /// <summary>Whether it has messages at all.</summary>
    public volatile bool HasMessages = true;

    /// <summary>Libraries it gives no token for.</summary>
    public ConcurrentDictionary<string, bool> Closed { get; } = [];

    /// <summary>How often somebody asked for a connection.</summary>
    public int Connections;

    /// <summary>What it was sent, such as "subscribe a token-1", in order.</summary>
    public ConcurrentQueue<string> Heard { get; } = [];

    /// <summary>What the libraries of a pretend account are opened with.</summary>
    public static SyncClient[] Open(SeafileHttp http, params string[] ids) =>
        [.. ids.Select(id => new SyncClient(http, id, new LibraryToken(_ => Task.FromResult("library-token"))))];

    public Task SendAsync(string type, string library) => SendRawAsync($$$"""{"type":"{{{type}}}","content":{"repo_id":"{{{library}}}"}}""");

    /// <summary>Sends any text, in two parts as a server may.</summary>
    public async Task SendRawAsync(string text)
    {
        byte[] message = Encoding.UTF8.GetBytes(text);
        await _socket!.SendAsync(message.AsMemory(0, message.Length / 2), WebSocketMessageType.Text, endOfMessage: false, CancellationToken.None);
        await _socket.SendAsync(message.AsMemory(message.Length / 2), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
    }

    /// <summary>Ends the connection the way a restart does.</summary>
    public Task DropAsync() => _socket!.CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, null, CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        _listener.Close();
        await _work;
    }

    private async Task AnswerAsync()
    {
        while (true)
        {
            HttpListenerContext context;

            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Run(() => AnswerAsync(context));
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        string path = context.Request.Url!.AbsolutePath;

        if (path == "/notification")
        {
            Interlocked.Increment(ref Connections);

            if (HasMessages && context.Request.IsWebSocketRequest)
            {
                await ListenAsync((await context.AcceptWebSocketAsync(null)).WebSocket);
                return;
            }
        }

        string library = path.Split('/') is ["", "seafhttp", "repo", string id, "jwt-token"] ? id : string.Empty;

        if (library.Length == 0 || Closed.ContainsKey(library))
        {
            context.Response.StatusCode = library.Length == 0 ? 404 : 403;
        }
        else
        {
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes($$"""{"jwt_token":"token-{{Interlocked.Increment(ref _tokens)}}"}"""));
        }

        context.Response.Close();
    }

    private async Task ListenAsync(WebSocket socket)
    {
        _socket = socket;
        byte[] buffer = new byte[4096];

        try
        {
            while (await socket.ReceiveAsync(buffer, CancellationToken.None) is { MessageType: not WebSocketMessageType.Close } part)
            {
                JsonNode message = JsonNode.Parse(buffer.AsSpan(0, part.Count))!;
                JsonNode library = message["content"]!["repos"]![0]!;
                Heard.Enqueue($"{message["type"]} {library["id"]} {library["jwt_token"]}".TrimEnd());
            }

            Heard.Enqueue("closed");
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            Heard.Enqueue("closed");
        }
    }
}

using System.Net;

namespace SeafileSync.Http;

/// <summary>
/// Tells each time the network took a part of what is being sent. A large file over a slow line may then take as long as it
/// needs, while a line that takes nothing any more is still noticed.
/// </summary>
internal sealed class WatchedContent : HttpContent
{
    /// <summary>How much is handed over at once, in bytes. Even a very slow line takes this much within a few seconds.</summary>
    private const int PartLength = 32 * 1024;

    private readonly HttpContent _body;
    private readonly Action<bool> _taken;

    /// <param name="body">What is sent. Disposed together with this.</param>
    /// <param name="taken">Called after each part, and with true once there is no more.</param>
    public WatchedContent(HttpContent body, Action<bool> taken)
    {
        (_body, _taken) = (body, taken);

        foreach ((string name, IEnumerable<string> values) in body.Headers)
        {
            Headers.TryAddWithoutValidation(name, values);
        }
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        // The same stream each time, so it stays open: a proxy that asks who is there has all of it sent again.
        Stream contents = await _body.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        contents.Position = 0;
        byte[] part = new byte[PartLength];

        while (await contents.ReadAsync(part, cancellationToken).ConfigureAwait(false) is > 0 and int length)
        {
            await stream.WriteAsync(part.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
            Tell(isLast: false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        Tell(isLast: true);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _body.Headers.ContentLength ?? 0;
        return _body.Headers.ContentLength is not null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _body.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Tell(bool isLast)
    {
        try
        {
            _taken(isLast);
        }
        catch (ObjectDisposedException)
        {
            // The server answered before it had everything, so nobody waits for the rest.
        }
    }
}

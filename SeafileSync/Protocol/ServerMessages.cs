using SeafileSync.Http;

namespace SeafileSync.Protocol;

/// <summary>
/// Has the server say when something changed, instead of only asking it now and then. A server can have a part that sends
/// such messages. Not every one does, so nothing may depend on them: whoever uses this goes on asking, and is only told
/// when to ask sooner.
/// </summary>
/// <remarks>What the messages look like is in <c>docs/protocol.md</c>.</remarks>
public sealed class ServerMessages : IAsyncDisposable
{
    /// <summary>
    /// How long to wait after <see cref="Changed"/> before raising it again, so that somebody who saves many times in a row
    /// does not keep everyone else's computer busy.
    /// </summary>
    private static readonly TimeSpan UsualSpacing = TimeSpan.FromSeconds(2);

    /// <summary>A connection that lasted for this long was a good one, so the next is tried soon after it ends.</summary>
    private static readonly TimeSpan GoodConnection = TimeSpan.FromMinutes(1);

    private readonly SeafileHttp _http;
    private readonly TimeSpan _spacing;
    private readonly CancellationTokenSource _stop = new();
    private readonly RetryDelay _retry = new();

    /// <summary>Set when the libraries to be told about may be others.</summary>
    private readonly Signal _isFollowing = new();

    /// <summary>Set when a wait after a failure is to end.</summary>
    private readonly Signal _tryNow = new();

    private readonly Signal _isNews = new();
    private readonly Task _work;

    private volatile IReadOnlyDictionary<string, SyncClient> _wanted = new Dictionary<string, SyncClient>();

    /// <param name="http">The server. Not disposed of here.</param>
    public ServerMessages(SeafileHttp http)
        : this(http, UsualSpacing)
    {
    }

    /// <summary>Lets a test wait for less.</summary>
    internal ServerMessages(SeafileHttp http, TimeSpan spacing)
    {
        (_http, _spacing) = (http, spacing);
        _work = Task.WhenAll(Task.Run(ConnectAsync), Task.Run(AnnounceAsync));
    }

    /// <summary>
    /// Raised on any thread when something changed on the server in one of the libraries: a file, a name, a lock or a right.
    /// Which of them it was is not told, because asking about all of them is one small request.
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// Raised on any thread when messages begin to arrive, and when they stop or cannot be had. The argument is why not, or
    /// null when they arrive. Attempts that fail again are not told.
    /// </summary>
    public event Action<Exception?>? ConnectionChanged;

    /// <summary>Says which libraries to be told about. May be called often. Without any there is no connection.</summary>
    public void Follow(IEnumerable<SyncClient> libraries)
    {
        _wanted = libraries.DistinctBy(library => library.LibraryId).ToDictionary(library => library.LibraryId);
        _isFollowing.Set();
    }

    /// <summary>Ends the wait after a failure, for when the network is back or the person asks.</summary>
    public void TryNow() => _tryNow.Set();

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);

        try
        {
            await _work.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // That is how both of them end.
        }

        _stop.Dispose();
    }

    /// <summary>Keeps a connection for as long as there are libraries to be told about.</summary>
    private async Task ConnectAsync()
    {
        bool isFailureTold = false;

        while (true)
        {
            while (_wanted.Count == 0)
            {
                await _isFollowing.WaitAsync(Timeout.InfiniteTimeSpan, _stop.Token).ConfigureAwait(false);
            }

            long began = Environment.TickCount64;
            Exception? failure = null;

            try
            {
                using MessageSession session = await MessageSession.OpenAsync(_http, () => _wanted, _isFollowing, _isNews.Set, _stop.Token).ConfigureAwait(false);

                session.Subscribed += () =>
                {
                    isFailureTold = false;
                    ConnectionChanged?.Invoke(null);
                };
                await session.RunAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // A connection that is stopped can end in several ways.
                _stop.Token.ThrowIfCancellationRequested();

                // Whatever else it was, everything goes on without messages, only later.
                failure = e;
            }

            if (failure is null)
            {
                // Nobody wants to be told about anything for now.
                continue;
            }

            if (!isFailureTold)
            {
                isFailureTold = true;
                ConnectionChanged?.Invoke(failure);
            }

            if (Environment.TickCount64 - began >= GoodConnection.TotalMilliseconds)
            {
                _retry.Reset();
            }

            if (await _tryNow.WaitAsync(_retry.Fail(), _stop.Token).ConfigureAwait(false))
            {
                _retry.Reset();
            }
        }
    }

    /// <summary>Tells of news at once, and of what comes right after it together.</summary>
    private async Task AnnounceAsync()
    {
        while (true)
        {
            await _isNews.WaitAsync(Timeout.InfiniteTimeSpan, _stop.Token).ConfigureAwait(false);
            Changed?.Invoke();
            await Task.Delay(_spacing, _stop.Token).ConfigureAwait(false);
        }
    }
}

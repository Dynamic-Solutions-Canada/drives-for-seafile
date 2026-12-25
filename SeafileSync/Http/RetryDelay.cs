namespace SeafileSync.Http;

/// <summary>Spaces out attempts at something that keeps failing: soon at first, then every five minutes.</summary>
/// <param name="clock">Tells the time. The computer's own when null.</param>
public sealed class RetryDelay(TimeProvider? clock = null)
{
    private static readonly TimeSpan[] Waits =
    [
        TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60),
        TimeSpan.FromSeconds(120),
        TimeSpan.FromSeconds(300),
    ];

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private int _failures;
    private TimeSpan _wait;

    /// <summary>When the last failure was. Not a time of day, so that setting the clock changes nothing.</summary>
    private long _failed;

    public bool HasFailed => _failures > 0;

    /// <summary>Whether the wait since the last failure is over.</summary>
    public bool IsOver => _failures == 0 || _clock.GetElapsedTime(_failed) >= _wait;

    /// <summary>Notes a failure.</summary>
    /// <returns>How long to wait now.</returns>
    public TimeSpan Fail()
    {
        _wait = Waits[Math.Min(_failures, Waits.Length - 1)];
        _failures++;
        _failed = _clock.GetTimestamp();
        return _wait;
    }

    /// <summary>Forgets earlier failures, after a success or when an attempt is to be made now.</summary>
    public void Reset() => _failures = 0;
}

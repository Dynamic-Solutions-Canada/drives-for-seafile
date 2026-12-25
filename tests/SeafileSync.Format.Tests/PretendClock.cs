namespace SeafileSync.Tests;

/// <summary>Only goes on when told to, so that names with the time in them can be checked.</summary>
internal sealed class PretendClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 22, 15, 3, TimeSpan.Zero);

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => Now;

    public override long GetTimestamp() => Now.UtcTicks;
}

namespace ImageStash.Windows.Tests.Support;

/// <summary>A clock that stays at the moment it was made, so no notice expires during a check, until a check moves it on.</summary>
public sealed class StoppedClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    private long ticks;

    /// <summary>
    /// This clock's time of day, moved on with it, beside time stamps that run as real time does: a recording names its
    /// clip by the time of day but times its samples and its cap by the stamps, which, stopped, would keep it at its
    /// first sample for good.
    /// </summary>
    public TimeProvider WithRealTimestamps => new RealTimestamps(this);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => now;

    public override long GetTimestamp() => ticks;

    public void Advance(TimeSpan by)
    {
        now += by;
        if (by > TimeSpan.Zero)
        {
            ticks += by.Ticks;
        }
    }

    private sealed class RealTimestamps(StoppedClock stopped) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => stopped.GetUtcNow();

        public override TimeZoneInfo LocalTimeZone => stopped.LocalTimeZone;
    }
}

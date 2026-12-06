namespace ImageStash.Tests.Support;

/// <summary>A clock that reads whatever time, and local time zone, the check sets.</summary>
public sealed class SetClock : TimeProvider
{
    /// <summary>Five and a half hours ahead of UTC, so a name in UTC could not pass for one in local time.</summary>
    public static readonly TimeZoneInfo Ahead = TimeZoneInfo.CreateCustomTimeZone("five and a half ahead", TimeSpan.FromHours(5.5), "ahead", "ahead");

    private DateTimeOffset now = new(2026, 10, 16, 12, 0, 0, TimeSpan.Zero);
    private long ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public DateTimeOffset Now
    {
        get => now;
        set
        {
            if (value > now)
            {
                ticks += (value - now).Ticks;
            }

            now = value;
        }
    }

    /// <summary>The zone local time is read in: this PC's until a check sets another.</summary>
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Local;

    public override DateTimeOffset GetUtcNow() => now;

    public override long GetTimestamp() => ticks;

    public override TimeZoneInfo LocalTimeZone => Zone;

    /// <summary>Steps wall-clock UTC forward or backward without moving monotonic time (NTP / clock adjustment).</summary>
    public void JumpWallClock(TimeSpan by) => now += by;

    /// <summary>Advances monotonic time without changing wall-clock UTC.</summary>
    public void AdvanceMonotonic(TimeSpan by) => ticks += by.Ticks;
}

namespace Watchtower.Core.Tests;

/// <summary>A clock frozen at one UTC instant, with UTC as the local zone.</summary>
internal sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}

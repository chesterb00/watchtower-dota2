namespace Watchtower.Draft.Data.Http;

/// <summary>Pacing and retry settings. Defaults keep well under the public rate limits.</summary>
public sealed record MetaHttpOptions
{
    /// <summary>
    /// OpenDota allows 60 requests a minute without a key, in a window that is not aligned with this PC's
    /// clock. One every 1.25 s (48 a minute) leaves room for other programs and never reaches the limit;
    /// at 1.1 s a full update paused for a minute about once a minute in a live test.
    /// </summary>
    public TimeSpan OpenDotaInterval { get; init; } = TimeSpan.FromSeconds(1.25);

    /// <summary>STRATZ allows 20 a second / 250 a minute / 2,000 an hour: 0.3 s apart stays under the minute limit.</summary>
    public TimeSpan StratzInterval { get; init; } = TimeSpan.FromSeconds(0.3);

    public TimeSpan CdnInterval { get; init; } = TimeSpan.FromMilliseconds(50);

    public int MaxAttempts { get; init; } = 3;

    /// <summary>Base delay for retries (doubles each attempt); a server's Retry-After wins, up to <see cref="MaxRetryDelay"/>.</summary>
    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(70);

    /// <summary>
    /// OpenDota counts requests per minute (in a window not aligned with this PC's clock), and refused (429)
    /// requests count too. When its minute allowance runs low or a request is refused, every request to it
    /// waits a full minute plus this margin, which always reaches a fresh window. Null disables the wait (tests).
    /// </summary>
    public TimeSpan? OpenDotaMinuteMargin { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Remaining-this-minute count at which OpenDota requests pause until the next minute.</summary>
    public int OpenDotaMinuteReserve { get; init; } = 4;

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Largest accepted response.</summary>
    public int MaxResponseBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>For tests: no pacing and no retry delay.</summary>
    public static MetaHttpOptions Immediate { get; } = new()
    {
        OpenDotaInterval = TimeSpan.Zero,
        StratzInterval = TimeSpan.Zero,
        CdnInterval = TimeSpan.Zero,
        RetryBaseDelay = TimeSpan.Zero,
        OpenDotaMinuteMargin = null,
    };

    public TimeSpan IntervalFor(string host) => host switch
    {
        MetaHosts.OpenDota => OpenDotaInterval,
        MetaHosts.Stratz => StratzInterval,
        _ => CdnInterval,
    };
}

namespace Watchtower.Draft.Data;

/// <summary>
/// What OpenDota says about how each hero is played (lanes, median gold per minute). Used to estimate
/// positions. It barely changes within a patch, so it is cached per patch
/// (<c>cache/meta/&lt;patch&gt;/opendota-profiles.json</c>) and refetched after <see cref="MaxAge"/>.
/// </summary>
public sealed class HeroProfiles
{
    public const int CurrentFormatVersion = 1;

    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);

    public int FormatVersion { get; set; } = CurrentFormatVersion;

    public string Patch { get; set; } = string.Empty;

    public DateTimeOffset FetchedAt { get; set; }

    public List<HeroProfile> Heroes { get; set; } = [];

    public HeroProfile? Find(int heroId) => Heroes.Find(h => h.HeroId == heroId);

    /// <summary>True when these profiles can be used for <paramref name="patch"/> at <paramref name="now"/>.</summary>
    public bool IsFreshFor(string patch, DateTimeOffset now) =>
        FormatVersion == CurrentFormatVersion && Patch == patch && now - FetchedAt < MaxAge && now >= FetchedAt;
}

public sealed class HeroProfile
{
    public int HeroId { get; set; }

    /// <summary>Games per OpenDota lane role (index 1 safe, 2 mid, 3 off, 4 jungle; 0 unused).</summary>
    public long[] LaneGames { get; set; } = new long[5];

    public long[] LaneWins { get; set; } = new long[5];

    /// <summary>Median gold per minute (OpenDota benchmarks), or null when unknown.</summary>
    public double? MedianGpm { get; set; }
}

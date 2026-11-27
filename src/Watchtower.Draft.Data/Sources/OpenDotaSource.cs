using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.Draft.Data.Http;

namespace Watchtower.Draft.Data.Sources;

/// <summary>
/// OpenDota (no account needed): hero constants, patch list, per-medal hero win rates, hero-vs-hero
/// matchups, and hero profiles (lane roles and median GPM, to estimate positions). One update yields
/// datasets for every bracket, because matchups and lanes are not split by bracket there (the datasets say
/// so, and positions are flagged as estimated). Requests: 1 + 1 per hero for matchups, plus 2 per hero for
/// profiles the first time in a patch (they are cached for a week). Paced under 60 a minute.
/// </summary>
public sealed class OpenDotaSource(MetaHttpClient http, ILogger? logger = null)
{
    public static readonly Uri BaseUri = new("https://api.opendota.com");

    /// <summary>Requests in flight at once (their starts are still paced by the client).</summary>
    public const int ParallelRequests = 3;

    private readonly ILogger _log = logger ?? NullLogger.Instance;

    public async Task<List<HeroDefinition>> GetHeroesAsync(CancellationToken cancellationToken) =>
        OpenDotaParsers.ParseHeroes(await GetAsync("/api/constants/heroes", cancellationToken).ConfigureAwait(false));

    public async Task<(string Name, DateTimeOffset? Date)?> GetLatestPatchAsync(CancellationToken cancellationToken) =>
        OpenDotaParsers.ParseLatestPatch(await GetAsync("/api/constants/patch", cancellationToken).ConfigureAwait(false));

    /// <param name="cachedProfiles">Profiles from an earlier update; reused for the heroes they cover when fresh.</param>
    public async Task<(List<MetaDataset> Datasets, HeroProfiles Profiles)> GetDatasetsAsync(
        HeroCatalog heroes,
        string patch,
        IReadOnlyList<Bracket> brackets,
        DateTimeOffset fetchedAt,
        HeroProfiles? cachedProfiles,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var stats = OpenDotaParsers.ParseHeroStats(await GetAsync("/api/heroStats", cancellationToken).ConfigureAwait(false));
        var reusable = cachedProfiles is not null && cachedProfiles.IsFreshFor(patch, fetchedAt) ? cachedProfiles : null;
        var profiles = new ConcurrentDictionary<int, HeroProfile>();
        foreach (var hero in heroes.Heroes)
        {
            if (reusable?.Find(hero.Id) is { } cached)
            {
                profiles[hero.Id] = cached;
            }
        }

        var reused = profiles.Count;
        var needed = heroes.Heroes.Count + ((heroes.Heroes.Count - reused) * 2);
        if (http.OpenDotaRemainingToday is { } left && left < needed)
        {
            throw new MetaHttpException(
                $"The free OpenDota allowance for today is nearly used up ({left} requests left, an update needs about {needed}). Try again tomorrow, or add a STRATZ token.");
        }

        // OpenDota sometimes answers slowly (1-3 s), so a few requests overlap; the client still spaces
        // their starts, which keeps the rate under the free limit.
        var matchups = new ConcurrentDictionary<int, List<MatchupStat>>();
        var done = 0;
        var progressGate = new Lock();
        await Parallel.ForEachAsync(
            heroes.Heroes,
            new ParallelOptions { MaxDegreeOfParallelism = ParallelRequests, CancellationToken = cancellationToken },
            async (hero, ct) =>
            {
                matchups[hero.Id] = OpenDotaParsers.ParseMatchups(
                    await GetAsync($"/api/heroes/{hero.Id}/matchups", ct).ConfigureAwait(false), hero.Id);
                if (!profiles.ContainsKey(hero.Id))
                {
                    var lanes = OpenDotaParsers.ParseLaneRoles(
                        await GetAsync($"/api/scenarios/laneRoles?hero_id={hero.Id}", ct).ConfigureAwait(false), hero.Id);
                    var gpm = OpenDotaParsers.ParseMedianGpm(
                        await GetAsync($"/api/benchmarks?hero_id={hero.Id}", ct).ConfigureAwait(false));
                    profiles[hero.Id] = new HeroProfile { HeroId = hero.Id, LaneGames = lanes.Games, LaneWins = lanes.Wins, MedianGpm = gpm };
                }

                lock (progressGate)
                {
                    progress?.Report(++done / (double)heroes.Heroes.Count);
                }
            }).ConfigureAwait(false);

        var result = new HeroProfiles
        {
            Patch = patch,
            FetchedAt = reusable is not null && reused == heroes.Heroes.Count ? reusable.FetchedAt : fetchedAt,
            Heroes = profiles.Values.OrderBy(p => p.HeroId).ToList(),
        };
        _log.LogInformation(
            "OpenDota: {Heroes} heroes, {Matchups} matchups, {Profiles} profiles ({Reused} reused, {Gpm} with GPM)",
            heroes.Heroes.Count,
            matchups.Values.Sum(m => m.Count),
            result.Heroes.Count,
            reused,
            result.Heroes.Count(p => p.MedianGpm is not null));
        var datasets = brackets.Select(bracket => Build(heroes, patch, bracket, fetchedAt, stats, matchups, result)).ToList();
        return (datasets, result);
    }

    internal static MetaDataset Build(
        HeroCatalog heroes,
        string patch,
        Bracket bracket,
        DateTimeOffset fetchedAt,
        IReadOnlyDictionary<int, HeroStatsRow> stats,
        IDictionary<int, List<MatchupStat>> matchups,
        HeroProfiles profiles)
    {
        var dataset = new MetaDataset
        {
            Source = MetaSources.OpenDota,
            Bracket = bracket,
            Patch = patch,
            FetchedAt = fetchedAt,
            MatchupsAreBracketSpecific = false,
            HasSynergy = false,
            PositionsAreEstimated = true,
        };

        foreach (var hero in heroes.Heroes)
        {
            var (matches, wins) = stats.TryGetValue(hero.Id, out var row) ? row.For(bracket) : (0, 0);
            var profile = profiles.Find(hero.Id);
            var laneTotals = profile is null ? LaneTotals.Empty : new LaneTotals(profile.LaneGames, profile.LaneWins);
            var shares = PositionEstimator.Shares(hero, laneTotals, profile?.MedianGpm);
            var rates = PositionEstimator.WinRates(matches == 0 ? 0.5 : (double)wins / matches, laneTotals);
            var meta = new HeroMeta
            {
                HeroId = hero.Id,
                Matches = matches,
                Wins = wins,
                Vs = (matchups.TryGetValue(hero.Id, out var vs) ? vs : []).Where(m => heroes.Find(m.HeroId) is not null).ToList(),
            };

            for (var p = 0; p < MetaDataset.PositionCount; p++)
            {
                meta.PositionMatches[p] = (int)Math.Round(matches * shares[p]);
                meta.PositionWins[p] = Math.Min(meta.PositionMatches[p], (int)Math.Round(meta.PositionMatches[p] * rates[p]));
            }

            dataset.Heroes.Add(meta);
        }

        dataset.HeroCount = dataset.Heroes.Count;
        return dataset;
    }

    private Task<string> GetAsync(string pathAndQuery, CancellationToken cancellationToken) =>
        http.GetStringAsync(new Uri(BaseUri, pathAndQuery), cancellationToken);
}

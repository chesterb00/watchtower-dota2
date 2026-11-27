using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.Draft.Data.Http;

namespace Watchtower.Draft.Data.Sources;

/// <summary>STRATZ answered, but not with what Watchtower needs (bad token, schema change, GraphQL error).</summary>
public sealed class StratzException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// STRATZ (needs the user's own free API token): per-bracket win rates for each position and per-bracket
/// hero-vs-hero and hero-with-hero numbers. Queries only touch <c>heroStats</c> / <c>constants</c>
/// (enforced by <see cref="MetaHttpPolicy"/>). About 14 queries per bracket.
/// </summary>
public sealed class StratzSource(MetaHttpClient http, string token, ILogger? logger = null)
{
    public static readonly Uri Endpoint = new("https://api.stratz.com/graphql");
    public const int HeroesPerMatchupQuery = 16;
    public const int MaxWeeks = 8;

    private readonly ILogger _log = logger ?? NullLogger.Instance;

    /// <summary>Checks the token with a tiny query; returns the newest game version STRATZ knows (e.g. "7.42").</summary>
    public async Task<string> TestTokenAsync(CancellationToken cancellationToken)
    {
        using var document = await QueryAsync(StratzQueries.GameVersions, cancellationToken).ConfigureAwait(false);
        var versions = document.RootElement.GetProperty("data").TryGetProperty("constants", out var constants)
            && constants.TryGetProperty("gameVersions", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().ToList()
            : [];
        var newest = versions
            .Select(v => (Id: StratzParsers.Int(v, "id") ?? -1, Name: v.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null))
            .Where(v => v.Name is not null)
            .OrderByDescending(v => v.Id)
            .FirstOrDefault();
        return newest.Name ?? throw new StratzException("STRATZ answered, but without a game version list.");
    }

    public async Task<List<MetaDataset>> GetDatasetsAsync(
        HeroCatalog heroes,
        string patch,
        DateTimeOffset? patchDate,
        IReadOnlyList<Bracket> brackets,
        DateTimeOffset fetchedAt,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var heroIds = heroes.Heroes.Select(h => h.Id).ToList();
        var chunks = heroIds.Chunk(HeroesPerMatchupQuery).ToList();
        var steps = brackets.Count * (chunks.Count + 1);
        var done = 0;
        var weeks = WeeksToFetch(patchDate, fetchedAt);
        var datasets = new List<MetaDataset>();

        foreach (var bracket in brackets)
        {
            using (var positions = await QueryAsync(StratzQueries.Positions(bracket, weeks), cancellationToken).ConfigureAwait(false))
            {
                var dataset = new MetaDataset
                {
                    Source = MetaSources.Stratz,
                    Bracket = bracket,
                    Patch = patch,
                    FetchedAt = fetchedAt,
                    MatchupsAreBracketSpecific = bracket != Bracket.All,
                    HasSynergy = true,
                    PositionsAreEstimated = false,
                };
                var byHero = StratzParsers.ParsePositions(positions.RootElement.GetProperty("data"), patchDate);
                progress?.Report(++done / (double)steps);

                var vs = new Dictionary<int, List<MatchupStat>>();
                var with = new Dictionary<int, List<MatchupStat>>();
                foreach (var chunk in chunks)
                {
                    using var matchups = await QueryAsync(StratzQueries.Matchups(chunk, bracket), cancellationToken).ConfigureAwait(false);
                    StratzParsers.ParseMatchups(matchups.RootElement.GetProperty("data"), vs, with);
                    progress?.Report(++done / (double)steps);
                }

                foreach (var hero in heroes.Heroes)
                {
                    var meta = new HeroMeta { HeroId = hero.Id };
                    if (byHero.TryGetValue(hero.Id, out var p))
                    {
                        meta.PositionMatches = p.Matches;
                        meta.PositionWins = p.Wins;
                        meta.Matches = p.Matches.Sum();
                        meta.Wins = p.Wins.Sum();
                    }

                    meta.Vs = Known(vs.GetValueOrDefault(hero.Id), hero.Id, heroes);
                    meta.With = Known(with.GetValueOrDefault(hero.Id), hero.Id, heroes);
                    dataset.Heroes.Add(meta);
                }

                dataset.HeroCount = dataset.Heroes.Count;
                _log.LogInformation(
                    "STRATZ {Bracket}: {Matches} hero-games, {Vs} vs and {With} with pairs",
                    bracket,
                    dataset.Heroes.Sum(h => (long)h.Matches),
                    dataset.Heroes.Sum(h => h.Vs.Count),
                    dataset.Heroes.Sum(h => h.With.Count));
                if (byHero.Count < heroes.Heroes.Count / 2 || dataset.Heroes.Sum(h => h.Vs.Count) == 0)
                {
                    throw new StratzException($"STRATZ returned too little {bracket.DisplayName()} data ({byHero.Count} heroes with position stats).");
                }

                datasets.Add(dataset);
            }
        }

        return datasets;
    }

    /// <summary>Weeks of results to request: those since the patch came out, at least 1 and at most <see cref="MaxWeeks"/>.</summary>
    internal static int WeeksToFetch(DateTimeOffset? patchDate, DateTimeOffset now) =>
        patchDate is { } date ? Math.Clamp((int)Math.Ceiling((now - date).TotalDays / 7) + 1, 1, MaxWeeks) : 2;

    private static List<MatchupStat> Known(List<MatchupStat>? stats, int heroId, HeroCatalog heroes) =>
        (stats ?? []).Where(m => m.HeroId != heroId && heroes.Find(m.HeroId) is not null)
            .GroupBy(m => m.HeroId)
            .Select(g => g.First())
            .OrderBy(m => m.HeroId)
            .ToList();

    private async Task<JsonDocument> QueryAsync(string query, CancellationToken cancellationToken)
    {
        string json;
        try
        {
            json = await http.PostGraphQlAsync(Endpoint, query, token, cancellationToken).ConfigureAwait(false);
        }
        catch (MetaHttpException ex) when (ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new StratzException($"STRATZ did not accept the token ({(int)ex.Status!}). Check it in Settings > Draft data.", ex);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new StratzException("STRATZ sent a response that is not JSON.", ex);
        }

        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            var message = errors[0].TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : "unknown error";
            document.Dispose();
            throw new StratzException($"STRATZ query failed: {message}");
        }

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new StratzException("STRATZ answered without data.");
        }

        return document;
    }
}

/// <summary>The GraphQL queries sent to STRATZ. Values are inlined from integers and fixed enum names only.</summary>
internal static class StratzQueries
{
    public const string GameVersions = "query WatchtowerTokenCheck { constants { gameVersions { id name } } }";

    public static string Positions(Bracket bracket, int weeks)
    {
        var brackets = bracket.StratzRankBrackets();
        var bracketArg = brackets.Count == 0 ? string.Empty : $", bracketIds: [{string.Join(", ", brackets)}]";
        var query = new StringBuilder("query WatchtowerPositions { heroStats {");
        for (var p = 1; p <= MetaDataset.PositionCount; p++)
        {
            query.Append(CultureInfo.InvariantCulture, $" p{p}: winWeek(take: {weeks}, positionIds: [POSITION_{p}]{bracketArg}) {{ heroId week matchCount winCount }}");
        }

        return query.Append(" } }").ToString();
    }

    public static string Matchups(IReadOnlyList<int> heroIds, Bracket bracket)
    {
        var basic = bracket.StratzBasicBracket();
        var bracketArg = basic is null ? string.Empty : $", bracketBasicIds: [{basic}]";
        var ids = string.Join(", ", heroIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));
        return "query WatchtowerMatchups { heroStats { "
            + $"matchUp(heroIds: [{ids}]{bracketArg}, take: 200) "
            + "{ heroId vs { heroId2 matchCount winCount } with { heroId2 matchCount winCount } } } }";
    }
}

internal static class StratzParsers
{
    /// <summary>Sums <c>winWeek</c> rows (aliases p1..p5) per hero and position, keeping weeks of the current patch.</summary>
    public static Dictionary<int, (int[] Matches, int[] Wins)> ParsePositions(JsonElement data, DateTimeOffset? patchDate)
    {
        var result = new Dictionary<int, (int[] Matches, int[] Wins)>();
        if (!data.TryGetProperty("heroStats", out var heroStats) || heroStats.ValueKind != JsonValueKind.Object)
        {
            throw new StratzException("STRATZ answered without hero stats.");
        }

        // A week is kept when it ends after the patch release.
        var cutoff = patchDate?.AddDays(-7);
        for (var p = 1; p <= MetaDataset.PositionCount; p++)
        {
            if (!heroStats.TryGetProperty($"p{p}", out var rows) || rows.ValueKind != JsonValueKind.Array)
            {
                throw new StratzException($"STRATZ answered without position {p} stats.");
            }

            var all = rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).ToList();
            var latest = all.Select(Week).Where(w => w is not null).Max();
            foreach (var row in all)
            {
                var week = Week(row);
                var keep = cutoff is null || week is null || week > cutoff || week == latest;
                if (!keep || Int(row, "heroId") is not { } heroId || heroId <= 0)
                {
                    continue;
                }

                var matches = Math.Max(0, Int(row, "matchCount") ?? 0);
                var wins = Math.Clamp(Int(row, "winCount") ?? 0, 0, matches);
                if (!result.TryGetValue(heroId, out var totals))
                {
                    totals = (new int[MetaDataset.PositionCount], new int[MetaDataset.PositionCount]);
                    result[heroId] = totals;
                }

                totals.Matches[p - 1] += matches;
                totals.Wins[p - 1] += wins;
            }
        }

        return result;
    }

    /// <summary>Reads <c>matchUp</c> rows into vs/with lists keyed by hero.</summary>
    public static void ParseMatchups(JsonElement data, Dictionary<int, List<MatchupStat>> vs, Dictionary<int, List<MatchupStat>> with)
    {
        if (!data.TryGetProperty("heroStats", out var heroStats) || !heroStats.TryGetProperty("matchUp", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            throw new StratzException("STRATZ answered without matchups.");
        }

        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Int(row, "heroId") is not { } heroId || heroId <= 0)
            {
                continue;
            }

            Read(row, "vs", heroId, vs);
            Read(row, "with", heroId, with);
        }

        static void Read(JsonElement row, string name, int heroId, Dictionary<int, List<MatchupStat>> target)
        {
            if (!row.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            if (!target.TryGetValue(heroId, out var stats))
            {
                stats = [];
                target[heroId] = stats;
            }

            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || Int(item, "heroId2") is not { } other || other <= 0 || other == heroId)
                {
                    continue;
                }

                var matches = Math.Max(0, Int(item, "matchCount") ?? 0);
                if (matches > 0)
                {
                    stats.Add(new MatchupStat(other, matches, Math.Clamp(Int(item, "winCount") ?? 0, 0, matches)));
                }
            }
        }
    }

    internal static int? Int(JsonElement item, string name) => OpenDotaParsers.Int(item, name);

    private static DateTimeOffset? Week(JsonElement row)
    {
        if (!row.TryGetProperty("week", out var week))
        {
            return null;
        }

        return week.ValueKind switch
        {
            JsonValueKind.Number when week.TryGetInt64(out var n) => n > 100_000_000_000 ? DateTimeOffset.FromUnixTimeMilliseconds(n) : DateTimeOffset.FromUnixTimeSeconds(n),
            JsonValueKind.String when DateTimeOffset.TryParse(week.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) => d,
            _ => null,
        };
    }
}

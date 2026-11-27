using System.Globalization;
using System.Text.Json;

namespace Watchtower.Draft.Data.Sources;

/// <summary>Tolerant parsers for the OpenDota responses Watchtower uses. Unknown fields are ignored.</summary>
internal static class OpenDotaParsers
{
    /// <summary><c>/api/constants/heroes</c>: an object keyed by hero id.</summary>
    public static List<HeroDefinition> ParseHeroes(string json)
    {
        using var document = JsonDocument.Parse(json);
        var heroes = new List<HeroDefinition>();
        var items = document.RootElement.ValueKind switch
        {
            JsonValueKind.Object => document.RootElement.EnumerateObject().Select(p => p.Value).ToList(),
            JsonValueKind.Array => document.RootElement.EnumerateArray().ToList(),
            _ => throw new JsonException("The hero list is not an object."),
        };

        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.Object || Int(item, "id") is not { } id || id <= 0 || Str(item, "name") is not { } npc)
            {
                continue;
            }

            var shortName = npc.StartsWith(HeroDefinition.NpcPrefix, StringComparison.Ordinal) ? npc[HeroDefinition.NpcPrefix.Length..] : npc;
            if (!HeroDefinition.IsValidShortName(shortName))
            {
                continue; // never let API data become an unexpected file name or URL
            }

            var icon = Str(item, "img")?.Split('?')[0];
            heroes.Add(new HeroDefinition
            {
                Id = id,
                NpcName = HeroDefinition.NpcPrefix + shortName,
                ShortName = shortName,
                DisplayName = Str(item, "localized_name") is { Length: > 0 } display ? display : shortName,
                PrimaryAttribute = Str(item, "primary_attr") ?? string.Empty,
                Roles = item.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array
                    ? roles.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.String).Select(r => r.GetString()!).ToList()
                    : [],
                IconPath = icon is { Length: > 0 } && icon.StartsWith('/') ? icon : null,
            });
        }

        return heroes.OrderBy(h => h.Id).ToList();
    }

    /// <summary><c>/api/constants/patch</c>: the newest patch (name and release date).</summary>
    public static (string Name, DateTimeOffset? Date)? ParseLatestPatch(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        (string Name, DateTimeOffset? Date, int Id)? best = null;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Str(item, "name") is not { Length: > 0 } name)
            {
                continue;
            }

            var id = Int(item, "id") ?? -1;
            DateTimeOffset? date = Str(item, "date") is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
            if (best is null || id > best.Value.Id)
            {
                best = (name, date, id);
            }
        }

        return best is { } b ? (b.Name, b.Date) : null;
    }

    /// <summary><c>/api/heroStats</c>: per hero, picks and wins for each medal (1..8) and for all public matches.</summary>
    public static Dictionary<int, HeroStatsRow> ParseHeroStats(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Hero stats are not a list.");
        }

        var rows = new Dictionary<int, HeroStatsRow>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Int(item, "id") is not { } id || id <= 0)
            {
                continue;
            }

            var picks = new int[9];
            var wins = new int[9];
            for (var medal = 1; medal <= 8; medal++)
            {
                picks[medal] = Math.Max(0, Int(item, $"{medal}_pick") ?? 0);
                wins[medal] = Math.Clamp(Int(item, $"{medal}_win") ?? 0, 0, picks[medal]);
            }

            var pubPicks = Math.Max(0, Int(item, "pub_pick") ?? picks.Sum());
            var pubWins = Math.Clamp(Int(item, "pub_win") ?? wins.Sum(), 0, pubPicks);
            rows[id] = new HeroStatsRow(id, picks, wins, pubPicks, pubWins);
        }

        return rows;
    }

    /// <summary><c>/api/heroes/{id}/matchups</c>: the hero's games and wins against each other hero.</summary>
    public static List<MatchupStat> ParseMatchups(string json, int heroId)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Matchups are not a list.");
        }

        var result = new Dictionary<int, MatchupStat>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Int(item, "hero_id") is not { } other || other <= 0 || other == heroId)
            {
                continue;
            }

            var games = Math.Max(0, Int(item, "games_played") ?? 0);
            var wins = Math.Clamp(Int(item, "wins") ?? 0, 0, games);
            if (games > 0)
            {
                result[other] = new MatchupStat(other, games, wins);
            }
        }

        return result.Values.OrderBy(m => m.HeroId).ToList();
    }

    /// <summary><c>/api/scenarios/laneRoles?hero_id=X</c>: games and wins per lane role (1 safe, 2 mid, 3 off, 4 jungle), summed over game lengths.</summary>
    public static LaneTotals ParseLaneRoles(string json, int heroId)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Lane roles are not a list.");
        }

        var games = new long[5];
        var wins = new long[5];
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Int(item, "hero_id") != heroId || Int(item, "lane_role") is not { } lane || lane is < 1 or > 4)
            {
                continue;
            }

            var g = Math.Max(0, Int(item, "games") ?? 0);
            games[lane] += g;
            wins[lane] += Math.Clamp(Int(item, "wins") ?? 0, 0, g);
        }

        return new LaneTotals(games, wins);
    }

    /// <summary><c>/api/benchmarks?hero_id=X</c>: the median (50th percentile) gold per minute, or null.</summary>
    public static double? ParseMedianGpm(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object
            || !result.TryGetProperty("gold_per_min", out var gpm) || gpm.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var points = gpm.EnumerateArray()
            .Where(p => p.ValueKind == JsonValueKind.Object
                && p.TryGetProperty("percentile", out var q) && q.ValueKind == JsonValueKind.Number
                && p.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number)
            .Select(p => (Percentile: p.GetProperty("percentile").GetDouble(), Value: p.GetProperty("value").GetDouble()))
            .OrderBy(p => Math.Abs(p.Percentile - 0.5))
            .ToList();
        return points.Count > 0 && Math.Abs(points[0].Percentile - 0.5) <= 0.1 && points[0].Value > 0 ? points[0].Value : null;
    }

    private static string? Str(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Reads an integer that OpenDota may send as a number or a string.</summary>
    internal static int? Int(JsonElement item, string name)
    {
        if (!item.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var n) => (int)Math.Clamp(n, int.MinValue, int.MaxValue),
            JsonValueKind.Number => (int)Math.Clamp(value.GetDouble(), int.MinValue, int.MaxValue),
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) => (int)Math.Clamp(s, int.MinValue, int.MaxValue),
            _ => null,
        };
    }
}

/// <summary>One hero's OpenDota stats row. Arrays are indexed by medal 1..8 (index 0 unused).</summary>
internal sealed record HeroStatsRow(int HeroId, int[] MedalPicks, int[] MedalWins, int PublicPicks, int PublicWins)
{
    public (int Matches, int Wins) For(Bracket bracket)
    {
        var medals = bracket.OpenDotaMedals();
        return medals.Count == 0
            ? (PublicPicks, PublicWins)
            : (medals.Sum(m => MedalPicks[m]), medals.Sum(m => MedalWins[m]));
    }
}

/// <summary>Games and wins per OpenDota lane role (index 1 safe, 2 mid, 3 off, 4 jungle; 0 unused).</summary>
internal sealed record LaneTotals(long[] Games, long[] Wins)
{
    public static LaneTotals Empty { get; } = new(new long[5], new long[5]);

    public long Total => Games.Sum();
}

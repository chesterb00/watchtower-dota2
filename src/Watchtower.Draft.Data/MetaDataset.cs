using System.Text.Json;
using System.Text.Json.Serialization;

namespace Watchtower.Draft.Data;

/// <summary>
/// Aggregate hero statistics for one bracket and patch: win rates overall and per position, plus how each
/// hero does against (vs) and alongside (with) every other hero. Public, anonymous match aggregates only.
/// Cached as <c>cache/meta/&lt;patch&gt;/&lt;bracket&gt;.json</c>.
/// </summary>
public sealed class MetaDataset
{
    public const int CurrentFormatVersion = 1;
    public const int PositionCount = 5;

    public int FormatVersion { get; set; } = CurrentFormatVersion;

    /// <summary><see cref="MetaSources.Stratz"/> or <see cref="MetaSources.OpenDota"/>.</summary>
    public string Source { get; set; } = string.Empty;

    public Bracket Bracket { get; set; }

    /// <summary>Patch name, e.g. "7.42".</summary>
    public string Patch { get; set; } = string.Empty;

    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>False when vs/with numbers come from all brackets (OpenDota): weight them down.</summary>
    public bool MatchupsAreBracketSpecific { get; set; }

    /// <summary>False when there are no "with" (ally synergy) numbers (OpenDota).</summary>
    public bool HasSynergy { get; set; }

    /// <summary>True when per-position numbers are estimated from lanes and hero roles (OpenDota).</summary>
    public bool PositionsAreEstimated { get; set; }

    /// <summary>Number of heroes, also stored in the header so status reads need not parse everything.</summary>
    public int HeroCount { get; set; }

    public List<HeroMeta> Heroes { get; set; } = [];

    public HeroMeta? Find(int heroId) => Heroes.Find(h => h.HeroId == heroId);

    /// <summary>Checks the dataset is complete enough to use; returns null when it is, otherwise the problem.</summary>
    public string? Validate(int minimumHeroes)
    {
        if (FormatVersion != CurrentFormatVersion)
        {
            return $"unsupported format version {FormatVersion}";
        }

        if (string.IsNullOrWhiteSpace(Source) || string.IsNullOrWhiteSpace(Patch))
        {
            return "source or patch is missing";
        }

        if (Heroes.Count < minimumHeroes)
        {
            return $"only {Heroes.Count} heroes (expected at least {minimumHeroes})";
        }

        if (Heroes.Select(h => h.HeroId).Distinct().Count() != Heroes.Count)
        {
            return "duplicate heroes";
        }

        var withMatches = 0;
        foreach (var hero in Heroes)
        {
            if (hero.HeroId <= 0 || hero.Matches < 0 || hero.Wins < 0 || hero.Wins > hero.Matches)
            {
                return $"hero {hero.HeroId} has impossible totals";
            }

            if (hero.PositionMatches.Length != PositionCount || hero.PositionWins.Length != PositionCount)
            {
                return $"hero {hero.HeroId} does not have {PositionCount} positions";
            }

            for (var p = 0; p < PositionCount; p++)
            {
                if (hero.PositionMatches[p] < 0 || hero.PositionWins[p] < 0 || hero.PositionWins[p] > hero.PositionMatches[p])
                {
                    return $"hero {hero.HeroId} has impossible position {p + 1} numbers";
                }
            }

            if (hero.Vs.Concat(hero.With).Any(m => m.HeroId == hero.HeroId || m.Matches < 0 || m.Wins < 0 || m.Wins > m.Matches))
            {
                return $"hero {hero.HeroId} has impossible matchup numbers";
            }

            withMatches += hero.With.Count;
        }

        if (Heroes.Sum(h => (long)h.Matches) == 0)
        {
            return "no matches at all";
        }

        if (Heroes.Sum(h => h.Vs.Count) == 0)
        {
            return "no matchups at all";
        }

        return HasSynergy && withMatches == 0 ? "synergy flagged but missing" : null;
    }
}

public sealed class HeroMeta
{
    public int HeroId { get; set; }

    public int Matches { get; set; }

    public int Wins { get; set; }

    /// <summary>Matches per position (index 0 = position 1 ... 4 = position 5).</summary>
    public int[] PositionMatches { get; set; } = new int[MetaDataset.PositionCount];

    public int[] PositionWins { get; set; } = new int[MetaDataset.PositionCount];

    /// <summary>This hero's results against each enemy hero.</summary>
    public List<MatchupStat> Vs { get; set; } = [];

    /// <summary>This hero's results alongside each allied hero.</summary>
    public List<MatchupStat> With { get; set; } = [];

    [JsonIgnore]
    public double WinRate => Matches == 0 ? 0 : (double)Wins / Matches;
}

/// <summary>Results of the owning hero against or with <see cref="HeroId"/>. Stored compactly as <c>[heroId, matches, wins]</c>.</summary>
[JsonConverter(typeof(MatchupStatConverter))]
public readonly record struct MatchupStat(int HeroId, int Matches, int Wins);

internal sealed class MatchupStatConverter : JsonConverter<MatchupStat>
{
    public override MatchupStat Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("A matchup must be [heroId, matches, wins].");
        }

        Span<int> values = stackalloc int[3];
        var count = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.Number || count == 3)
            {
                throw new JsonException("A matchup must be [heroId, matches, wins].");
            }

            values[count++] = reader.GetInt32();
        }

        return count == 3 ? new MatchupStat(values[0], values[1], values[2]) : throw new JsonException("A matchup must be [heroId, matches, wins].");
    }

    public override void Write(Utf8JsonWriter writer, MatchupStat value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(value.HeroId);
        writer.WriteNumberValue(value.Matches);
        writer.WriteNumberValue(value.Wins);
        writer.WriteEndArray();
    }
}

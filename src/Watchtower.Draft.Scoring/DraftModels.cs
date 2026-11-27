namespace Watchtower.Draft.Scoring;

/// <summary>The positions of a Dota team, 1 (safe lane carry) to 5 (hard support).</summary>
public static class Positions
{
    public const int Count = 5;

    public static IReadOnlyList<int> All { get; } = [1, 2, 3, 4, 5];

    public static string Name(int position) => position switch
    {
        1 => "Safe lane",
        2 => "Mid",
        3 => "Off lane",
        4 => "Soft support",
        5 => "Hard support",
        _ => $"Position {position}",
    };
}

/// <summary>What is known about the draft: heroes shown on the draft screen only.</summary>
public sealed record DraftState
{
    public IReadOnlyList<int> Allies { get; init; } = [];

    public IReadOnlyList<int> Enemies { get; init; } = [];

    public IReadOnlyCollection<int> Bans { get; init; } = [];

    public static DraftState Empty { get; } = new();
}

/// <summary>Tuning of the score. Defaults follow docs/PLAN.md (Scoring).</summary>
public sealed record ScoringOptions
{
    /// <summary>Suggestions per position (the overlay shows 3-5).</summary>
    public int SuggestionsPerPosition { get; init; } = 5;

    /// <summary>Shrinkage strength k in n / (n + k): a sample of k games counts half.</summary>
    public double ShrinkK { get; init; } = 400;

    /// <summary>Weight of ally synergy relative to enemy matchups.</summary>
    public double SynergyWeight { get; init; } = 0.6;

    /// <summary>
    /// Weight of matchups when they come from a different sample than the win rates (OpenDota: a smaller,
    /// higher-level parsed-match sample, typically 30-80 games per pair, so shrinkage already removes most of it).
    /// </summary>
    public double SeparateSampleMatchupWeight { get; init; } = 0.6;

    /// <summary>Weight of the blind-pick risk (expected loss to enemy heroes not revealed yet).</summary>
    public double BlindRiskWeight { get; init; } = 0.5;

    /// <summary>A hero is suggested for a position only if at least this share of its games are played there.</summary>
    public double MinPositionShare { get; init; } = 0.10;

    /// <summary>And only with at least this many games there.</summary>
    public int MinPositionMatches { get; init; } = 30;

    /// <summary>Bonus for a favorite of the position, in log-odds (0.04 ≈ +1 percentage point).</summary>
    public double FavoriteBonus { get; init; } = 0.04;

    /// <summary>Favorite heroes per position (1-5 → hero ids).</summary>
    public IReadOnlyDictionary<int, IReadOnlySet<int>> Favorites { get; init; } = new Dictionary<int, IReadOnlySet<int>>();

    /// <summary>Smallest single-enemy advantage named in a badge, in percentage points.</summary>
    public double BadgeThresholdPoints { get; init; } = 0.5;

    public bool IsFavorite(int heroId, int position) =>
        Favorites.TryGetValue(position, out var heroes) && heroes.Contains(heroId);

    /// <summary>
    /// Favorites as stored in settings.json ("1".."5" → hero names), resolved against the hero list.
    /// Unknown names are skipped.
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlySet<int>> FavoritesFrom(
        IReadOnlyDictionary<string, List<string>>? byPosition,
        Watchtower.Draft.Data.HeroCatalog catalog)
    {
        var result = new Dictionary<int, IReadOnlySet<int>>();
        if (byPosition is null)
        {
            return result;
        }

        foreach (var (key, names) in byPosition)
        {
            if (int.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var position)
                && position is >= 1 and <= Positions.Count)
            {
                result[position] = names.Select(catalog.Resolve).OfType<Watchtower.Draft.Data.HeroDefinition>().Select(h => h.Id).ToHashSet();
            }
        }

        return result;
    }
}

/// <summary>How a suggestion's score is made up (log-odds).</summary>
public readonly record struct ScoreParts(double Meta, double Counter, double Synergy, double Favorite, double BlindRisk)
{
    public double Total => Meta + Counter + Synergy + Favorite - BlindRisk;
}

/// <summary>A hero's effect against one enemy or with one ally, for badges and tooltips.</summary>
public readonly record struct HeroEffect(int HeroId, double Logit)
{
    /// <summary>The effect in percentage points around 50 % (e.g. +3.4).</summary>
    public double Points => LogOdds.PercentagePoints(Logit);
}

public sealed record Suggestion
{
    public required int HeroId { get; init; }

    public required string HeroName { get; init; }

    public required int Position { get; init; }

    public required ScoreParts Parts { get; init; }

    public double Score => Parts.Total;

    /// <summary>The hero's raw win rate at this position in the dataset.</summary>
    public required double PositionWinRate { get; init; }

    public required long PositionMatches { get; init; }

    /// <summary>Estimated win chance from meta, counters and synergy (no favorite bonus, no risk).</summary>
    public double EstimatedWinRate => LogOdds.Sigmoid(Parts.Meta + Parts.Counter + Parts.Synergy);

    /// <summary>Advantages against each revealed enemy, best first.</summary>
    public required IReadOnlyList<HeroEffect> VersusEnemies { get; init; }

    /// <summary>Synergy with each ally, best first.</summary>
    public required IReadOnlyList<HeroEffect> WithAllies { get; init; }

    public required bool IsFavorite { get; init; }

    /// <summary>True when matchups or synergy rest on little or indirect data.</summary>
    public required bool LowConfidence { get; init; }

    /// <summary>Short reason, e.g. "+3.4% vs Axe, Huskar" or "Safe blind pick · 53.2% WR".</summary>
    public required string Badge { get; init; }
}

public sealed record PositionSuggestions
{
    public required int Position { get; init; }

    /// <summary>The ally hero assumed to play this position, if any.</summary>
    public int? AllyHeroId { get; init; }

    public bool IsOpen => AllyHeroId is null;

    public required IReadOnlyList<Suggestion> Suggestions { get; init; }
}

public sealed record DraftSuggestions
{
    public required IReadOnlyList<PositionSuggestions> Positions { get; init; }

    /// <summary>Ally hero → assumed position.</summary>
    public required IReadOnlyDictionary<int, int> AllyPositions { get; init; }

    /// <summary>No enemy hero is revealed yet: suggestions are safe blind picks.</summary>
    public required bool IsBlind { get; init; }

    /// <summary>The draft as used (unknown, duplicate and conflicting heroes removed).</summary>
    public required DraftState Draft { get; init; }

    public PositionSuggestions For(int position) => Positions[position - 1];
}

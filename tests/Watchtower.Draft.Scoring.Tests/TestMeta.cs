using Watchtower.Draft.Data;

namespace Watchtower.Draft.Scoring.Tests;

/// <summary>
/// Builds small, readable datasets: named heroes with position games and win rates, neutral (50 %)
/// matchups between everyone by default, and explicit overrides.
/// </summary>
internal sealed class TestMeta
{
    private readonly List<HeroDefinition> _heroes = [];
    private readonly Dictionary<int, (int[] Matches, double[] WinRates)> _positions = [];
    private readonly Dictionary<(int, int), (int Matches, int Wins)> _vs = [];
    private readonly Dictionary<(int, int), (int Matches, int Wins)> _with = [];

    public string Source { get; set; } = MetaSources.Stratz;

    /// <summary>Games for every pair not set explicitly (at 50 %).</summary>
    public int NeutralPairMatches { get; set; } = 2000;

    public bool WithSynergy { get; set; } = true;

    /// <summary>Adds a hero. <paramref name="games"/> per position 1-5; <paramref name="winRate"/> at every position.</summary>
    public TestMeta Hero(int id, string name, int[] games, double winRate = 0.5, string[]? roles = null)
    {
        _heroes.Add(new HeroDefinition
        {
            Id = id,
            NpcName = "npc_dota_hero_" + Short(name),
            ShortName = Short(name),
            DisplayName = name,
            Roles = roles ?? [],
        });
        _positions[id] = (games, Enumerable.Repeat(winRate, 5).ToArray());
        return this;
    }

    public TestMeta PositionWinRate(int id, int position, double winRate)
    {
        _positions[id].WinRates[position - 1] = winRate;
        return this;
    }

    /// <summary>Sets <paramref name="a"/>'s results against <paramref name="b"/> (and the mirror).</summary>
    public TestMeta Vs(int a, int b, int matches, double aWinRate)
    {
        var wins = (int)Math.Round(matches * aWinRate);
        _vs[(a, b)] = (matches, wins);
        _vs[(b, a)] = (matches, matches - wins);
        return this;
    }

    public TestMeta With(int a, int b, int matches, double winRate)
    {
        var wins = (int)Math.Round(matches * winRate);
        _with[(a, b)] = (matches, wins);
        _with[(b, a)] = (matches, wins);
        return this;
    }

    public HeroCatalog Catalog() => new() { Heroes = [.. _heroes] };

    public MetaDataset Dataset()
    {
        var dataset = new MetaDataset
        {
            Source = Source,
            Bracket = Bracket.DivineImmortal,
            Patch = "7.42",
            FetchedAt = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero),
            MatchupsAreBracketSpecific = Source == MetaSources.Stratz,
            HasSynergy = WithSynergy,
            PositionsAreEstimated = Source == MetaSources.OpenDota,
        };

        foreach (var hero in _heroes)
        {
            var (games, rates) = _positions[hero.Id];
            var meta = new HeroMeta { HeroId = hero.Id };
            for (var p = 0; p < 5; p++)
            {
                meta.PositionMatches[p] = games[p];
                meta.PositionWins[p] = (int)Math.Round(games[p] * rates[p]);
            }

            meta.Matches = meta.PositionMatches.Sum();
            meta.Wins = meta.PositionWins.Sum();
            foreach (var other in _heroes.Where(o => o.Id != hero.Id))
            {
                var vs = _vs.TryGetValue((hero.Id, other.Id), out var v) ? v : (NeutralPairMatches, NeutralPairMatches / 2);
                meta.Vs.Add(new MatchupStat(other.Id, vs.Item1, vs.Item2));
                if (WithSynergy)
                {
                    var with = _with.TryGetValue((hero.Id, other.Id), out var w) ? w : (NeutralPairMatches, NeutralPairMatches / 2);
                    meta.With.Add(new MatchupStat(other.Id, with.Item1, with.Item2));
                }
            }

            dataset.Heroes.Add(meta);
        }

        dataset.HeroCount = dataset.Heroes.Count;
        return dataset;
    }

    public DraftScorer Scorer(ScoringOptions? options = null) => new(ScoringModel.Build(Dataset(), Catalog(), options));

    private static string Short(string name) => new(name.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').Select(c => c == ' ' ? '_' : c).ToArray());

    public static int[] Core1 => [9000, 500, 500, 0, 0];

    public static int[] Mid => [500, 9000, 500, 0, 0];

    public static int[] Off => [300, 300, 9000, 400, 0];

    public static int[] Soft => [0, 0, 400, 9000, 600];

    public static int[] Hard => [0, 0, 0, 1000, 9000];

    /// <summary>
    /// A 127-hero world with hidden strengths, role-based positions, strength-driven matchups (with
    /// noise) and random synergy, like a real STRATZ dataset. Deterministic for a seed.
    /// </summary>
    public static (MetaDataset Dataset, HeroCatalog Catalog) World(int seed = 7, int heroes = 127, string source = MetaSources.Stratz)
    {
        var random = new Random(seed);
        var meta = new TestMeta { Source = source, NeutralPairMatches = 0 };
        var strength = new Dictionary<int, double>();
        int[][] profiles = [Core1, Mid, Off, Soft, Hard];
        for (var i = 1; i <= heroes; i++)
        {
            var id = i + (i / 25); // id gaps like the real list
            strength[id] = (random.NextDouble() - 0.5) * 0.3;
            var profile = profiles[random.Next(profiles.Length)].Select(g => (int)(g * (0.5 + random.NextDouble()))).ToArray();
            meta.Hero(id, $"Hero {id:000}", profile, 0.5 + (strength[id] / 4) + ((random.NextDouble() - 0.5) * 0.02));
        }

        var ids = strength.Keys.ToList();
        foreach (var a in ids)
        {
            foreach (var b in ids.Where(b => b > a))
            {
                var games = 500 + random.Next(4000);
                var chance = 1 / (1 + Math.Exp(-(strength[a] - strength[b] + ((random.NextDouble() - 0.5) * 0.3))));
                meta.Vs(a, b, games, chance);
                meta.With(a, b, games / 2, 0.5 + ((random.NextDouble() - 0.5) * 0.12));
            }
        }

        return (meta.Dataset(), meta.Catalog());
    }
}

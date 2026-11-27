using Watchtower.Draft.Data;

namespace Watchtower.Draft.Scoring;

/// <summary>
/// A dataset turned into dense arrays for fast scoring, built once per dataset (about a millisecond).
/// All values are log-odds effects, already shrunk toward 0 by n / (n + k):
/// <list type="bullet">
///   <item><b>Meta(h, p)</b> = logit(position win rate) · shrink. Relative to 50 %.</item>
///   <item><b>Adv(h, e)</b> = [logit(h's win rate vs e) − (logit(base h) − logit(base e))] · shrink, where a
///   hero's base is its average win rate <em>in the matchup sample</em>, leaving out the pair itself (so the
///   pair is not counted twice). That also cancels out a sample that differs from the win rates
///   (OpenDota), which is additionally weighted down.</item>
///   <item><b>Syn(h, a)</b> = [logit(win rate of h with a) − (logit(base h) + logit(base a))] · shrink, with
///   leave-one-out bases from the synergy sample.</item>
/// </list>
/// </summary>
public sealed class ScoringModel
{
    private readonly Dictionary<int, int> _indexOf;

    private ScoringModel(
        MetaDataset dataset,
        HeroCatalog? catalog,
        ScoringOptions options,
        int[] heroIds,
        string[] names)
    {
        Dataset = dataset;
        Catalog = catalog;
        Options = options;
        HeroIds = heroIds;
        Names = names;
        Count = heroIds.Length;
        _indexOf = new Dictionary<int, int>(Count);
        for (var i = 0; i < Count; i++)
        {
            _indexOf[heroIds[i]] = i;
        }

        Meta = new double[Count * Positions.Count];
        Share = new double[Count * Positions.Count];
        PositionMatches = new long[Count * Positions.Count];
        PositionWinRate = new double[Count * Positions.Count];
        PickRate = new double[Count];
        Advantage = new float[Count * Count];
        AdvantageMatches = new int[Count * Count];
        Synergy = new float[Count * Count];
        SynergyMatches = new int[Count * Count];
    }

    public MetaDataset Dataset { get; }

    public HeroCatalog? Catalog { get; }

    /// <summary>Options the model was built with (shrinkage and matchup weight are baked in).</summary>
    public ScoringOptions Options { get; }

    public int Count { get; }

    /// <summary>True when matchups come from a different sample than the win rates (OpenDota).</summary>
    public bool MatchupsFromSeparateSample { get; private init; }

    public bool HasSynergy { get; private init; }

    internal int[] HeroIds { get; }

    internal string[] Names { get; }

    internal double[] Meta { get; }

    internal double[] Share { get; }

    internal long[] PositionMatches { get; }

    internal double[] PositionWinRate { get; }

    internal double[] PickRate { get; }

    /// <summary>[i * Count + j]: hero i against hero j (weighted).</summary>
    internal float[] Advantage { get; }

    internal int[] AdvantageMatches { get; }

    /// <summary>[i * Count + j]: hero i with hero j (unweighted; the synergy weight is applied when scoring).</summary>
    internal float[] Synergy { get; }

    internal int[] SynergyMatches { get; }

    public static ScoringModel Build(MetaDataset dataset, HeroCatalog? catalog = null, ScoringOptions? options = null)
    {
        options ??= new ScoringOptions();
        var heroes = dataset.Heroes
            .Where(h => h.HeroId > 0 && (catalog is null || catalog.Find(h.HeroId) is not null))
            .GroupBy(h => h.HeroId)
            .Select(g => g.First())
            .OrderBy(h => h.HeroId)
            .ToList();
        var ids = heroes.Select(h => h.HeroId).ToArray();
        var names = ids.Select(id => catalog?.Find(id)?.DisplayName ?? $"Hero {id}").ToArray();
        var separate = dataset.Source == MetaSources.OpenDota;
        var model = new ScoringModel(dataset, catalog, options, ids, names)
        {
            MatchupsFromSeparateSample = separate,
            HasSynergy = dataset.HasSynergy && heroes.Any(h => h.With.Count > 0),
        };

        model.FillPositions(heroes, options.ShrinkK);
        model.FillMatchups(heroes, options.ShrinkK, separate ? options.SeparateSampleMatchupWeight : 1.0);
        if (model.HasSynergy)
        {
            model.FillSynergy(heroes, options.ShrinkK);
        }

        return model;
    }

    public bool Contains(int heroId) => _indexOf.ContainsKey(heroId);

    public string NameOf(int heroId) =>
        _indexOf.TryGetValue(heroId, out var i) ? Names[i] : Catalog?.Find(heroId)?.DisplayName ?? $"Hero {heroId}";

    /// <summary>Share of the hero's games played at a position (1-5); 0 for unknown heroes.</summary>
    public double PositionShare(int heroId, int position) =>
        _indexOf.TryGetValue(heroId, out var i) ? Share[(i * Positions.Count) + position - 1] : 0;

    /// <summary>Weighted advantage of <paramref name="heroId"/> against <paramref name="enemyId"/> in log-odds.</summary>
    public double AdvantageOf(int heroId, int enemyId) =>
        _indexOf.TryGetValue(heroId, out var i) && _indexOf.TryGetValue(enemyId, out var j) ? Advantage[(i * Count) + j] : 0;

    public double SynergyOf(int heroId, int allyId) =>
        _indexOf.TryGetValue(heroId, out var i) && _indexOf.TryGetValue(allyId, out var j) ? Synergy[(i * Count) + j] : 0;

    internal bool TryIndex(int heroId, out int index) => _indexOf.TryGetValue(heroId, out index);

    private void FillPositions(List<HeroMeta> heroes, double k)
    {
        double totalMatches = heroes.Sum(h => (long)h.Matches);
        for (var i = 0; i < Count; i++)
        {
            var hero = heroes[i];
            PickRate[i] = totalMatches <= 0 ? 1.0 / Count : hero.Matches / totalMatches;
            long positionTotal = hero.PositionMatches.Sum(m => (long)m);
            for (var p = 0; p < Positions.Count; p++)
            {
                var cell = (i * Positions.Count) + p;
                long n = hero.PositionMatches[p];
                long w = hero.PositionWins[p];
                PositionMatches[cell] = n;
                PositionWinRate[cell] = n == 0 ? 0 : (double)w / n;
                Share[cell] = positionTotal == 0 ? 0 : (double)n / positionTotal;
                Meta[cell] = LogOdds.Logit(LogOdds.SmoothedRate(w, n)) * LogOdds.Shrink(n, k);
            }
        }
    }

    private void FillMatchups(List<HeroMeta> heroes, double k, double weight)
    {
        var (matches, wins) = PairCounts(heroes, h => h.Vs, mirrorWins: true);
        var (totalMatches, totalWins) = Totals(matches, wins);
        for (var i = 0; i < Count; i++)
        {
            for (var j = 0; j < Count; j++)
            {
                var cell = (i * Count) + j;
                var n = matches[cell];
                AdvantageMatches[cell] = n;
                if (n > 0)
                {
                    var mirror = (j * Count) + i;
                    var observed = LogOdds.Logit(LogOdds.SmoothedRate(wins[cell], n));
                    var expected = LeaveOneOut(totalWins[i] - wins[cell], totalMatches[i] - n)
                        - LeaveOneOut(totalWins[j] - wins[mirror], totalMatches[j] - matches[mirror]);
                    Advantage[cell] = (float)((observed - expected) * LogOdds.Shrink(n, k) * weight);
                }
            }
        }
    }

    private void FillSynergy(List<HeroMeta> heroes, double k)
    {
        var (matches, wins) = PairCounts(heroes, h => h.With, mirrorWins: false);
        var (totalMatches, totalWins) = Totals(matches, wins);
        for (var i = 0; i < Count; i++)
        {
            for (var j = 0; j < Count; j++)
            {
                var cell = (i * Count) + j;
                var n = matches[cell];
                SynergyMatches[cell] = n;
                if (n > 0)
                {
                    var mirror = (j * Count) + i;
                    var observed = LogOdds.Logit(LogOdds.SmoothedRate(wins[cell], n));
                    var expected = LeaveOneOut(totalWins[i] - wins[cell], totalMatches[i] - n)
                        + LeaveOneOut(totalWins[j] - wins[mirror], totalMatches[j] - matches[mirror]);
                    Synergy[cell] = (float)((observed - expected) * LogOdds.Shrink(n, k));
                }
            }
        }
    }

    /// <summary>
    /// Pair counts as dense arrays. A pair missing in one direction is taken from the other: for "vs" the
    /// wins flip (h beat e = e lost to h), for "with" they are shared.
    /// </summary>
    private (int[] Matches, int[] Wins) PairCounts(List<HeroMeta> heroes, Func<HeroMeta, List<MatchupStat>> rows, bool mirrorWins)
    {
        var matches = new int[Count * Count];
        var wins = new int[Count * Count];
        for (var i = 0; i < Count; i++)
        {
            foreach (var stat in rows(heroes[i]))
            {
                if (_indexOf.TryGetValue(stat.HeroId, out var j) && j != i && stat.Matches > 0)
                {
                    matches[(i * Count) + j] = stat.Matches;
                    wins[(i * Count) + j] = Math.Clamp(stat.Wins, 0, stat.Matches);
                }
            }
        }

        for (var i = 0; i < Count; i++)
        {
            for (var j = 0; j < Count; j++)
            {
                var cell = (i * Count) + j;
                var mirror = (j * Count) + i;
                if (matches[cell] == 0 && matches[mirror] > 0)
                {
                    matches[cell] = matches[mirror];
                    wins[cell] = mirrorWins ? matches[mirror] - wins[mirror] : wins[mirror];
                }
            }
        }

        return (matches, wins);
    }

    /// <summary>Each hero's games and wins over all its pair rows.</summary>
    private (long[] Matches, long[] Wins) Totals(int[] matches, int[] wins)
    {
        var totalMatches = new long[Count];
        var totalWins = new long[Count];
        for (var i = 0; i < Count; i++)
        {
            for (var j = 0; j < Count; j++)
            {
                totalMatches[i] += matches[(i * Count) + j];
                totalWins[i] += wins[(i * Count) + j];
            }
        }

        return (totalMatches, totalWins);
    }

    /// <summary>A hero's base in log-odds from its other pairs (50 % when there are none).</summary>
    private static double LeaveOneOut(long wins, long matches) =>
        matches <= 0 ? 0 : LogOdds.Logit(LogOdds.SmoothedRate(wins, matches));
}

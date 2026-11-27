namespace Watchtower.Draft.Scoring;

/// <summary>
/// Ranks heroes for each of the five positions:
/// <code>
/// score(h, p) = Meta(h, p) + Σ_enemy Adv(h, e) + 0.6 · Σ_ally Syn(h, a) + Fav(h, p) − BlindRisk(h)
/// </code>
/// BlindRisk(h) = weight · (enemy heroes still to come) · Σ_e q(e) · max(0, −Adv(h, e)), over heroes still
/// available, with q = pick rate. It is how badly h can expect to be countered by what the enemy has yet
/// to pick. Heroes that are picked or banned are never suggested, and a hero is suggested only for
/// positions where it plays at least 10 % of its games. Pure and allocation-light: a few hundred
/// microseconds for all five positions.
/// </summary>
public sealed class DraftScorer(ScoringModel model)
{
    public ScoringModel Model { get; } = model;

    public DraftSuggestions Score(DraftState draft, ScoringOptions? options = null)
    {
        options ??= Model.Options;
        var n = Model.Count;
        var clean = Sanitize(draft);
        var allies = Indices(clean.Allies);
        var enemies = Indices(clean.Enemies);

        var taken = new bool[n];
        foreach (var id in clean.Allies.Concat(clean.Enemies).Concat(clean.Bans))
        {
            if (Model.TryIndex(id, out var i))
            {
                taken[i] = true;
            }
        }

        var allyPositions = PositionAssigner.Assign(clean.Allies.Where(Model.Contains).ToList(), Model.PositionShare);
        var risk = BlindRisk(taken, Positions.Count - enemies.Length, options);
        var counter = new double[n];
        var synergy = new double[n];
        for (var i = 0; i < n; i++)
        {
            if (taken[i])
            {
                continue;
            }

            foreach (var e in enemies)
            {
                counter[i] += Model.Advantage[(i * n) + e];
            }

            foreach (var a in allies)
            {
                synergy[i] += Model.Synergy[(i * n) + a];
            }

            synergy[i] *= options.SynergyWeight;
        }

        var positions = new List<PositionSuggestions>(Positions.Count);
        var isBlind = enemies.Length == 0;
        foreach (var position in Positions.All)
        {
            var ally = allyPositions.FirstOrDefault(kv => kv.Value == position);
            positions.Add(new PositionSuggestions
            {
                Position = position,
                AllyHeroId = ally.Value == position ? ally.Key : null,
                Suggestions = Rank(position, taken, counter, synergy, risk, allies, enemies, isBlind, options),
            });
        }

        return new DraftSuggestions
        {
            Positions = positions,
            AllyPositions = allyPositions,
            IsBlind = isBlind,
            Draft = clean,
        };
    }

    /// <summary>Drops unknown and duplicate heroes, keeps at most five per team, and lets allies win a conflict.</summary>
    private DraftState Sanitize(DraftState draft)
    {
        var seen = new HashSet<int>();
        var allies = draft.Allies.Where(id => id > 0 && seen.Add(id)).Take(Positions.Count).ToList();
        var enemies = draft.Enemies.Where(id => id > 0 && seen.Add(id)).Take(Positions.Count).ToList();
        var bans = draft.Bans.Where(id => id > 0 && !seen.Contains(id)).Distinct().ToList();
        return new DraftState { Allies = allies, Enemies = enemies, Bans = bans };
    }

    private int[] Indices(IReadOnlyList<int> heroIds)
    {
        var result = new List<int>(heroIds.Count);
        foreach (var id in heroIds)
        {
            if (Model.TryIndex(id, out var i))
            {
                result.Add(i);
            }
        }

        return [.. result];
    }

    private double[] BlindRisk(bool[] taken, int enemySlotsLeft, ScoringOptions options)
    {
        var n = Model.Count;
        var risk = new double[n];
        if (enemySlotsLeft <= 0 || options.BlindRiskWeight <= 0)
        {
            return risk;
        }

        double pool = 0;
        for (var e = 0; e < n; e++)
        {
            if (!taken[e])
            {
                pool += Model.PickRate[e];
            }
        }

        if (pool <= 0)
        {
            return risk;
        }

        var scale = options.BlindRiskWeight * enemySlotsLeft / pool;
        for (var i = 0; i < n; i++)
        {
            if (taken[i])
            {
                continue;
            }

            double exposure = 0;
            var row = i * n;
            for (var e = 0; e < n; e++)
            {
                var adv = Model.Advantage[row + e];
                if (adv < 0 && !taken[e] && e != i)
                {
                    exposure -= Model.PickRate[e] * adv;
                }
            }

            risk[i] = exposure * scale;
        }

        return risk;
    }

    private List<Suggestion> Rank(
        int position,
        bool[] taken,
        double[] counter,
        double[] synergy,
        double[] risk,
        int[] allies,
        int[] enemies,
        bool isBlind,
        ScoringOptions options)
    {
        var n = Model.Count;
        var p = position - 1;
        var eligible = new List<(int Index, double Score)>(n);
        for (var i = 0; i < n; i++)
        {
            var cell = (i * Positions.Count) + p;
            if (taken[i] || Model.Share[cell] < options.MinPositionShare || Model.PositionMatches[cell] < options.MinPositionMatches)
            {
                continue;
            }

            var favorite = options.IsFavorite(Model.HeroIds[i], position) ? options.FavoriteBonus : 0;
            eligible.Add((i, Model.Meta[cell] + counter[i] + synergy[i] + favorite - risk[i]));
        }

        // A blind pick is "safe" when its risk is in the lower 40 % of the heroes eligible here.
        var safeRisk = 0.0;
        if (isBlind && eligible.Count > 0)
        {
            var risks = eligible.Select(e => risk[e.Index]).Order().ToList();
            safeRisk = risks[(int)Math.Floor((risks.Count - 1) * 0.4)];
        }

        return eligible
            .OrderByDescending(e => e.Score)
            .ThenBy(e => Model.HeroIds[e.Index])
            .Take(options.SuggestionsPerPosition)
            .Select(e => Describe(e.Index, position, counter[e.Index], synergy[e.Index], risk[e.Index], risk[e.Index] <= safeRisk, allies, enemies, isBlind, options))
            .ToList();
    }

    private Suggestion Describe(
        int i,
        int position,
        double counter,
        double synergy,
        double risk,
        bool isSafe,
        int[] allies,
        int[] enemies,
        bool isBlind,
        ScoringOptions options)
    {
        var n = Model.Count;
        var cell = (i * Positions.Count) + position - 1;
        var heroId = Model.HeroIds[i];
        var versus = enemies
            .Select(e => new HeroEffect(Model.HeroIds[e], Model.Advantage[(i * n) + e]))
            .OrderByDescending(v => v.Logit)
            .ToList();
        var with = allies
            .Select(a => new HeroEffect(Model.HeroIds[a], Model.Synergy[(i * n) + a] * options.SynergyWeight))
            .OrderByDescending(v => v.Logit)
            .ToList();
        var thinPairs = enemies.Any(e => Model.AdvantageMatches[(i * n) + e] < options.ShrinkK / 2)
            || (Model.HasSynergy && allies.Any(a => Model.SynergyMatches[(i * n) + a] < options.ShrinkK / 2));
        var isFavorite = options.IsFavorite(heroId, position);
        return new Suggestion
        {
            HeroId = heroId,
            HeroName = Model.Names[i],
            Position = position,
            Parts = new ScoreParts(Model.Meta[cell], counter, synergy, isFavorite ? options.FavoriteBonus : 0, risk),
            PositionWinRate = Model.PositionWinRate[cell],
            PositionMatches = Model.PositionMatches[cell],
            VersusEnemies = versus,
            WithAllies = with,
            IsFavorite = isFavorite,
            LowConfidence = Model.MatchupsFromSeparateSample || thinPairs || Model.PositionMatches[cell] < options.ShrinkK,
            Badge = Badges.For(Model.NameOf, versus, with, Model.PositionWinRate[cell], isBlind, isSafe, options.BadgeThresholdPoints),
        };
    }
}

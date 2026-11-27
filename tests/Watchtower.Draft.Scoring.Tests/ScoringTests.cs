using Watchtower.Draft.Data;

namespace Watchtower.Draft.Scoring.Tests;

public sealed class FormulaTests
{
    [Fact]
    public void Meta_and_advantage_match_a_hand_calculation()
    {
        var meta = new TestMeta { NeutralPairMatches = 0, WithSynergy = false }
            .Hero(1, "Alpha", [1000, 0, 0, 0, 0], 0.6)
            .Hero(2, "Bravo", [1000, 0, 0, 0, 0], 0.5)
            .Vs(1, 2, 500, 0.6);
        var model = ScoringModel.Build(meta.Dataset(), meta.Catalog());

        // Meta: logit(601/1002) * 1000/1400.
        Assert.Equal(Math.Log(601.0 / 401.0) * 1000 / 1400, model.Meta[0], 9);

        // Advantage: leaving the pair out, neither hero has other games, so both bases are 50 % and
        // the advantage is logit(301/502) * 500/900.
        Assert.Equal(Math.Log(301.0 / 201.0) * 500 / 900, model.AdvantageOf(1, 2), 6);
        Assert.Equal(-model.AdvantageOf(1, 2), model.AdvantageOf(2, 1), 6);
    }

    [Fact]
    public void Advantage_is_measured_against_both_heroes_average()
    {
        // Alpha wins 50 % overall in the matchup sample but 60 % against Charlie.
        var meta = new TestMeta { NeutralPairMatches = 0, WithSynergy = false }
            .Hero(1, "Alpha", [1000, 0, 0, 0, 0])
            .Hero(2, "Bravo", [1000, 0, 0, 0, 0])
            .Hero(3, "Charlie", [1000, 0, 0, 0, 0])
            .Vs(1, 2, 1000, 0.4)
            .Vs(1, 3, 1000, 0.6)
            .Vs(2, 3, 1000, 0.5);
        var model = ScoringModel.Build(meta.Dataset(), meta.Catalog());

        // Leave-one-out bases: Alpha without Charlie = 400 of 1000 vs Bravo; Charlie without Alpha = 500 of 1000.
        var alphaBase = Math.Log(401.0 / 601.0);
        var charlieBase = Math.Log(501.0 / 501.0);
        var expected = (Math.Log(601.0 / 401.0) - (alphaBase - charlieBase)) * 1000 / 1400;
        Assert.Equal(expected, model.AdvantageOf(1, 3), 6);
        Assert.True(model.AdvantageOf(1, 3) > 0);
        Assert.True(model.AdvantageOf(3, 1) < 0);
    }

    [Fact]
    public void Log_odds_helpers_round_trip()
    {
        Assert.Equal(0.53, LogOdds.Sigmoid(LogOdds.Logit(0.53)), 12);
        Assert.Equal(0.5, LogOdds.SmoothedRate(0, 0));
        Assert.Equal(0.8, LogOdds.Shrink(1600, 400), 12);
        Assert.Equal(3.4, LogOdds.PercentagePoints(LogOdds.Logit(0.534)), 6);
    }
}

public sealed class RankingTests
{
    private static TestMeta Pool()
    {
        // Two candidates per position plus enemies: everything neutral unless a test says otherwise.
        return new TestMeta()
            .Hero(1, "Carry A", TestMeta.Core1, 0.52)
            .Hero(2, "Carry B", TestMeta.Core1, 0.51)
            .Hero(3, "Mid A", TestMeta.Mid, 0.52)
            .Hero(4, "Mid B", TestMeta.Mid, 0.51)
            .Hero(5, "Off A", TestMeta.Off, 0.52)
            .Hero(6, "Off B", TestMeta.Off, 0.51)
            .Hero(7, "Soft A", TestMeta.Soft, 0.52)
            .Hero(8, "Soft B", TestMeta.Soft, 0.51)
            .Hero(9, "Hard A", TestMeta.Hard, 0.52)
            .Hero(10, "Hard B", TestMeta.Hard, 0.51)
            .Hero(20, "Axe", TestMeta.Off, 0.5)
            .Hero(21, "Huskar", TestMeta.Mid, 0.5)
            .Hero(22, "Lion", TestMeta.Hard, 0.5);
    }

    [Fact]
    public void Without_a_draft_the_better_meta_hero_leads_every_position()
    {
        var result = Pool().Scorer().Score(DraftState.Empty);

        Assert.True(result.IsBlind);
        Assert.Equal([1, 3, 5, 7, 9], result.Positions.Select(p => p.Suggestions[0].HeroId));
        Assert.All(result.Positions, p => Assert.True(p.IsOpen));
    }

    [Fact]
    public void A_hard_counter_overtakes_the_meta_pick()
    {
        var scorer = Pool().Vs(2, 21, 5000, 0.6).Scorer();

        var blind = scorer.Score(DraftState.Empty).For(1);
        var vsHuskar = scorer.Score(new DraftState { Enemies = [21] }).For(1);

        Assert.Equal(1, blind.Suggestions[0].HeroId);
        Assert.Equal(2, vsHuskar.Suggestions[0].HeroId);
        Assert.False(scorer.Score(new DraftState { Enemies = [21] }).IsBlind);
        Assert.StartsWith("+", vsHuskar.Suggestions[0].Badge, StringComparison.Ordinal);
        Assert.Contains("vs Huskar", vsHuskar.Suggestions[0].Badge, StringComparison.Ordinal);
    }

    [Fact]
    public void Being_countered_pushes_a_hero_down()
    {
        var scorer = Pool().Vs(3, 20, 5000, 0.42).Scorer();

        var mid = scorer.Score(new DraftState { Enemies = [20] }).For(2);

        Assert.Equal(4, mid.Suggestions[0].HeroId);
        var midA = mid.Suggestions.Single(s => s.HeroId == 3);
        Assert.True(midA.Parts.Counter < 0);
        Assert.Contains("vs Axe", midA.Badge, StringComparison.Ordinal);
        Assert.Contains("−", midA.Badge, StringComparison.Ordinal);
    }

    [Fact]
    public void Synergy_with_an_ally_pulls_a_partner_up()
    {
        var scorer = Pool().With(10, 1, 5000, 0.58).Scorer();

        var hard = scorer.Score(new DraftState { Allies = [1] }).For(5);

        Assert.Equal(10, hard.Suggestions[0].HeroId);
        Assert.True(hard.Suggestions[0].Parts.Synergy > 0);
        Assert.Contains("with Carry A", hard.Suggestions[0].Badge, StringComparison.Ordinal);
    }

    [Fact]
    public void Synergy_counts_less_than_an_equal_matchup()
    {
        var scorer = Pool().With(2, 9, 5000, 0.56).Vs(1, 21, 5000, 0.56).Scorer();

        var result = scorer.Score(new DraftState { Allies = [9], Enemies = [21] }).For(1);
        var a = result.Suggestions.Single(s => s.HeroId == 1);
        var b = result.Suggestions.Single(s => s.HeroId == 2);

        Assert.True(a.Parts.Counter > b.Parts.Synergy);
        Assert.Equal(0.6, b.Parts.Synergy / a.Parts.Counter, 1);
    }

    [Fact]
    public void A_small_sample_counts_less_than_a_large_one()
    {
        // 10-0 against Huskar versus 56 % over 5,000 games.
        var scorer = Pool().Vs(1, 21, 10, 1.0).Vs(2, 21, 5000, 0.56).Scorer();

        var result = scorer.Score(new DraftState { Enemies = [21] }).For(1);

        Assert.Equal(2, result.Suggestions[0].HeroId);
        Assert.True(result.Suggestions.Single(s => s.HeroId == 1).LowConfidence);
    }

    [Fact]
    public void Heroes_are_only_suggested_where_they_play_at_least_ten_percent()
    {
        var scorer = Pool().Hero(30, "Rarely Mid", [9200, 800, 0, 0, 0], 0.65).Scorer();

        var result = scorer.Score(DraftState.Empty);

        Assert.Equal(30, result.For(1).Suggestions[0].HeroId);
        Assert.DoesNotContain(result.For(2).Suggestions, s => s.HeroId == 30);
    }

    [Fact]
    public void Allies_take_their_likely_positions_and_the_rest_stay_open()
    {
        var scorer = Pool().Scorer();

        var result = scorer.Score(new DraftState { Allies = [9, 1] });

        Assert.Equal(5, result.AllyPositions[9]);
        Assert.Equal(1, result.AllyPositions[1]);
        Assert.Equal(1, result.For(1).AllyHeroId);
        Assert.Equal(9, result.For(5).AllyHeroId);
        Assert.Equal([2, 3, 4], result.Positions.Where(p => p.IsOpen).Select(p => p.Position));
    }

    [Fact]
    public void Two_heroes_of_the_same_role_are_spread_over_positions()
    {
        var result = Pool().Scorer().Score(new DraftState { Allies = [7, 8] });

        Assert.Equal([4, 5], result.AllyPositions.Values.Order());
    }

    [Fact]
    public void Favorites_get_a_bonus_and_a_star()
    {
        var scorer = Pool().Scorer();
        var options = scorer.Model.Options with { FavoriteBonus = 0.1, Favorites = new Dictionary<int, IReadOnlySet<int>> { [1] = new HashSet<int> { 2 } } };

        var result = scorer.Score(DraftState.Empty, options).For(1);

        Assert.Equal(2, result.Suggestions[0].HeroId);
        Assert.True(result.Suggestions[0].IsFavorite);
        Assert.False(result.Suggestions[1].IsFavorite);
        Assert.Equal(options.FavoriteBonus, result.Suggestions[0].Parts.Favorite);
    }

    [Fact]
    public void Favorites_from_settings_resolve_names()
    {
        var catalog = Pool().Catalog();
        var settings = new Dictionary<string, List<string>>
        {
            ["1"] = ["carry_b", "Carry A", "nobody"],
            ["5"] = ["hard a"],
            ["9"] = ["mid_a"],
        };

        var favorites = ScoringOptions.FavoritesFrom(settings, catalog);

        Assert.Equal(new HashSet<int> { 1, 2 }, favorites[1]);
        Assert.Equal(new HashSet<int> { 9 }, favorites[5]);
        Assert.False(favorites.ContainsKey(9));
    }

    [Fact]
    public void Blind_picks_avoid_heroes_that_popular_enemies_counter()
    {
        // Hard A has the better win rate, but Axe and Huskar (both still available) crush it.
        var scorer = Pool().Vs(9, 20, 5000, 0.38).Vs(9, 21, 5000, 0.38).Scorer();

        var blind = scorer.Score(DraftState.Empty).For(5);

        Assert.Equal(10, blind.Suggestions[0].HeroId);
        Assert.True(blind.Suggestions.Single(s => s.HeroId == 9).Parts.BlindRisk > blind.Suggestions[0].Parts.BlindRisk);
        Assert.StartsWith("Safe blind pick", blind.Suggestions[0].Badge, StringComparison.Ordinal);
        Assert.StartsWith("Meta pick", blind.Suggestions.Single(s => s.HeroId == 9).Badge, StringComparison.Ordinal);
    }

    [Fact]
    public void Blind_risk_ends_when_all_five_enemies_are_known_or_the_counter_is_gone()
    {
        var scorer = Pool().Vs(9, 20, 5000, 0.38).Scorer();

        var axeBanned = scorer.Score(new DraftState { Bans = [20] }).For(5);
        var fullDraft = scorer.Score(new DraftState { Enemies = [1, 3, 5, 7, 21] }).For(5);

        Assert.Equal(0, fullDraft.Suggestions.Single(s => s.HeroId == 9).Parts.BlindRisk);
        Assert.Equal(9, axeBanned.Suggestions[0].HeroId);
    }

    [Fact]
    public void Messy_input_is_cleaned_up()
    {
        var scorer = Pool().Scorer();

        var result = scorer.Score(new DraftState
        {
            Allies = [1, 1, 999, 0],
            Enemies = [1, 21, 21, 3, 4, 5, 6, 7, 8],
            Bans = [21, 22, 22],
        });

        Assert.Equal([1, 999], result.Draft.Allies);
        Assert.Equal([21, 3, 4, 5, 6], result.Draft.Enemies);
        Assert.Equal([22], result.Draft.Bans);
        Assert.Equal([1], result.AllyPositions.Keys);
    }

    [Fact]
    public void OpenDota_matchups_are_measured_against_the_sample_and_weighted_down()
    {
        // Carry B wins only 40 % in public games but 50 % in the matchup sample, so its matchups are not
        // treated as losses; its 56 % against Huskar is an advantage, at 0.6 weight.
        static TestMeta Build(string source) => Pool().Vs(2, 21, 5000, 0.56).Then(m => m.Source = source);
        var openDota = Build(MetaSources.OpenDota).PositionWinRate(2, 1, 0.40).Scorer();
        var stratz = Build(MetaSources.Stratz).Scorer();

        var od = openDota.Score(new DraftState { Enemies = [21] }).For(1).Suggestions.Single(s => s.HeroId == 2);
        var st = stratz.Score(new DraftState { Enemies = [21] }).For(1).Suggestions.Single(s => s.HeroId == 2);

        Assert.True(od.Parts.Counter > 0);
        Assert.Equal(0.6, od.Parts.Counter / st.Parts.Counter, 3);
        Assert.True(od.LowConfidence);
        Assert.True(openDota.Model.MatchupsFromSeparateSample);
    }
}

internal static class TestMetaExtensions
{
    public static TestMeta Then(this TestMeta meta, Action<TestMeta> change)
    {
        change(meta);
        return meta;
    }
}

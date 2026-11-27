using System.Text.Json;
using Watchtower.Draft.Data.Sources;

namespace Watchtower.Draft.Data.Tests;

public sealed class BracketTests
{
    [Theory]
    [InlineData("All", Bracket.All)]
    [InlineData("DivineImmortal", Bracket.DivineImmortal)]
    [InlineData("divine-immortal", Bracket.DivineImmortal)]
    [InlineData("heraldguardian", Bracket.HeraldGuardian)]
    [InlineData("", Bracket.All)]
    [InlineData(null, Bracket.All)]
    [InlineData("3", Bracket.All)]
    [InlineData("Mythic", Bracket.All)]
    public void Parses_settings_values(string? text, Bracket expected) => Assert.Equal(expected, Brackets.ParseOrDefault(text));

    [Fact]
    public void Brackets_map_to_both_sources()
    {
        Assert.Equal([7, 8], Bracket.DivineImmortal.OpenDotaMedals());
        Assert.Empty(Bracket.All.OpenDotaMedals());
        Assert.Equal("CRUSADER_ARCHON", Bracket.CrusaderArchon.StratzBasicBracket());
        Assert.Null(Bracket.All.StratzBasicBracket());
        Assert.Equal(["LEGEND", "ANCIENT"], Bracket.LegendAncient.StratzRankBrackets());
        Assert.Equal(5, Brackets.Every.Select(b => b.FileStem()).Distinct().Count());
    }
}

public sealed class OpenDotaParserTests
{
    [Fact]
    public void Hero_constants_become_definitions()
    {
        var heroes = OpenDotaParsers.ParseHeroes(Fixtures.Read("opendota-heroes.json"));

        Assert.Equal([1, 2, 5, 14], heroes.Select(h => h.Id));
        var am = heroes[0];
        Assert.Equal("npc_dota_hero_antimage", am.NpcName);
        Assert.Equal("antimage", am.ShortName);
        Assert.Equal("Anti-Mage", am.DisplayName);
        Assert.Equal("/apps/dota2/images/dota_react/heroes/antimage.png", am.IconPath);
        Assert.True(am.IsCarry);
        Assert.False(am.IsSupport);
        Assert.True(heroes.Single(h => h.Id == 5).IsSupport);
    }

    [Fact]
    public void Hero_names_that_are_not_safe_file_names_are_dropped()
    {
        const string json = """
            {"1":{"id":1,"name":"npc_dota_hero_antimage","localized_name":"Anti-Mage"},
             "2":{"id":2,"name":"npc_dota_hero_../../evil","localized_name":"Evil"},
             "3":{"id":3,"name":"npc_dota_hero_Bane","localized_name":"Bane"},
             "4":{"id":0,"name":"npc_dota_hero_zero"}}
            """;

        var heroes = OpenDotaParsers.ParseHeroes(json);

        Assert.Equal(["antimage"], heroes.Select(h => h.ShortName));
    }

    [Fact]
    public void Latest_patch_is_the_highest_id()
    {
        var patch = OpenDotaParsers.ParseLatestPatch(new SyntheticWorld(1).PatchJson());

        Assert.Equal("7.42", patch!.Value.Name);
        Assert.Equal(new DateTimeOffset(2026, 11, 18, 21, 28, 7, 19, TimeSpan.Zero), patch.Value.Date);
    }

    [Fact]
    public void Hero_stats_sum_medals_per_bracket()
    {
        var stats = OpenDotaParsers.ParseHeroStats(Fixtures.Read("opendota-herostats.json"));
        using var raw = JsonDocument.Parse(Fixtures.Read("opendota-herostats.json"));
        var am = raw.RootElement.EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == 1);

        var (matches, wins) = stats[1].For(Bracket.DivineImmortal);
        Assert.Equal(am.GetProperty("7_pick").GetInt32() + am.GetProperty("8_pick").GetInt32(), matches);
        Assert.Equal(am.GetProperty("7_win").GetInt32() + am.GetProperty("8_win").GetInt32(), wins);
        Assert.Equal((am.GetProperty("pub_pick").GetInt32(), am.GetProperty("pub_win").GetInt32()), stats[1].For(Bracket.All));
        Assert.Equal(4, stats.Count);
    }

    [Fact]
    public void Matchups_skip_self_and_empty_rows()
    {
        const string json = """
            [{"hero_id":17,"games_played":74,"wins":34},{"hero_id":1,"games_played":5,"wins":2},
             {"hero_id":86,"games_played":"68","wins":"36"},{"hero_id":99,"games_played":0,"wins":0},
             {"hero_id":3,"games_played":10,"wins":12}]
            """;

        var matchups = OpenDotaParsers.ParseMatchups(json, heroId: 1);

        Assert.Equal([new MatchupStat(3, 10, 10), new MatchupStat(17, 74, 34), new MatchupStat(86, 68, 36)], matchups);
        Assert.Equal(6, OpenDotaParsers.ParseMatchups(Fixtures.Read("opendota-matchups-1.json"), 1).Count);
    }

    [Fact]
    public void Lane_roles_sum_over_game_lengths_and_accept_string_numbers()
    {
        var lanes = OpenDotaParsers.ParseLaneRoles(Fixtures.Read("opendota-laneroles-1.json"), heroId: 1);

        Assert.True(lanes.Games[1] > lanes.Games[2] + lanes.Games[3] + lanes.Games[4], "Anti-Mage is a safe-lane hero");
        Assert.Equal(0, lanes.Games[0]);
        Assert.InRange(lanes.Wins[1], 1, lanes.Games[1]);
        Assert.Equal(0, OpenDotaParsers.ParseLaneRoles(Fixtures.Read("opendota-laneroles-1.json"), heroId: 2).Total);
    }
}

public sealed class PositionEstimatorTests
{
    private static HeroDefinition Hero(params string[] roles) =>
        new() { Id = 1, NpcName = "npc_dota_hero_x", ShortName = "x", DisplayName = "X", Roles = roles };

    private static LaneTotals Lanes(long safe, long mid, long off, long jungle, double winRate = 0.5) =>
        new([0, safe, mid, off, jungle], [0, (long)(safe * winRate), (long)(mid * winRate), (long)(off * winRate), (long)(jungle * winRate)]);

    [Fact]
    public void A_carry_in_the_safe_lane_is_mostly_position_1()
    {
        var shares = PositionEstimator.Shares(Hero("Carry", "Escape"), Lanes(900, 100, 0, 0));

        Assert.Equal(1, shares.Sum(), 6);
        Assert.Equal(0, Array.IndexOf(shares, shares.Max()));
        Assert.InRange(shares[1], 0.1, 0.12); // 10 % mid, nudged toward the role prior
    }

    [Fact]
    public void A_support_in_the_safe_lane_is_mostly_position_5()
    {
        var shares = PositionEstimator.Shares(Hero("Support", "Disabler"), Lanes(800, 0, 200, 0));

        Assert.Equal(4, Array.IndexOf(shares, shares.Max()));
        Assert.True(shares[3] > shares[2], "off-lane support is position 4");
    }

    [Fact]
    public void No_lane_data_falls_back_to_roles()
    {
        var core = PositionEstimator.Shares(Hero("Carry"), LaneTotals.Empty);
        var support = PositionEstimator.Shares(Hero("Support"), LaneTotals.Empty);

        Assert.Equal(1, core.Sum(), 6);
        Assert.True(core[0] > core[4]);
        Assert.True(support[4] > support[0]);
    }

    [Fact]
    public void Position_win_rates_follow_the_lane_relative_to_the_bracket()
    {
        // Mid wins 60 %, safe lane 50 %: the hero's mid win rate is above its bracket rate (shrunk by n/(n+400)).
        var lanes = new LaneTotals([0, 1000, 1000, 0, 0], [0, 500, 600, 0, 0]);

        var rates = PositionEstimator.WinRates(0.52, lanes);

        Assert.Equal(0.52 + (0.05 * 1000 / 1400), rates[1], 6);
        Assert.Equal(0.52 - (0.05 * 1000 / 1400), rates[0], 6);
        Assert.All(rates, r => Assert.InRange(r, 0, 1));
    }

    [Fact]
    public void A_tiny_lane_sample_barely_moves_win_rates_or_shares()
    {
        // Live example: Visage, 59 mid games at 66 % against 52 % elsewhere.
        var lanes = new LaneTotals([0, 17, 59, 106, 0], [0, 9, 39, 55, 0]);

        var rates = PositionEstimator.WinRates(0.53, lanes);

        Assert.InRange(rates[1], 0.53, 0.56);
    }

    [Fact]
    public void Low_gold_per_minute_marks_a_support_even_without_the_role_tag()
    {
        // Live example: Elder Titan has no "Support" tag, but a median GPM of 383.
        var elderTitan = Hero("Initiator", "Disabler", "Nuker", "Durable");
        var lanes = Lanes(64, 18, 89, 0);

        var byRoles = PositionEstimator.Shares(elderTitan, lanes);
        var byGpm = PositionEstimator.Shares(elderTitan, lanes, medianGpm: 383);
        var carry = PositionEstimator.Shares(Hero("Carry"), Lanes(900, 50, 50, 0), medianGpm: 612);

        Assert.True(byRoles[0] > byRoles[4], "role tags alone call it a core");
        Assert.True(byGpm[3] + byGpm[4] > 0.6, "GPM makes it a support");
        Assert.True(carry[0] > 0.8);
    }

    [Fact]
    public void Benchmarks_give_the_median_gpm()
    {
        const string json = """
            {"hero_id":103,"result":{"gold_per_min":[{"percentile":0.4,"value":344},{"percentile":0.5,"value":383},{"percentile":0.6,"value":410}]}}
            """;

        Assert.Equal(383, OpenDotaParsers.ParseMedianGpm(json));
        Assert.Null(OpenDotaParsers.ParseMedianGpm("""{"result":{}}"""));
        Assert.Null(OpenDotaParsers.ParseMedianGpm("""{"result":{"gold_per_min":[{"percentile":0.9,"value":700}]}}"""));
    }
}

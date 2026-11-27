using Watchtower.Timers.Config;

namespace Watchtower.Timers.Tests;

/// <summary>
/// Boundary tests for every default 7.42 timer, in normal and Turbo matches: the next spawn seen from
/// -0:30, 0:00, 5:59, 6:00, 12:00 and 15:00 (and a few extra edges).
/// </summary>
public sealed class DefaultTimingTests
{
    private static readonly TimerConfig Defaults = TimerConfigLoader.Defaults;

    public static TheoryData<string, string, bool, string?> NextSpawns => new()
    {
        // timer, clock, turbo, expected next spawn (null = no more / hidden)
        { "bounty", "-0:30", false, "0:00" },
        { "bounty", "0:00", false, "0:00" },
        { "bounty", "0:01", false, "4:00" },
        { "bounty", "5:59", false, "8:00" },
        { "bounty", "12:00", false, "12:00" },
        { "bounty", "15:00", false, "16:00" },

        { "water", "-0:30", false, "2:00" },
        { "water", "2:00", false, "2:00" },
        { "water", "2:01", false, "4:00" },
        { "water", "4:01", false, null }, // water runes stop after 4:00
        { "water", "5:59", false, null },

        { "power", "-0:30", false, "6:00" },
        { "power", "5:59", false, "6:00" },
        { "power", "6:00", false, "6:00" },
        { "power", "6:01", false, "8:00" },
        { "power", "12:00", false, "12:00" },
        { "power", "15:00", false, "16:00" },

        { "wisdom", "-0:30", false, "7:00" },
        { "wisdom", "6:00", false, "7:00" },
        { "wisdom", "7:01", false, "14:00" },
        { "wisdom", "12:00", false, "14:00" },
        { "wisdom", "15:00", false, "21:00" },

        { "lotus", "-0:30", false, "3:00" },
        { "lotus", "5:59", false, "6:00" },
        { "lotus", "12:00", false, "12:00" },
        { "lotus", "15:00", false, "15:00" },
        { "lotus", "-0:30", true, "1:30" },   // Turbo: every 1:30
        { "lotus", "1:31", true, "3:00" },
        { "lotus", "12:00", true, "12:00" },
        { "lotus", "12:01", true, "13:30" },

        { "stack", "-0:30", false, "1:53" },  // camps first spawn at 1:00
        { "stack", "0:00", false, "1:53" },
        { "stack", "5:59", false, "6:53" },
        { "stack", "6:00", false, "6:53" },
        { "stack", "12:00", false, "12:53" },
        { "stack", "14:54", false, null },    // next would be 15:53, after hideAfter 15:00
        { "stack", "15:00", false, null },

        { "pull", "-0:30", false, "1:17" },
        { "pull", "1:18", false, "1:47" },
        { "pull", "5:59", false, "6:17" },
        { "pull", "12:00", false, "12:17" },
        { "pull", "14:48", false, null },     // next would be 15:17, after hideAfter 15:00
    };

    [Theory]
    [MemberData(nameof(NextSpawns))]
    public void Next_spawn_matches_patch_7_42(string id, string clock, bool turbo, string? expected)
    {
        var timer = Defaults.Timers.Single(t => t.Id == id);
        Assert.True(GameTime.TryParse(clock, out var now));

        var next = TimerEngine.NextSpawn(timer, now, turbo);

        Assert.Equal(expected, next is { } n ? GameTime.Format((int)n) : null);
    }

    [Theory]
    [InlineData("-0:30", false, "15:00", 930)]
    [InlineData("14:50", false, "15:00", 10)]
    [InlineData("-0:30", true, "7:30", 480)]
    [InlineData("7:00", true, "7:30", 30)]
    public void Tormentor_first_spawn_countdown(string clock, bool turbo, string firstSpawn, int remaining)
    {
        Assert.True(GameTime.TryParse(clock, out var now));

        var row = Evaluate(now, turbo).Single(r => r.Id == "tormentor");

        Assert.Equal(TimerRowState.Countdown, row.State);
        Assert.Equal((double)remaining, row.Remaining!.Value);
        Assert.True(GameTime.TryParse(firstSpawn, out var spawn));
        Assert.Equal((double)spawn, now + row.Remaining.Value);
    }

    [Fact]
    public void Tormentor_shows_now_then_up_after_first_spawn()
    {
        Assert.Equal(TimerRowState.Now, Evaluate(900, turbo: false).Single(r => r.Id == "tormentor").State);
        var up = Evaluate(905, turbo: false).Single(r => r.Id == "tormentor");
        Assert.Equal(TimerRowState.Status, up.State);
        Assert.Equal("up", up.ValueText);
    }

    [Theory]
    [InlineData(true, false, "Radiant", "Top pit")]
    [InlineData(false, false, "Dire", "Bottom pit")]
    public void Sides_follow_day_and_night(bool day, bool nightstalker, string tormentorSide, string roshanPit)
    {
        var rows = TimerEngine.Evaluate(Defaults, new TimerContext(600, Turbo: false, GsiDaytime: day, NightstalkerNight: nightstalker));

        Assert.Equal(tormentorSide, rows.Single(r => r.Id == "tormentor").Detail);
        Assert.Equal(roshanPit, rows.Single(r => r.Id == "roshan").Detail);
    }

    [Fact]
    public void Nightstalker_night_does_not_move_objectives_by_default()
    {
        // 2:00 is naturally day; Nightstalker's ultimate makes GSI report night.
        var rows = TimerEngine.Evaluate(Defaults, new TimerContext(120, Turbo: false, GsiDaytime: false, NightstalkerNight: true));

        Assert.Equal("Radiant", rows.Single(r => r.Id == "tormentor").Detail);
        Assert.Equal("Top pit", rows.Single(r => r.Id == "roshan").Detail);
    }

    [Theory]
    [InlineData(-30, true)]
    [InlineData(0, true)]
    [InlineData(299, true)]
    [InlineData(300, false)]
    [InlineData(599, false)]
    [InlineData(600, true)]
    public void Natural_day_night_cycle_is_five_minutes(double clock, bool isDay) =>
        Assert.Equal(isDay, DayNight.NaturalIsDay(clock));

    [Fact]
    public void Rows_are_soonest_first_limited_and_objectives_pinned_last()
    {
        var rows = Evaluate(5 * 60 + 59, turbo: false); // 5:59

        var countdowns = rows.Where(r => !r.Pinned).ToList();
        Assert.True(countdowns.Count <= Defaults.Display.MaxRows);
        Assert.Equal(countdowns.OrderBy(r => r.Remaining).Select(r => r.Id), countdowns.Select(r => r.Id));
        Assert.Equal(new[] { "tormentor", "roshan" }, rows.Where(r => r.Pinned).Select(r => r.Id));
        Assert.Equal(new[] { "lotus", "power" }, countdowns.Take(2).Select(r => r.Id).Order());
    }

    [Fact]
    public void Urgent_under_ten_seconds_and_now_for_three_seconds_after_a_spawn()
    {
        var before = Evaluate(349.5, turbo: false).Single(r => r.Id == "power"); // 10.5 s to go
        var urgent = Evaluate(355, turbo: false).Single(r => r.Id == "power");
        var now = Evaluate(362, turbo: false).Single(r => r.Id == "power");   // 2 s after 6:00
        var next = Evaluate(363.5, turbo: false).Single(r => r.Id == "power"); // grace over

        Assert.False(before.Urgent);
        Assert.Equal("0:11", before.ValueText);
        Assert.True(urgent.Urgent);
        Assert.Equal("0:05", urgent.ValueText);
        Assert.Equal("NOW", now.ValueText);
        Assert.Equal("1:57", next.ValueText);
    }

    private static IReadOnlyList<TimerRow> Evaluate(double clock, bool turbo) =>
        TimerEngine.Evaluate(Defaults, new TimerContext(clock, turbo, GsiDaytime: DayNight.NaturalIsDay(clock), NightstalkerNight: false));
}

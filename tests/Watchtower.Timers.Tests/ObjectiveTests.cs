using Watchtower.Timers.Config;

namespace Watchtower.Timers.Tests;

public sealed class ObjectiveTests
{
    private static readonly TimerDefinition Roshan = TimerConfigLoader.Defaults.Timers.Single(t => t.Id == "roshan");
    private static readonly TimerDefinition Tormentor = TimerConfigLoader.Defaults.Timers.Single(t => t.Id == "tormentor");

    [Theory]
    [InlineData(1, "20:00", "28:00", "31:00")] // 8:00-11:00
    [InlineData(2, "35:00", "42:00", "45:00")] // base 7:00
    [InlineData(3, "50:00", "56:00", "59:00")] // base 6:00
    [InlineData(4, "60:00", "65:00", "68:00")] // base 5:00 (minimum)
    [InlineData(5, "70:00", "75:00", "78:00")] // stays at the 5:00 minimum
    public void Roshan_respawn_window_shrinks_per_kill_to_the_minimum(int kill, string killedAt, string min, string max)
    {
        var window = RoshanMath.Window(Roshan.ObjectiveFor(turbo: false)!, kill, Parse(killedAt));

        Assert.Equal(min, GameTime.Format((int)window.MinRespawn));
        Assert.Equal(max, GameTime.Format((int)window.MaxRespawn));
        Assert.Equal(Parse(killedAt) + 300, window.AegisExpires);
    }

    [Theory]
    [InlineData(1, 240, 330)] // Turbo: 4:00-5:30
    [InlineData(2, 210, 300)]
    [InlineData(4, 150, 240)] // 2:30 minimum
    [InlineData(5, 150, 240)]
    public void Turbo_roshan_window(int kill, int minAfter, int maxAfter)
    {
        var window = RoshanMath.Window(Roshan.ObjectiveFor(turbo: true)!, kill, 1000);

        Assert.Equal(1000 + minAfter, window.MinRespawn);
        Assert.Equal(1000 + maxAfter, window.MaxRespawn);
    }

    [Fact]
    public void Roshan_rows_follow_alive_dead_window_alive()
    {
        var kills = new ObjectiveState([1200], [], false); // killed at 20:00

        var dead = Rows(1500, kills); // 25:00
        Assert.Equal("3:00", dead.Single(r => r.Id == "roshan").ValueText);
        Assert.Equal("window 28:00–31:00", dead.Single(r => r.Id == "roshan").Detail);
        Assert.DoesNotContain(dead, r => r.Id == "roshan-aegis"); // Aegis expired at 25:00

        var aegis = Rows(1260, kills).Single(r => r.Id == "roshan-aegis"); // 21:00
        Assert.Equal("4:00", aegis.ValueText);
        Assert.Equal("expires 25:00", aegis.Detail);

        var maybe = Rows(1740, kills).Single(r => r.Id == "roshan"); // 29:00
        Assert.Equal("≤2:00", maybe.ValueText);
        Assert.True(maybe.Urgent);
        Assert.StartsWith("may be up", maybe.Detail, StringComparison.Ordinal);

        Assert.Equal("alive", Rows(1900, kills).Single(r => r.Id == "roshan").ValueText); // 31:40
    }

    [Fact]
    public void Denied_aegis_has_no_timer()
    {
        var rows = Rows(1260, new ObjectiveState([1200], [], LastAegisDenied: true));

        Assert.DoesNotContain(rows, r => r.Id == "roshan-aegis");
    }

    [Fact]
    public void Tormentor_respawn_countdown_after_a_kill()
    {
        var kills = new ObjectiveState([], [1000], false); // killed at 16:40

        var row = Rows(1300, kills).Single(r => r.Id == "tormentor"); // 21:40
        Assert.Equal("5:00", row.ValueText);
        Assert.StartsWith("respawn", row.Detail, StringComparison.Ordinal);
        Assert.Equal("up", Rows(1610, kills).Single(r => r.Id == "tormentor").ValueText);
        Assert.Equal(TormentorPhase.Dead, TormentorMath.Phase(Tormentor.ObjectiveFor(false)!, kills.TormentorKills, 1300));
        Assert.Equal(TormentorPhase.NotSpawned, TormentorMath.Phase(Tormentor.ObjectiveFor(false)!, [], 600));
    }

    [Fact]
    public void Turbo_tormentor_respawns_in_five_minutes()
    {
        var timings = Tormentor.ObjectiveFor(turbo: true)!;

        Assert.Equal(450, TormentorMath.NextSpawn(timings, [], 0));
        Assert.Equal(800 + 300, TormentorMath.NextSpawn(timings, [800], 900));
    }

    [Fact]
    public void Undo_removes_the_most_recent_kill_of_any_objective()
    {
        var tracker = new ObjectiveTracker();
        tracker.RecordKill(ObjectiveKind.Roshan, 1200, ObjectiveSource.Hotkey);
        tracker.RecordKill(ObjectiveKind.Tormentor, 1300, ObjectiveSource.Hotkey);

        Assert.Equal(ObjectiveKind.Tormentor, tracker.Undo()!.Kind);
        Assert.Equal(ObjectiveKind.Roshan, tracker.Undo()!.Kind);
        Assert.Null(tracker.Undo());
    }

    [Fact]
    public void Game_data_replaces_a_nearby_hotkey_press_with_the_exact_time()
    {
        var tracker = new ObjectiveTracker();
        tracker.RecordKill(ObjectiveKind.Roshan, 1210, ObjectiveSource.Hotkey); // pressed 10 s late

        Assert.False(tracker.RecordKill(ObjectiveKind.Roshan, 1200, ObjectiveSource.GameData));
        Assert.Equal(new[] { 1200.0 }, tracker.Snapshot().RoshanKills);
        Assert.Equal(ObjectiveSource.GameData, Assert.Single(tracker.Kills).Source);

        // A late hotkey press after game data already reported the kill is ignored.
        Assert.False(tracker.RecordKill(ObjectiveKind.Roshan, 1215, ObjectiveSource.Hotkey));
        Assert.Single(tracker.Kills);
    }

    [Fact]
    public void Reset_clears_everything()
    {
        var tracker = new ObjectiveTracker();
        tracker.RecordKill(ObjectiveKind.Roshan, 1200, ObjectiveSource.Hotkey);
        tracker.MarkAegisDenied();

        tracker.Reset();

        Assert.Equal(ObjectiveState.Empty.RoshanKills, tracker.Snapshot().RoshanKills);
        Assert.False(tracker.Snapshot().LastAegisDenied);
    }

    private static IReadOnlyList<TimerRow> Rows(double clock, ObjectiveState objectives) =>
        TimerEngine.Evaluate(
            TimerConfigLoader.Defaults,
            new TimerContext(clock, Turbo: false, GsiDaytime: DayNight.NaturalIsDay(clock), NightstalkerNight: false, objectives));

    private static double Parse(string text) => GameTime.TryParse(text, out var s) ? s : throw new FormatException(text);
}

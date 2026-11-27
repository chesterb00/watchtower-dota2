using Watchtower.Timers.Config;

namespace Watchtower.Timers.Tests;

public sealed class AlertTests
{
    private static readonly TimerConfig Defaults = TimerConfigLoader.Defaults;

    [Fact]
    public void First_observation_only_establishes_the_clock()
    {
        var scheduler = new AlertScheduler();

        Assert.Empty(Step(scheduler, 330));
        Assert.Empty(Step(scheduler, 330.2));
    }

    [Fact]
    public void Crossing_spawn_minus_lead_fires_power_and_lotus_together()
    {
        var scheduler = new AlertScheduler();
        Step(scheduler, 329);

        var due = Step(scheduler, 331);

        Assert.Equal(new[] { "power", "lotus" }, due.Select(a => a.TimerId)); // priority order
        Assert.All(due, a => Assert.Equal(30, a.LeadSeconds));
        Assert.All(due, a => Assert.Equal(360, a.SpawnClock));
    }

    [Fact]
    public void Only_audio_enabled_defaults_speak_and_leads_are_60_30_10()
    {
        var alerts = Run(new AlertScheduler(), -60, 900);

        Assert.Equal(new[] { "lotus", "power", "tormentor", "wisdom" }, alerts.Select(a => a.TimerId).Distinct().Order());
        Assert.Equal(new[] { 60, 30, 10 }, alerts.Where(a => a.TimerId == "wisdom" && a.SpawnClock == 420).Select(a => a.LeadSeconds));
        Assert.Equal(new[] { 840.0, 870, 890 }, alerts.Where(a => a.TimerId == "tormentor").Select(a => a.SpawnClock - a.LeadSeconds));
        Assert.Equal(5 * 3, alerts.Count(a => a.TimerId == "lotus")); // 3:00 6:00 9:00 12:00 15:00
    }

    [Fact]
    public void Stale_crossings_are_dropped_after_a_jump()
    {
        var scheduler = new AlertScheduler();
        Step(scheduler, 300);

        Assert.Empty(Step(scheduler, 340)); // 5:30 alerts are 10 s old: dropped
        Assert.Equal(new[] { "power", "lotus" }, Step(scheduler, 350.1).Select(a => a.TimerId)); // 5:50 is fresh
    }

    [Fact]
    public void Nothing_fires_while_paused()
    {
        var scheduler = new AlertScheduler();
        Step(scheduler, 329);

        Assert.Empty(Step(scheduler, 331, paused: true));
        Assert.Empty(Step(scheduler, 331.5));
    }

    [Fact]
    public void Each_alert_fires_only_once_even_if_the_clock_is_re_established()
    {
        var scheduler = new AlertScheduler();
        Step(scheduler, 329);
        Assert.NotEmpty(Step(scheduler, 331));

        scheduler.Pause();
        Step(scheduler, 328);

        Assert.Empty(Step(scheduler, 331));
    }

    [Fact]
    public void A_new_match_clock_resets_the_once_only_memory()
    {
        var scheduler = new AlertScheduler();
        Step(scheduler, 119);
        Assert.Single(Step(scheduler, 121)); // lotus in 60 s
        Step(scheduler, 1000);
        Step(scheduler, 1001);

        Step(scheduler, 119); // > 60 s back: a different match
        Assert.Single(Step(scheduler, 121));
    }

    [Fact]
    public void Roshan_alerts_before_the_window_and_when_it_is_guaranteed_up()
    {
        var scheduler = new AlertScheduler();
        var kills = new ObjectiveState([1200], [], false); // min 28:00, max 31:00

        Step(scheduler, 1619, kills);
        var before = Step(scheduler, 1621, kills).Single(a => a.TimerId == "roshan");
        Step(scheduler, 1859, kills);
        var up = Step(scheduler, 1861, kills).Single(a => a.TimerId == "roshan");

        Assert.Equal((AlertKind.BeforeSpawn, 60), (before.Kind, before.LeadSeconds));
        Assert.Equal(AlertKind.RoshanGuaranteed, up.Kind);
    }

    [Fact]
    public void Turbo_uses_turbo_spawn_times()
    {
        var scheduler = new AlertScheduler();
        Step(scheduler, 59, turbo: true);

        var due = Step(scheduler, 61, turbo: true);

        Assert.Equal("lotus", Assert.Single(due).TimerId); // Turbo lotus at 1:30
    }

    [Fact]
    public void Simultaneous_alerts_merge_into_one_sentence_by_priority()
    {
        var plan = CueComposer.Compose([Alert("lotus", "Lotus", 30), Alert("power", "Power", 30)], chimes: true, voice: true);

        Assert.Equal(CueSegmentKind.Chime, plan.Segments[0].Kind);
        Assert.Equal("power", plan.Segments[0].Value);
        Assert.Equal("Power and Lotus in 30 seconds.", plan.Segments[1].Value);
        Assert.Equal(2, plan.Segments.Count);
    }

    [Fact]
    public void Different_leads_become_separate_sentences()
    {
        var sentence = CueComposer.Sentence([Alert("power", "Power", 30), Alert("wisdom", "Wisdom", 10), Alert("roshan", "Roshan", 0, AlertKind.RoshanGuaranteed)]);

        Assert.Equal("Roshan is up. Wisdom in 10 seconds. Power in 30 seconds.", sentence);
    }

    [Fact]
    public void Custom_sounds_replace_speech_for_that_timer()
    {
        var custom = AudioOptions.Default with { Enabled = true, Sound = @"C:\sounds\rune.ogg", LeadSounds = new Dictionary<int, string> { [10] = @"C:\sounds\soon.wav" } };

        var plan = CueComposer.Compose([Alert("power", "Power", 10, audio: custom), Alert("wisdom", "Wisdom", 30)], chimes: true, voice: true);

        Assert.Equal(new[] { CueSegmentKind.Chime, CueSegmentKind.Speech, CueSegmentKind.File }, plan.Segments.Select(s => s.Kind));
        Assert.Equal("Wisdom in 30 seconds.", plan.Segments[1].Value);
        Assert.Equal(@"C:\sounds\soon.wav", plan.Segments[2].Value); // per-lead sound wins
    }

    [Theory]
    [InlineData(true, false, new[] { CueSegmentKind.Chime })]
    [InlineData(false, true, new[] { CueSegmentKind.Speech })]
    [InlineData(false, false, new[] { CueSegmentKind.Chime })] // never silent unless muted
    public void Chime_and_voice_toggles(bool chimes, bool voice, CueSegmentKind[] expected) =>
        Assert.Equal(expected, CueComposer.Compose([Alert("power", "Power", 30)], chimes, voice).Segments.Select(s => s.Kind));

    [Theory]
    [InlineData(10, "in 10 seconds")]
    [InlineData(60, "in 1 minute")]
    [InlineData(90, "in 90 seconds")]
    [InlineData(120, "in 2 minutes")]
    [InlineData(150, "in 2 minutes 30 seconds")]
    public void Lead_phrasing(int seconds, string expected) => Assert.Equal(expected, CueComposer.InTime(seconds));

    [Fact]
    public void Batcher_waits_for_the_merge_window_and_drops_stale_alerts()
    {
        var t0 = new DateTimeOffset(2026, 11, 26, 20, 0, 0, TimeSpan.Zero);
        var batcher = new AlertBatcher(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(6));

        batcher.Add([Alert("power", "Power", 30)], t0);
        batcher.Add([Alert("lotus", "Lotus", 30)], t0.AddSeconds(1));
        Assert.Null(batcher.TryTake(t0.AddSeconds(1.4)));
        Assert.Equal(2, batcher.TryTake(t0.AddSeconds(1.5))!.Value.Batch.Count);

        batcher.Add([Alert("wisdom", "Wisdom", 10)], t0);
        var stale = batcher.TryTake(t0.AddSeconds(7))!.Value;
        Assert.Empty(stale.Batch);
        Assert.Equal(1, stale.Dropped);
    }

    private static AlertEvent Alert(string id, string label, int lead, AlertKind kind = AlertKind.BeforeSpawn, AudioOptions? audio = null) =>
        new(id, label, kind, lead, 0, AlertScheduler.PriorityOf(id), audio ?? AudioOptions.Default with { Enabled = true });

    private static IReadOnlyList<AlertEvent> Step(AlertScheduler scheduler, double clock, ObjectiveState? objectives = null, bool turbo = false, bool paused = false) =>
        scheduler.Step(Defaults, new TimerContext(clock, turbo, DayNight.NaturalIsDay(clock), false, objectives), paused);

    private static List<AlertEvent> Run(AlertScheduler scheduler, double from, double to)
    {
        var all = new List<AlertEvent>();
        for (var clock = from; clock <= to + 1e-9; clock += 0.25)
        {
            all.AddRange(Step(scheduler, clock));
        }

        return all;
    }
}

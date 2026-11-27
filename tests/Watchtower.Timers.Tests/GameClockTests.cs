namespace Watchtower.Timers.Tests;

/// <summary>The HUD clock must stay within ±0.5 s of the real game clock between whole-second GSI updates.</summary>
public sealed class GameClockTests
{
    private readonly ManualClock _time = new();

    [Fact]
    public void Interpolates_between_whole_second_updates()
    {
        var clock = new GameClock(_time);
        clock.Observe(100, paused: false);

        _time.Advance(0.5);
        Assert.Equal(100.5, clock.Now!.Value, precision: 3);

        _time.Advance(0.4);
        clock.Observe(100, paused: false); // same second reported again (heartbeat): no reset
        Assert.Equal(100.9, clock.Now!.Value, precision: 3);
    }

    [Fact]
    public void Never_runs_more_than_a_second_ahead_when_updates_stop()
    {
        var clock = new GameClock(_time);
        clock.Observe(100, paused: false);

        _time.Advance(5);

        Assert.InRange(clock.Now!.Value, 100.99, 100.999);
    }

    [Fact]
    public void Tracks_a_replayed_match_within_half_a_second()
    {
        // GSI delivers each new second ~0.1-0.3 s late (throttle + buffer).
        var clock = new GameClock(_time);
        var real = -90.0;
        var maxError = 0.0;
        var random = new Random(42);
        for (var second = -90; second < 120; second++)
        {
            var delay = 0.1 + (random.NextDouble() * 0.2);
            _time.Advance(delay);
            real += delay;
            clock.Observe(second, paused: false);
            for (var step = 0; step < 4; step++)
            {
                var advance = (1 - delay) / 4;
                _time.Advance(advance);
                real += advance;
                maxError = Math.Max(maxError, Math.Abs(clock.Now!.Value - real));
            }
        }

        Assert.True(maxError <= 0.5, $"max error {maxError:0.000} s");
    }

    [Fact]
    public void Freezes_while_paused_and_resumes_smoothly()
    {
        var clock = new GameClock(_time);
        clock.Observe(180, paused: false);
        _time.Advance(0.3);
        clock.Observe(180, paused: true);

        _time.Advance(10);
        Assert.Equal(180, clock.Now);
        Assert.True(clock.IsPaused);

        clock.Observe(180, paused: false);
        _time.Advance(0.5);
        Assert.Equal(180.5, clock.Now!.Value, precision: 3);
    }

    [Fact]
    public void Jumps_backwards_reset_immediately()
    {
        var clock = new GameClock(_time);
        clock.Observe(600, paused: false);
        _time.Advance(0.7);

        clock.Observe(30, paused: false); // e.g. a replay restarted

        Assert.Equal(30, clock.Now!.Value, precision: 3);
    }

    [Fact]
    public void No_clock_outside_the_running_phases()
    {
        var clock = new GameClock(_time);
        clock.Observe(100, paused: false);

        clock.Observe(null, paused: false);

        Assert.Null(clock.Now);
    }

    [Theory]
    [InlineData(0.0, "0:00")]
    [InlineData(0.2, "0:01")]
    [InlineData(9.0, "0:09")]
    [InlineData(9.01, "0:10")]
    [InlineData(-3, "0:00")]
    [InlineData(125.5, "2:06")]
    public void Countdowns_round_up(double remaining, string expected) =>
        Assert.Equal(expected, GameTime.FormatCountdown(remaining));

    [Theory]
    [InlineData(-89.6, "-1:30")]
    [InlineData(-0.4, "-0:01")]
    [InlineData(0.99, "0:00")]
    [InlineData(754.98, "12:34")]
    public void Clock_rounds_down_like_dota(double clock, string expected) =>
        Assert.Equal(expected, GameTime.FormatClock(clock));

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(double seconds) => _ticks += (long)(seconds * TimeSpan.TicksPerSecond);
    }
}

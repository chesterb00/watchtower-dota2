namespace Watchtower.Timers;

/// <summary>
/// Smooth game clock between GSI updates. GSI reports whole seconds (<c>map.clock_time</c>); when the
/// reported second changes, the sub-second phase restarts, so the estimate tracks the real clock to within the
/// GSI delivery delay (~0.1 s). It never runs more than a second ahead of the last report (so it freezes if
/// updates stop), freezes while paused, and resets on any jump (reconnect, replay seek).
/// </summary>
public sealed class GameClock(TimeProvider? time = null)
{
    private const double MaxLead = 0.999;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private int? _reported;
    private long _phaseStart;
    private bool _paused;

    /// <summary>Feeds one GSI observation. Pass null when the game clock is not running (menus, draft).</summary>
    public void Observe(int? clockTime, bool paused)
    {
        var now = _time.GetTimestamp();
        lock (_gate)
        {
            if (clockTime is null)
            {
                _reported = null;
                return;
            }

            // A new second, a jump, or resuming from a pause restarts the sub-second phase.
            if (_reported != clockTime || (_paused && !paused))
            {
                _reported = clockTime;
                _phaseStart = now;
            }

            if (paused)
            {
                _phaseStart = now; // hold the phase at zero while paused
            }

            _paused = paused;
        }
    }

    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _paused;
            }
        }
    }

    /// <summary>Estimated current game clock in seconds, or null if no clock is running.</summary>
    public double? Now
    {
        get
        {
            lock (_gate)
            {
                if (_reported is not { } reported)
                {
                    return null;
                }

                if (_paused)
                {
                    return reported;
                }

                return reported + Math.Min(_time.GetElapsedTime(_phaseStart).TotalSeconds, MaxLead);
            }
        }
    }
}

/// <summary>Day/night helpers. Dota alternates 5-minute days and nights starting with day at 0:00.</summary>
public static class DayNight
{
    public const int PhaseSeconds = 300;

    public static bool NaturalIsDay(double clock) => clock < 0 || ((int)Math.Floor(clock / PhaseSeconds) % 2) == 0;

    /// <summary>
    /// Uses GSI's <c>map.daytime</c>, except during Nightstalker's forced night (if asked to ignore it), where
    /// the natural cycle decides. Falls back to the natural cycle when GSI says nothing.
    /// </summary>
    public static bool IsDay(bool? gsiDaytime, bool? nightstalkerNight, double clock, bool ignoreNightstalkerNight)
    {
        if (gsiDaytime is null || (ignoreNightstalkerNight && nightstalkerNight == true))
        {
            return NaturalIsDay(clock);
        }

        return gsiDaytime.Value;
    }
}

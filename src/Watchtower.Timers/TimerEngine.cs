namespace Watchtower.Timers;

public enum TimerRowState
{
    /// <summary>Counting down to the next spawn.</summary>
    Countdown,

    /// <summary>Within the "just spawned" window right after a spawn.</summary>
    Now,

    /// <summary>No countdown, just a status (e.g. "Roshan · alive").</summary>
    Status,
}

/// <summary>One HUD line.</summary>
public sealed record TimerRow(
    string Id,
    string Label,
    TimerRowState State,
    double? Remaining,
    string? Status,
    string? Detail,
    bool Urgent,
    bool Pinned)
{
    /// <summary>Text for the value column: "1:26", "NOW", or a status word.</summary>
    public string ValueText => State switch
    {
        TimerRowState.Now => "NOW",
        TimerRowState.Countdown => GameTime.FormatCountdown(Remaining ?? 0),
        _ => Status ?? string.Empty,
    };
}

/// <summary>What the engine needs to know about the moment being drawn.</summary>
public sealed record TimerContext(double Clock, bool Turbo, bool? GsiDaytime, bool? NightstalkerNight, ObjectiveState? Objectives = null)
{
    public ObjectiveState ObjectivesOrEmpty => Objectives ?? ObjectiveState.Empty;
}

/// <summary>
/// Turns the timer config and the current clock into HUD rows: soonest first, limited to
/// <see cref="DisplayOptions.MaxRows"/>, with Tormentor/Roshan rows pinned at the end.
/// </summary>
public static class TimerEngine
{
    public static IReadOnlyList<TimerRow> Evaluate(TimerConfig config, TimerContext context)
    {
        var display = config.Display;
        var countdowns = new List<TimerRow>();
        var pinned = new List<TimerRow>();

        foreach (var timer in config.Timers)
        {
            if (!timer.Enabled || !timer.Visible)
            {
                continue;
            }

            switch (timer.Kind)
            {
                case TimerKind.Schedule:
                    if (ScheduleRow(timer, context, display) is { } row)
                    {
                        countdowns.Add(row);
                    }

                    break;
                case TimerKind.Tormentor:
                    pinned.Add(TormentorRow(timer, context, display));
                    break;
                case TimerKind.Roshan:
                    pinned.AddRange(RoshanRows(timer, context, display));
                    break;
            }
        }

        return countdowns
            .OrderBy(r => r.Remaining)
            .ThenBy(r => r.Label, StringComparer.Ordinal)
            .Take(display.MaxRows)
            .Concat(pinned)
            .ToList();
    }

    /// <summary>Next spawn time (game clock) for a schedule timer, or null if it has no more.</summary>
    public static double? NextSpawn(TimerDefinition timer, double clock, bool turbo, int graceSeconds = 0)
    {
        if (timer.HideAfter is { } hideAfter && clock >= hideAfter)
        {
            return null;
        }

        var next = timer.ScheduleFor(turbo)?.Next(clock - graceSeconds);

        // A spawn that happens after the timer is hidden is never worth counting down to.
        return timer.HideAfter is { } limit && next > limit ? null : next;
    }

    private static TimerRow? ScheduleRow(TimerDefinition timer, TimerContext context, DisplayOptions display)
    {
        if (NextSpawn(timer, context.Clock, context.Turbo, display.JustSpawnedSeconds) is not { } next)
        {
            return null;
        }

        var remaining = next - context.Clock;
        var isNow = remaining <= 0;
        return new TimerRow(
            timer.Id,
            timer.Label,
            isNow ? TimerRowState.Now : TimerRowState.Countdown,
            Math.Max(0, remaining),
            null,
            null,
            Urgent: !isNow && remaining <= display.FlashUnderSeconds,
            Pinned: false);
    }

    private static TimerRow TormentorRow(TimerDefinition timer, TimerContext context, DisplayOptions display)
    {
        var side = SideFor(timer, context);
        var timings = timer.ObjectiveFor(context.Turbo) ?? new ObjectiveTimings(0, 0, null, null, null, null, null);
        var kills = context.ObjectivesOrEmpty.TormentorKills;
        var remaining = TormentorMath.NextSpawn(timings, kills, context.Clock) - context.Clock;
        if (remaining > 0)
        {
            var respawning = kills.Any(k => k <= context.Clock + 1e-9);
            return new TimerRow(
                timer.Id,
                timer.Label,
                TimerRowState.Countdown,
                remaining,
                null,
                respawning ? $"respawn · {side}" : side,
                remaining <= display.FlashUnderSeconds,
                Pinned: true);
        }

        return remaining > -display.JustSpawnedSeconds
            ? new TimerRow(timer.Id, timer.Label, TimerRowState.Now, 0, null, side, Urgent: false, Pinned: true)
            : new TimerRow(timer.Id, timer.Label, TimerRowState.Status, null, "up", side, Urgent: false, Pinned: true);
    }

    private static IEnumerable<TimerRow> RoshanRows(TimerDefinition timer, TimerContext context, DisplayOptions display)
    {
        var pit = SideFor(timer, context);
        var timings = timer.ObjectiveFor(context.Turbo) ?? new ObjectiveTimings(null, null, 0, 0, 0, 0, 0);
        var objectives = context.ObjectivesOrEmpty;
        var window = RoshanMath.Latest(timings, objectives.RoshanKills, context.Clock);
        var clock = context.Clock;

        yield return RoshanMath.Phase(window, clock) switch
        {
            RoshanPhase.Dead => new TimerRow(
                timer.Id,
                timer.Label,
                TimerRowState.Countdown,
                window!.MinRespawn - clock,
                null,
                $"window {GameTime.Format((int)Math.Round(window.MinRespawn))}–{GameTime.Format((int)Math.Round(window.MaxRespawn))}",
                window.MinRespawn - clock <= display.FlashUnderSeconds,
                Pinned: true),
            RoshanPhase.MaybeUp => new TimerRow(
                timer.Id,
                timer.Label,
                TimerRowState.Status,
                null,
                "≤" + GameTime.FormatCountdown(window!.MaxRespawn - clock),
                $"may be up · {pit}",
                Urgent: true,
                Pinned: true),
            _ => new TimerRow(timer.Id, timer.Label, TimerRowState.Status, null, "alive", pit, Urgent: false, Pinned: true),
        };

        if (window is not null && !objectives.LastAegisDenied && clock < window.AegisExpires)
        {
            var remaining = window.AegisExpires - clock;
            yield return new TimerRow(
                timer.Id + "-aegis",
                "Aegis",
                TimerRowState.Countdown,
                remaining,
                null,
                $"expires {GameTime.Format((int)Math.Round(window.AegisExpires))}",
                remaining <= display.FlashUnderSeconds,
                Pinned: true);
        }
    }

    private static string? SideFor(TimerDefinition timer, TimerContext context)
    {
        if (timer.Side is not { } side)
        {
            return null;
        }

        var isDay = DayNight.IsDay(context.GsiDaytime, context.NightstalkerNight, context.Clock, side.IgnoreNightstalkerNight);
        return isDay ? side.Day : side.Night;
    }
}

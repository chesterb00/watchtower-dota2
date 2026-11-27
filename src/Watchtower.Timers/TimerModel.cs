namespace Watchtower.Timers;

public enum TimerKind
{
    /// <summary>Runes, Wisdom, Lotus, stacks, pulls: purely clock-based.</summary>
    Schedule,

    /// <summary>First spawn by clock; respawn after a kill (kill tracking: Issue 5).</summary>
    Tormentor,

    /// <summary>Kill / Aegis / respawn-window tracking (Issue 5); pit by day/night.</summary>
    Roshan,
}

/// <summary>Validated, ready-to-use timer configuration.</summary>
public sealed record TimerConfig(string? Patch, DisplayOptions Display, AudioOptions AudioDefaults, IReadOnlyList<TimerDefinition> Timers);

public sealed record DisplayOptions(int MaxRows, int FlashUnderSeconds, int JustSpawnedSeconds)
{
    public static DisplayOptions Default { get; } = new(7, 10, 3);
}

public sealed record AudioOptions(bool Enabled, IReadOnlyList<int> Leads, double Volume, string? Sound, IReadOnlyDictionary<int, string> LeadSounds)
{
    public static AudioOptions Default { get; } = new(false, [60, 30, 10], 1.0, null, new Dictionary<int, string>());
}

public sealed record ObjectiveTimings(
    int? FirstSpawn,
    int? Respawn,
    int? BaseRespawn,
    int? RespawnVariance,
    int? DecrementPerKill,
    int? MinimumBase,
    int? Aegis);

public sealed record SideLabels(string Day, string Night, bool IgnoreNightstalkerNight);

public sealed record TimerDefinition(
    string Id,
    string Label,
    TimerKind Kind,
    bool Enabled,
    bool Visible,
    ISchedule? Schedule,
    ISchedule? TurboSchedule,
    int? HideAfter,
    ObjectiveTimings? Objective,
    ObjectiveTimings? TurboObjective,
    SideLabels? Side,
    AudioOptions Audio,
    bool AlertAtMaxRespawn = false)
{
    public ISchedule? ScheduleFor(bool turbo) => turbo ? TurboSchedule ?? Schedule : Schedule;

    public ObjectiveTimings? ObjectiveFor(bool turbo) => turbo ? TurboObjective ?? Objective : Objective;
}

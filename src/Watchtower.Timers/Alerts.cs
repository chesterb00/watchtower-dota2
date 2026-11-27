namespace Watchtower.Timers;

public enum AlertKind
{
    /// <summary>"Wisdom in 30 seconds".</summary>
    BeforeSpawn,

    /// <summary>"Roshan is up": the end of Roshan's respawn window.</summary>
    RoshanGuaranteed,
}

/// <summary>One sound alert that is due now.</summary>
public sealed record AlertEvent(
    string TimerId,
    string Label,
    AlertKind Kind,
    int LeadSeconds,
    double SpawnClock,
    int Priority,
    AudioOptions Audio);

/// <summary>
/// Decides which alerts fire as the game clock advances. An alert fires when the clock crosses
/// <c>spawn − lead</c>. Crossings more than <see cref="StaleSeconds"/> old are dropped (no burst of alerts after
/// Alt+Tab, a reconnect or starting mid-match), nothing fires while paused, and each alert fires at most once.
/// </summary>
public sealed class AlertScheduler
{
    public const double StaleSeconds = 2;

    private static readonly Dictionary<string, int> Priorities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["roshan"] = 0,
        ["tormentor"] = 1,
        ["wisdom"] = 2,
        ["power"] = 3,
        ["lotus"] = 4,
        ["bounty"] = 5,
        ["water"] = 6,
        ["stack"] = 7,
        ["pull"] = 8,
    };

    private readonly HashSet<(string TimerId, AlertKind Kind, double Spawn, int Lead)> _fired = [];
    private double? _lastClock;

    public static int PriorityOf(string timerId) => Priorities.GetValueOrDefault(timerId, 20);

    /// <summary>Forget the previous clock (e.g. the clock stopped); the next step only re-establishes it.</summary>
    public void Pause() => _lastClock = null;

    /// <summary>New match: forget everything.</summary>
    public void Reset()
    {
        _lastClock = null;
        _fired.Clear();
    }

    public IReadOnlyList<AlertEvent> Step(TimerConfig config, TimerContext context, bool paused)
    {
        var clock = context.Clock;
        if (paused || _lastClock is not { } last)
        {
            _lastClock = clock;
            return [];
        }

        if (clock < last - 60)
        {
            Reset(); // a different match or a replay restart
            _lastClock = clock;
            return [];
        }

        if (clock <= last)
        {
            return [];
        }

        var due = new List<AlertEvent>();
        var objectives = context.ObjectivesOrEmpty;
        foreach (var timer in config.Timers)
        {
            if (!timer.Enabled || !timer.Audio.Enabled)
            {
                continue;
            }

            switch (timer.Kind)
            {
                case TimerKind.Schedule:
                    foreach (var lead in timer.Audio.Leads)
                    {
                        if (TimerEngine.NextSpawn(timer, last + lead + 1e-6, context.Turbo) is { } spawn)
                        {
                            Consider(timer, AlertKind.BeforeSpawn, spawn, lead, last, clock, due);
                        }
                    }

                    break;

                case TimerKind.Tormentor when timer.ObjectiveFor(context.Turbo) is { } tormentor:
                    var next = TormentorMath.NextSpawn(tormentor, objectives.TormentorKills, clock);
                    foreach (var lead in timer.Audio.Leads)
                    {
                        Consider(timer, AlertKind.BeforeSpawn, next, lead, last, clock, due);
                    }

                    break;

                case TimerKind.Roshan when timer.ObjectiveFor(context.Turbo) is { } roshan:
                    if (RoshanMath.Latest(roshan, objectives.RoshanKills, clock) is { } window)
                    {
                        foreach (var lead in timer.Audio.Leads)
                        {
                            Consider(timer, AlertKind.BeforeSpawn, window.MinRespawn, lead, last, clock, due);
                        }

                        if (timer.AlertAtMaxRespawn)
                        {
                            Consider(timer, AlertKind.RoshanGuaranteed, window.MaxRespawn, 0, last, clock, due);
                        }
                    }

                    break;
            }
        }

        _lastClock = clock;
        return due.OrderBy(a => a.Priority).ThenBy(a => a.LeadSeconds).ToList();
    }

    private void Consider(TimerDefinition timer, AlertKind kind, double spawn, int lead, double last, double clock, List<AlertEvent> due)
    {
        var alertAt = spawn - lead;
        if (alertAt <= last || alertAt > clock || clock - alertAt > StaleSeconds)
        {
            return;
        }

        if (_fired.Add((timer.Id, kind, Math.Round(spawn, 3), lead)))
        {
            due.Add(new AlertEvent(timer.Id, timer.Label, kind, lead, spawn, PriorityOf(timer.Id), timer.Audio));
        }
    }
}

/// <summary>Where due alerts go (the audio manager, or a recorder in tests).</summary>
public interface IAlertSink
{
    void Enqueue(IReadOnlyList<AlertEvent> alerts);

    void Prewarm(IEnumerable<string> phrases);
}

/// <summary>
/// Collects alerts that arrive close together so they become one cue: a batch is released once the first
/// alert has waited <c>mergeWindow</c>; alerts older than <c>maxAge</c> at that point are dropped.
/// </summary>
public sealed class AlertBatcher(TimeSpan mergeWindow, TimeSpan maxAge)
{
    private readonly List<(AlertEvent Alert, DateTimeOffset At)> _pending = [];

    public int PendingCount => _pending.Count;

    public void Add(IEnumerable<AlertEvent> alerts, DateTimeOffset now) => _pending.AddRange(alerts.Select(a => (a, now)));

    /// <summary>The next batch if its merge window has closed, plus how many stale alerts were dropped.</summary>
    public (IReadOnlyList<AlertEvent> Batch, int Dropped)? TryTake(DateTimeOffset now)
    {
        if (_pending.Count == 0 || now - _pending[0].At < mergeWindow)
        {
            return null;
        }

        var batch = _pending.Where(p => now - p.At <= maxAge).Select(p => p.Alert).ToList();
        var dropped = _pending.Count - batch.Count;
        _pending.Clear();
        return (batch, dropped);
    }
}

public enum CueSegmentKind
{
    /// <summary>Synthesised chime; <see cref="CueSegment.Value"/> is the timer id (chooses the pitch).</summary>
    Chime,

    /// <summary>Spoken text, rendered with an offline Windows voice.</summary>
    Speech,

    /// <summary>A user-supplied .wav/.mp3/.ogg file.</summary>
    File,
}

public sealed record CueSegment(CueSegmentKind Kind, string Value, double Volume);

/// <summary>What to play for one batch of simultaneous alerts.</summary>
public sealed record CuePlan(IReadOnlyList<CueSegment> Segments, IReadOnlyList<AlertEvent> Alerts)
{
    public string Description => string.Join(" + ", Segments.Select(s => s.Kind == CueSegmentKind.Speech ? $"\"{s.Value}\"" : $"{s.Kind}:{Path.GetFileName(s.Value)}"));
}

/// <summary>
/// Turns alerts that arrive together into one tidy cue: a single chime, then one sentence per lead time
/// ("Power and Bounty in 30 seconds. Wisdom in 10 seconds."), highest priority first. Alerts with a custom
/// sound play that file instead of speech.
/// </summary>
public static class CueComposer
{
    public static CuePlan Compose(IReadOnlyList<AlertEvent> alerts, bool chimes, bool voice)
    {
        var ordered = alerts.OrderBy(a => a.Priority).ThenBy(a => a.LeadSeconds).ToList();
        var segments = new List<CueSegment>();
        var spoken = new List<AlertEvent>();
        var files = new List<CueSegment>();
        foreach (var alert in ordered)
        {
            var custom = alert.Audio.LeadSounds.GetValueOrDefault(alert.LeadSeconds) ?? alert.Audio.Sound;
            if (custom is not null)
            {
                files.Add(new CueSegment(CueSegmentKind.File, custom, alert.Audio.Volume));
            }
            else
            {
                spoken.Add(alert);
            }
        }

        if (spoken.Count > 0)
        {
            var volume = spoken.Max(a => a.Audio.Volume);
            if (chimes || !voice)
            {
                segments.Add(new CueSegment(CueSegmentKind.Chime, spoken[0].TimerId, volume));
            }

            if (voice)
            {
                segments.Add(new CueSegment(CueSegmentKind.Speech, Sentence(spoken), volume));
            }
        }

        segments.AddRange(files);
        return new CuePlan(segments, ordered);
    }

    /// <summary>"Power and Bounty in 30 seconds. Roshan is up."</summary>
    public static string Sentence(IReadOnlyList<AlertEvent> alerts)
    {
        var parts = new List<string>();
        foreach (var group in alerts.GroupBy(a => (a.Kind, a.LeadSeconds)).OrderBy(g => g.Min(a => a.Priority)))
        {
            var names = JoinNames(group.Select(a => a.Label).Distinct().ToList());
            parts.Add(group.Key.Kind == AlertKind.RoshanGuaranteed
                ? $"{names} is up."
                : $"{names} {InTime(group.Key.LeadSeconds)}.");
        }

        return string.Join(" ", parts);
    }

    public static string InTime(int seconds)
    {
        if (seconds <= 0)
        {
            return "now";
        }

        if (seconds % 60 == 0)
        {
            var minutes = seconds / 60;
            return minutes == 1 ? "in 1 minute" : $"in {minutes} minutes";
        }

        return seconds < 120
            ? $"in {seconds} seconds"
            : $"in {seconds / 60} minutes {seconds % 60} seconds";
    }

    private static string JoinNames(IReadOnlyList<string> names) => names.Count switch
    {
        0 => string.Empty,
        1 => names[0],
        _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
    };
}

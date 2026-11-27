namespace Watchtower.Timers;

public enum ObjectiveKind
{
    Roshan,
    Tormentor,
}

public enum ObjectiveSource
{
    /// <summary>The user pressed the kill hotkey.</summary>
    Hotkey,

    /// <summary>Detected from a GSI event (exact time).</summary>
    GameData,
}

public sealed record ObjectiveKill(ObjectiveKind Kind, double Clock, ObjectiveSource Source);

/// <summary>Immutable view of recorded kills, handed to the timer engine.</summary>
public sealed record ObjectiveState(IReadOnlyList<double> RoshanKills, IReadOnlyList<double> TormentorKills, bool LastAegisDenied)
{
    public static ObjectiveState Empty { get; } = new([], [], false);
}

/// <summary>
/// Remembers Roshan and Tormentor kills for the current match, with undo. A kill reported by GSI replaces a
/// nearby hotkey press (GSI time is exact); a hotkey press right after a GSI-detected kill is ignored.
/// </summary>
public sealed class ObjectiveTracker
{
    /// <summary>Hotkey and game-data reports of the same kill are merged if this close together.</summary>
    public const double MergeWindowSeconds = 45;

    private readonly List<ObjectiveKill> _kills = [];
    private bool _lastAegisDenied;

    public IReadOnlyList<ObjectiveKill> Kills => _kills;

    public ObjectiveState Snapshot() => new(
        _kills.Where(k => k.Kind == ObjectiveKind.Roshan).Select(k => k.Clock).Order().ToList(),
        _kills.Where(k => k.Kind == ObjectiveKind.Tormentor).Select(k => k.Clock).Order().ToList(),
        _lastAegisDenied);

    /// <summary>Records a kill. Returns false if it was merged into (or duplicated) an existing report.</summary>
    public bool RecordKill(ObjectiveKind kind, double clock, ObjectiveSource source)
    {
        var nearby = _kills.FindLastIndex(k => k.Kind == kind && Math.Abs(k.Clock - clock) <= MergeWindowSeconds);
        if (nearby >= 0)
        {
            var existing = _kills[nearby];
            if (source == ObjectiveSource.GameData && existing.Source == ObjectiveSource.Hotkey)
            {
                _kills[nearby] = existing with { Clock = clock, Source = ObjectiveSource.GameData };
            }

            return false;
        }

        _kills.Add(new ObjectiveKill(kind, clock, source));
        if (kind == ObjectiveKind.Roshan)
        {
            _lastAegisDenied = false;
        }

        return true;
    }

    public void MarkAegisDenied() => _lastAegisDenied = true;

    /// <summary>Removes the most recently recorded kill (any objective).</summary>
    public ObjectiveKill? Undo()
    {
        if (_kills.Count == 0)
        {
            return null;
        }

        var last = _kills[^1];
        _kills.RemoveAt(_kills.Count - 1);
        if (last.Kind == ObjectiveKind.Roshan)
        {
            _lastAegisDenied = false;
        }

        return last;
    }

    public void Reset()
    {
        _kills.Clear();
        _lastAegisDenied = false;
    }
}

/// <summary>Roshan's respawn window after the Nth kill (patch 7.42 rules, values from timers.jsonc).</summary>
public sealed record RoshanWindow(int KillNumber, double KilledAt, double MinRespawn, double MaxRespawn, double AegisExpires);

public enum RoshanPhase
{
    /// <summary>Never killed this match, or past the end of the respawn window.</summary>
    Alive,

    /// <summary>Dead, before the earliest respawn.</summary>
    Dead,

    /// <summary>Inside the respawn window: may already be up.</summary>
    MaybeUp,
}

public static class RoshanMath
{
    /// <summary>
    /// Base respawn shrinks by <c>decrementPerKill</c> for every kill after the first, down to <c>minimumBase</c>;
    /// the window then spans <c>respawnVariance</c> seconds (7.42: 8:00-11:00, 7:00-10:00, 6:00-9:00, then 5:00-8:00).
    /// </summary>
    public static RoshanWindow Window(ObjectiveTimings timings, int killNumber, double killedAt)
    {
        var baseRespawn = (double)(timings.BaseRespawn ?? 0) - (Math.Max(0, killNumber - 1) * (timings.DecrementPerKill ?? 0));
        baseRespawn = Math.Max(baseRespawn, timings.MinimumBase ?? 0);
        var min = killedAt + baseRespawn;
        return new RoshanWindow(killNumber, killedAt, min, min + (timings.RespawnVariance ?? 0), killedAt + (timings.Aegis ?? 0));
    }

    /// <summary>The window of the latest kill at or before <paramref name="clock"/>, or null if never killed.</summary>
    public static RoshanWindow? Latest(ObjectiveTimings timings, IReadOnlyList<double> kills, double clock)
    {
        RoshanWindow? latest = null;
        for (var i = 0; i < kills.Count && kills[i] <= clock + 1e-9; i++)
        {
            latest = Window(timings, i + 1, kills[i]);
        }

        return latest;
    }

    public static RoshanPhase Phase(RoshanWindow? window, double clock) => window switch
    {
        null => RoshanPhase.Alive,
        _ when clock < window.MinRespawn => RoshanPhase.Dead,
        _ when clock < window.MaxRespawn => RoshanPhase.MaybeUp,
        _ => RoshanPhase.Alive,
    };
}

public enum TormentorPhase
{
    NotSpawned,
    Up,
    Dead,
}

public static class TormentorMath
{
    /// <summary>When the Tormentor is next up: first spawn, or respawn after the latest kill.</summary>
    public static double NextSpawn(ObjectiveTimings timings, IReadOnlyList<double> kills, double clock)
    {
        var lastKill = kills.Where(k => k <= clock + 1e-9).DefaultIfEmpty(double.NaN).Max();
        return double.IsNaN(lastKill) ? timings.FirstSpawn ?? 0 : lastKill + (timings.Respawn ?? 0);
    }

    public static TormentorPhase Phase(ObjectiveTimings timings, IReadOnlyList<double> kills, double clock)
    {
        if (clock >= NextSpawn(timings, kills, clock))
        {
            return TormentorPhase.Up;
        }

        return kills.Any(k => k <= clock + 1e-9) ? TormentorPhase.Dead : TormentorPhase.NotSpawned;
    }
}

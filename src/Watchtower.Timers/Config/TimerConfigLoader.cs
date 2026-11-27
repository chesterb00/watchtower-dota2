using System.Text.Json;
using System.Text.RegularExpressions;

namespace Watchtower.Timers.Config;

public sealed record TimerConfigResult(TimerConfig? Config, IReadOnlyList<string> Errors)
{
    public bool IsValid => Config is not null && Errors.Count == 0;
}

/// <summary>
/// Parses timers.jsonc and validates every value, reporting all problems at once with their location
/// (e.g. <c>timers[2] "power": schedule.every must be greater than 0:00</c>).
/// </summary>
public static partial class TimerConfigLoader
{
    public static string DefaultConfigText { get; } = ReadResource("Watchtower.Timers.timers.default.jsonc");

    public static string SchemaText { get; } = ReadResource("Watchtower.Timers.timers.schema.json");

    /// <summary>The built-in 7.42 defaults (always valid; verified by tests).</summary>
    public static TimerConfig Defaults { get; } = Load(DefaultConfigText).Config
        ?? throw new InvalidOperationException("Built-in timer defaults are invalid.");

    public static TimerConfigResult Load(string text)
    {
        TimerConfigFile? file;
        try
        {
            file = JsonSerializer.Deserialize(text, TimerConfigJsonContext.Default.TimerConfigFile);
        }
        catch (JsonException ex)
        {
            var where = ex.LineNumber is { } line ? $" (line {line + 1})" : string.Empty;
            return new TimerConfigResult(null, [$"Not valid JSON{where}: {ex.Message.Split(" Path:")[0]}"]);
        }

        if (file is null)
        {
            return new TimerConfigResult(null, ["The file is empty."]);
        }

        var errors = new List<string>();
        var display = new DisplayOptions(
            RangeOrDefault(file.Display?.MaxRows, 1, 20, DisplayOptions.Default.MaxRows, "display.maxRows", errors),
            RangeOrDefault(file.Display?.FlashUnderSeconds, 0, 60, DisplayOptions.Default.FlashUnderSeconds, "display.flashUnderSeconds", errors),
            RangeOrDefault(file.Display?.JustSpawnedSeconds, 0, 30, DisplayOptions.Default.JustSpawnedSeconds, "display.justSpawnedSeconds", errors));
        var audioDefaults = CompileAudio(file.AudioDefaults, AudioOptions.Default, "audioDefaults", errors);

        if (file.Timers is not { Count: > 0 })
        {
            errors.Add("\"timers\" must list at least one timer.");
            return new TimerConfigResult(null, errors);
        }

        var timers = new List<TimerDefinition>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < file.Timers.Count; i++)
        {
            var entry = file.Timers[i];
            var where = $"timers[{i}]" + (entry?.Id is { Length: > 0 } id ? $" \"{id}\"" : string.Empty);
            if (entry is null)
            {
                errors.Add($"{where}: must be an object.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(entry.Id) || !IdPattern().IsMatch(entry.Id))
            {
                errors.Add($"{where}: \"id\" is required and may only use lower-case letters, digits, '-' and '_'.");
                continue;
            }

            if (!ids.Add(entry.Id))
            {
                errors.Add($"{where}: duplicate id \"{entry.Id}\".");
                continue;
            }

            var timer = CompileTimer(entry, audioDefaults, where, errors);
            if (timer is not null)
            {
                timers.Add(timer);
            }
        }

        return errors.Count == 0
            ? new TimerConfigResult(new TimerConfig(file.Patch, display, audioDefaults, timers), errors)
            : new TimerConfigResult(null, errors);
    }

    private static TimerDefinition? CompileTimer(TimerEntry entry, AudioOptions audioDefaults, string where, List<string> errors)
    {
        var kind = entry.Type?.Trim().ToLowerInvariant() switch
        {
            null or "" or "schedule" => TimerKind.Schedule,
            "tormentor" => TimerKind.Tormentor,
            "roshan" => TimerKind.Roshan,
            _ => (TimerKind?)null,
        };
        if (kind is null)
        {
            errors.Add($"{where}: unknown type \"{entry.Type}\" (use \"schedule\", \"tormentor\" or \"roshan\").");
            return null;
        }

        var before = errors.Count;
        var label = string.IsNullOrWhiteSpace(entry.Label) ? entry.Id! : entry.Label.Trim();
        var hideAfter = OptionalTime(entry.HideAfter, $"{where}: hideAfter", errors);
        var audio = CompileAudio(entry.Audio, audioDefaults, $"{where}: audio", errors);
        ISchedule? schedule = null;
        ISchedule? turboSchedule = null;
        ObjectiveTimings? objective = null;
        ObjectiveTimings? turboObjective = null;
        SideLabels? side = null;

        switch (kind)
        {
            case TimerKind.Schedule:
                if (entry.Schedule is null)
                {
                    errors.Add($"{where}: \"schedule\" is required.");
                    break;
                }

                schedule = CompileSchedule(entry.Schedule, $"{where}: schedule", errors);
                if (entry.Turbo is { } turbo)
                {
                    turboSchedule = CompileSchedule(Merge(entry.Schedule, turbo), $"{where}: turbo", errors);
                }

                break;

            case TimerKind.Tormentor:
                objective = new ObjectiveTimings(
                    RequiredTime(entry.FirstSpawn, $"{where}: firstSpawn", errors, min: 0),
                    RequiredTime(entry.Respawn, $"{where}: respawn", errors, min: 1),
                    null, null, null, null, null);
                turboObjective = entry.Turbo is { } tormentorTurbo
                    ? objective with
                    {
                        FirstSpawn = OptionalTime(tormentorTurbo.FirstSpawn, $"{where}: turbo.firstSpawn", errors) ?? objective.FirstSpawn,
                        Respawn = OptionalTime(tormentorTurbo.Respawn, $"{where}: turbo.respawn", errors) ?? objective.Respawn,
                    }
                    : null;
                side = CompileSide(entry.Side, "Radiant", "Dire");
                break;

            case TimerKind.Roshan:
                objective = new ObjectiveTimings(
                    null,
                    null,
                    RequiredTime(entry.BaseRespawn, $"{where}: baseRespawn", errors, min: 1),
                    OptionalTime(entry.RespawnVariance, $"{where}: respawnVariance", errors) ?? 0,
                    OptionalTime(entry.DecrementPerKill, $"{where}: decrementPerKill", errors) ?? 0,
                    OptionalTime(entry.MinimumBase, $"{where}: minimumBase", errors),
                    RequiredTime(entry.Aegis, $"{where}: aegis", errors, min: 1));
                if (entry.Turbo is { } roshanTurbo)
                {
                    turboObjective = objective with
                    {
                        BaseRespawn = OptionalTime(roshanTurbo.BaseRespawn, $"{where}: turbo.baseRespawn", errors) ?? objective.BaseRespawn,
                        RespawnVariance = OptionalTime(roshanTurbo.RespawnVariance, $"{where}: turbo.respawnVariance", errors) ?? objective.RespawnVariance,
                        DecrementPerKill = OptionalTime(roshanTurbo.DecrementPerKill, $"{where}: turbo.decrementPerKill", errors) ?? objective.DecrementPerKill,
                        MinimumBase = OptionalTime(roshanTurbo.MinimumBase, $"{where}: turbo.minimumBase", errors) ?? objective.MinimumBase,
                        Aegis = OptionalTime(roshanTurbo.Aegis, $"{where}: turbo.aegis", errors) ?? objective.Aegis,
                    };
                }

                side = CompileSide(entry.Side, "Top pit", "Bottom pit");
                break;
        }

        if (errors.Count != before)
        {
            return null;
        }

        return new TimerDefinition(
            entry.Id!,
            label,
            kind.Value,
            entry.Enabled ?? true,
            entry.Visible ?? true,
            schedule,
            turboSchedule,
            hideAfter,
            objective,
            turboObjective,
            side,
            audio,
            AlertAtMaxRespawn: kind == TimerKind.Roshan && (entry.AlertAtMaxRespawn ?? true));
    }

    private static ISchedule? CompileSchedule(ScheduleEntry entry, string where, List<string> errors)
    {
        switch (entry.Type?.Trim().ToLowerInvariant())
        {
            case "recurring":
                var first = OptionalTime(entry.First, $"{where}.first", errors) ?? 0;
                var every = RequiredTime(entry.Every, $"{where}.every", errors, min: 1);
                var until = OptionalTime(entry.Until, $"{where}.until", errors);
                if (until is { } u && u < first)
                {
                    errors.Add($"{where}.until must not be before \"first\".");
                }

                return every is { } e ? new RecurringSchedule(first, e, until) : null;

            case "list":
                if (entry.At is not { Count: > 0 })
                {
                    errors.Add($"{where}.at must list at least one time.");
                    return null;
                }

                var times = new List<int>();
                for (var i = 0; i < entry.At.Count; i++)
                {
                    if (OptionalTime(entry.At[i], $"{where}.at[{i}]", errors) is { } t)
                    {
                        times.Add(t);
                    }
                }

                return new ListSchedule(times.Distinct().Order().ToList());

            case "perminute":
                if (entry.AtSecond is not { Count: > 0 } || entry.AtSecond.Any(s => s is < 0 or > 59))
                {
                    errors.Add($"{where}.atSecond must list seconds between 0 and 59.");
                    return null;
                }

                return new PerMinuteSchedule(
                    entry.AtSecond.Distinct().Order().ToList(),
                    OptionalTime(entry.From, $"{where}.from", errors) ?? 0,
                    OptionalTime(entry.Until, $"{where}.until", errors));

            default:
                errors.Add($"{where}.type must be \"recurring\", \"list\" or \"perMinute\".");
                return null;
        }
    }

    private static ScheduleEntry Merge(ScheduleEntry schedule, TimeOverrides turbo) => new()
    {
        Type = schedule.Type,
        First = turbo.First ?? schedule.First,
        Every = turbo.Every ?? schedule.Every,
        From = turbo.From ?? schedule.From,
        Until = turbo.Until ?? schedule.Until,
        At = turbo.At ?? schedule.At,
        AtSecond = turbo.AtSecond ?? schedule.AtSecond,
    };

    private static SideLabels CompileSide(SideEntry? side, string day, string night) => new(
        string.IsNullOrWhiteSpace(side?.Day) ? day : side.Day.Trim(),
        string.IsNullOrWhiteSpace(side?.Night) ? night : side.Night.Trim(),
        side?.IgnoreNightstalkerNight ?? true);

    private static AudioOptions CompileAudio(AudioEntry? entry, AudioOptions fallback, string where, List<string> errors)
    {
        if (entry is null)
        {
            return fallback;
        }

        var leads = entry.Leads ?? [.. fallback.Leads];
        if (leads.Any(l => l is < 1 or > 600))
        {
            errors.Add($"{where}.leads must be seconds between 1 and 600.");
        }

        var volume = entry.Volume ?? fallback.Volume;
        if (volume is < 0 or > 1 || !double.IsFinite(volume))
        {
            errors.Add($"{where}.volume must be between 0 and 1.");
        }

        var leadSounds = new Dictionary<int, string>();
        foreach (var (key, path) in entry.LeadSounds ?? [])
        {
            if (!int.TryParse(key, out var seconds) || seconds is < 1 or > 600)
            {
                errors.Add($"{where}.leadSounds keys must be lead times in seconds (e.g. \"30\").");
                continue;
            }

            leadSounds[seconds] = path;
        }

        return new AudioOptions(
            entry.Enabled ?? fallback.Enabled,
            leads.Distinct().OrderDescending().ToList(),
            volume,
            string.IsNullOrWhiteSpace(entry.Sound) ? fallback.Sound : entry.Sound.Trim(),
            leadSounds.Count > 0 ? leadSounds : fallback.LeadSounds);
    }

    private static int? OptionalTime(string? text, string where, List<string> errors)
    {
        if (text is null)
        {
            return null;
        }

        if (GameTime.TryParse(text, out var seconds))
        {
            return seconds;
        }

        errors.Add($"{where}: \"{text}\" is not a time (use \"m:ss\" such as \"7:00\", or seconds).");
        return null;
    }

    private static int? RequiredTime(string? text, string where, List<string> errors, int min)
    {
        if (text is null)
        {
            errors.Add($"{where} is required.");
            return null;
        }

        var value = OptionalTime(text, where, errors);
        if (value is { } v && v < min)
        {
            errors.Add($"{where} must be at least {GameTime.Format(min)}.");
            return null;
        }

        return value;
    }

    private static int RangeOrDefault(int? value, int min, int max, int fallback, string where, List<string> errors)
    {
        if (value is null)
        {
            return fallback;
        }

        if (value < min || value > max)
        {
            errors.Add($"{where} must be between {min} and {max}.");
            return fallback;
        }

        return value.Value;
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(TimerConfigLoader).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded resource {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]*$")]
    private static partial Regex IdPattern();
}

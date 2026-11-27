using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Watchtower.Timers.Config;

public enum TimerConfigSource
{
    /// <summary>timers.jsonc loaded cleanly.</summary>
    File,

    /// <summary>timers.jsonc has errors; the last valid version from this session is in use.</summary>
    LastValid,

    /// <summary>timers.jsonc has errors and nothing valid was loaded yet; built-in defaults are in use.</summary>
    BuiltInDefaults,
}

public sealed record TimerConfigSnapshot(TimerConfig Config, TimerConfigSource Source, IReadOnlyList<string> Errors, DateTimeOffset LoadedAt);

/// <summary>
/// Owns <c>timers.jsonc</c> (+ <c>timers.schema.json</c> for editor autocompletion) in the config folder.
/// Writes the defaults on first run, reloads automatically when the file changes, and never lets a broken
/// edit take the HUD down: it keeps the last valid configuration and reports the errors.
/// </summary>
public sealed class TimerConfigStore : IDisposable
{
    public const string FileName = "timers.jsonc";
    public const string SchemaFileName = "timers.schema.json";

    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private FileSystemWatcher? _watcher;
    private ITimer? _debounce;
    private TimerConfigSnapshot _current;
    private TimerConfig? _lastValid;

    public TimerConfigStore(string configDirectory, ILogger<TimerConfigStore>? logger = null, TimeProvider? time = null)
    {
        _logger = logger ?? NullLogger<TimerConfigStore>.Instance;
        _time = time ?? TimeProvider.System;
        Directory = configDirectory;
        FilePath = Path.Combine(configDirectory, FileName);
        _current = new TimerConfigSnapshot(TimerConfigLoader.Defaults, TimerConfigSource.BuiltInDefaults, [], _time.GetUtcNow());
    }

    public string Directory { get; }

    public string FilePath { get; }

    /// <summary>Raised (on a worker thread) after every reload attempt.</summary>
    public event EventHandler<TimerConfigSnapshot>? Changed;

    public TimerConfigSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Creates missing files, loads, and (optionally) starts watching for edits.</summary>
    public TimerConfigSnapshot Start(bool watch = true)
    {
        System.IO.Directory.CreateDirectory(Directory);
        WriteIfDifferent(Path.Combine(Directory, SchemaFileName), TimerConfigLoader.SchemaText);
        if (!File.Exists(FilePath))
        {
            File.WriteAllText(FilePath, TimerConfigLoader.DefaultConfigText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            _logger.LogInformation("Wrote default {File} (patch 7.42)", FileName);
        }

        var snapshot = Reload();
        if (watch)
        {
            _watcher = new FileSystemWatcher(Directory, FileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            _watcher.Changed += (_, _) => ScheduleReload();
            _watcher.Created += (_, _) => ScheduleReload();
            _watcher.Renamed += (_, _) => ScheduleReload();
            _watcher.Deleted += (_, _) => ScheduleReload();
            _watcher.EnableRaisingEvents = true;
        }

        return snapshot;
    }

    /// <summary>Reads the file now. Missing file = defaults are written again.</summary>
    public TimerConfigSnapshot Reload()
    {
        string? text = null;
        string? readError = null;
        try
        {
            if (!File.Exists(FilePath))
            {
                File.WriteAllText(FilePath, TimerConfigLoader.DefaultConfigText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                _logger.LogInformation("{File} was deleted; restored the defaults", FileName);
            }

            text = File.ReadAllText(FilePath);
        }
        catch (IOException ex)
        {
            readError = $"Could not read {FileName}: {ex.Message}";
        }
        catch (UnauthorizedAccessException ex)
        {
            readError = $"Could not read {FileName}: {ex.Message}";
        }

        var result = text is null ? new TimerConfigResult(null, [readError!]) : TimerConfigLoader.Load(text);
        TimerConfigSnapshot snapshot;
        lock (_gate)
        {
            if (result.IsValid)
            {
                _lastValid = result.Config!;
                snapshot = new TimerConfigSnapshot(result.Config!, TimerConfigSource.File, [], _time.GetUtcNow());
            }
            else if (_lastValid is not null)
            {
                snapshot = new TimerConfigSnapshot(_lastValid, TimerConfigSource.LastValid, result.Errors, _time.GetUtcNow());
            }
            else
            {
                snapshot = new TimerConfigSnapshot(TimerConfigLoader.Defaults, TimerConfigSource.BuiltInDefaults, result.Errors, _time.GetUtcNow());
            }

            _current = snapshot;
        }

        if (snapshot.Errors.Count == 0)
        {
            _logger.LogInformation("Loaded {File}: {Count} timers (patch {Patch})", FileName, snapshot.Config.Timers.Count, snapshot.Config.Patch ?? "?");
        }
        else
        {
            _logger.LogWarning("{File} has {Count} problem(s); using {Source}. First: {Error}", FileName, snapshot.Errors.Count, snapshot.Source, snapshot.Errors[0]);
        }

        Changed?.Invoke(this, snapshot);
        return snapshot;
    }

    /// <summary>
    /// Validates <paramref name="text"/> and, only if it is valid, backs up the current file (.bak), writes the
    /// new one and reloads. Returns the validation errors (empty on success).
    /// </summary>
    public IReadOnlyList<string> Save(string text)
    {
        var result = TimerConfigLoader.Load(text);
        if (!result.IsValid)
        {
            return result.Errors;
        }

        if (File.Exists(FilePath))
        {
            File.Copy(FilePath, FilePath + ".bak", overwrite: true);
        }

        File.WriteAllText(FilePath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Reload();
        return [];
    }

    /// <summary>Current file text (for the editor and for export).</summary>
    public string ReadText() => File.Exists(FilePath) ? File.ReadAllText(FilePath) : TimerConfigLoader.DefaultConfigText;

    /// <summary>Replaces timers.jsonc with the built-in defaults, keeping a backup of the old file.</summary>
    public TimerConfigSnapshot RestoreDefaults()
    {
        if (File.Exists(FilePath))
        {
            File.Copy(FilePath, FilePath + ".bak", overwrite: true);
        }

        File.WriteAllText(FilePath, TimerConfigLoader.DefaultConfigText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return Reload();
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
    }

    private void ScheduleReload()
    {
        lock (_gate)
        {
            _debounce?.Dispose();
            _debounce = _time.CreateTimer(_ => SafeReload(), null, Debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void SafeReload()
    {
        try
        {
            Reload();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Reloading {File} failed", FileName);
        }
    }

    private static void WriteIfDifferent(string path, string content)
    {
        if (!File.Exists(path) || File.ReadAllText(path) != content)
        {
            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
    }
}

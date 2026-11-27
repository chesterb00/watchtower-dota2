using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Watchtower.Core.Configuration;

/// <summary>
/// Loads and saves <c>settings.json</c>. Saves are atomic (temp file + replace), and a corrupt file is
/// moved aside as <c>settings.json.corrupt-yyyyMMdd-HHmmss</c> before defaults are written, so a bad
/// hand edit is never silently lost.
/// </summary>
public sealed class SettingsStore
{
    // Relaxed escaping keeps hand-edited values readable ("Ctrl+Shift+F9", not "Ctrl+Shift+F9").
    // Safe here: the file is local config, never embedded in HTML.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = SettingsJsonContext.Default,
    };

    private static readonly JsonTypeInfo<AppSettings> SettingsTypeInfo =
        (JsonTypeInfo<AppSettings>)JsonOptions.GetTypeInfo(typeof(AppSettings));

    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();

    public SettingsStore(string path, ILogger<SettingsStore>? logger = null, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FilePath = path;
        _logger = logger ?? NullLogger<SettingsStore>.Instance;
        _time = time ?? TimeProvider.System;
    }

    public string FilePath { get; }

    public AppSettings Load()
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath))
            {
                _logger.LogInformation("No settings file yet; writing defaults");
                return SaveCore(new AppSettings());
            }

            try
            {
                var json = File.ReadAllText(FilePath);
                var settings = JsonSerializer.Deserialize(json, SettingsTypeInfo)
                    ?? throw new JsonException("settings.json contains null");
                if (settings.SchemaVersion > AppSettings.CurrentSchemaVersion)
                {
                    _logger.LogWarning(
                        "settings.json schema {FileVersion} is newer than supported {Supported}; unknown values are ignored",
                        settings.SchemaVersion,
                        AppSettings.CurrentSchemaVersion);
                }

                return settings.Normalize();
            }
            catch (JsonException ex)
            {
                var backup = FilePath + ".corrupt-" + _time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                File.Move(FilePath, backup, overwrite: true);
                _logger.LogError(ex, "settings.json was invalid and was moved to {Backup}; defaults restored", Path.GetFileName(backup));
                return SaveCore(new AppSettings());
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            SaveCore(settings);
        }
    }

    private AppSettings SaveCore(AppSettings settings)
    {
        settings.Normalize();
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, SettingsTypeInfo));
        File.Move(temp, FilePath, overwrite: true);
        return settings;
    }
}

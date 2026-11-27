using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Watchtower.Core.Configuration;

/// <summary>
/// Export/import of Watchtower settings plus timers.jsonc as one JSON file, for backups or a second PC.
/// Secrets and machine-specific values are never exported and never overwritten on import: the GSI auth
/// token and port, the Dota folder override, the STRATZ token, and the audio output device.
/// </summary>
public static class SettingsBundle
{
    public const string FormatName = "watchtower-settings";
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = SettingsJsonContext.Default,
    };

    public static string Create(AppSettings settings, string timersJsonc, DateTimeOffset exportedAt)
    {
        var portable = Clone(settings);
        StripMachineSpecific(portable);
        var bundle = new JsonObject
        {
            ["format"] = FormatName,
            ["version"] = FormatVersion,
            ["exportedAt"] = exportedAt.ToString("O", CultureInfo.InvariantCulture),
            ["settings"] = JsonSerializer.SerializeToNode(portable, typeof(AppSettings), Options),
            ["timersJsonc"] = timersJsonc,
        };
        return bundle.ToJsonString(Options);
    }

    public static bool TryRead(string json, out AppSettings? settings, out string? timersJsonc, out string? error)
    {
        settings = null;
        timersJsonc = null;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || (string?)root["format"] != FormatName)
            {
                error = "This is not a Watchtower settings export.";
                return false;
            }

            if ((int?)root["version"] is not { } version || version > FormatVersion)
            {
                error = "This export was made by a newer Watchtower version.";
                return false;
            }

            settings = root["settings"]?.Deserialize(typeof(AppSettings), Options) as AppSettings ?? new AppSettings();
            settings.Normalize();
            timersJsonc = (string?)root["timersJsonc"];
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            error = "The file could not be read: " + ex.Message;
            return false;
        }
    }

    /// <summary>Copies everything portable from <paramref name="imported"/> into <paramref name="target"/>.</summary>
    public static void ApplyPortable(AppSettings imported, AppSettings target)
    {
        target.Hotkeys = imported.Hotkeys;
        target.Overlay = imported.Overlay;
        target.Draft = imported.Draft;
        target.Diagnostics = imported.Diagnostics;
        target.Audio = new AudioSettings
        {
            OutputDeviceId = target.Audio.OutputDeviceId,
            OutputDeviceName = target.Audio.OutputDeviceName,
            MasterVolume = imported.Audio.MasterVolume,
            Muted = imported.Audio.Muted,
            VoiceCues = imported.Audio.VoiceCues,
            Chimes = imported.Audio.Chimes,
        };
        target.Normalize();
    }

    /// <summary>Resets everything portable to defaults, keeping secrets and machine-specific values.</summary>
    public static void ResetPortable(AppSettings target) => ApplyPortable(new AppSettings(), target);

    private static AppSettings Clone(AppSettings settings) =>
        (AppSettings)JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, typeof(AppSettings), Options), typeof(AppSettings), Options)!;

    private static void StripMachineSpecific(AppSettings settings)
    {
        settings.Gsi = new GsiSettings { AuthToken = null };
        settings.Data = new DataSettings();
        settings.Audio.OutputDeviceId = null;
        settings.Audio.OutputDeviceName = null;
    }
}

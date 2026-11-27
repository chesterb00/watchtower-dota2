using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Watchtower.Timers.Config;

// Raw shape of timers.jsonc. Everything is optional here; TimerConfigLoader validates and applies defaults.
#pragma warning disable CA1002 // Lists are fine for JSON DTOs.

public sealed class TimerConfigFile
{
    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    public int? SchemaVersion { get; set; }

    public string? Patch { get; set; }

    public DisplayEntry? Display { get; set; }

    public AudioEntry? AudioDefaults { get; set; }

    public List<TimerEntry>? Timers { get; set; }
}

public sealed class DisplayEntry
{
    public int? MaxRows { get; set; }

    public int? FlashUnderSeconds { get; set; }

    public int? JustSpawnedSeconds { get; set; }
}

public sealed class AudioEntry
{
    public bool? Enabled { get; set; }

    public List<int>? Leads { get; set; }

    public double? Volume { get; set; }

    public string? Sound { get; set; }

    public Dictionary<string, string>? LeadSounds { get; set; }
}

public sealed class TimerEntry
{
    public string? Id { get; set; }

    public string? Label { get; set; }

    public string? Type { get; set; }

    public bool? Enabled { get; set; }

    public bool? Visible { get; set; }

    public ScheduleEntry? Schedule { get; set; }

    public TimeOverrides? Turbo { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? HideAfter { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? FirstSpawn { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? Respawn { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? BaseRespawn { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? RespawnVariance { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? DecrementPerKill { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? MinimumBase { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? Aegis { get; set; }

    public SideEntry? Side { get; set; }

    public AudioEntry? Audio { get; set; }

    /// <summary>Roshan only: also announce when the respawn window ends ("Roshan is up").</summary>
    public bool? AlertAtMaxRespawn { get; set; }
}

public sealed class ScheduleEntry
{
    public string? Type { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? First { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? Every { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? From { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? Until { get; set; }

    [JsonConverter(typeof(FlexibleTimeListConverter))]
    public List<string>? At { get; set; }

    public List<int>? AtSecond { get; set; }
}

/// <summary>Turbo values; any field set here replaces the normal one.</summary>
public sealed class TimeOverrides
{
    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? First { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? Every { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? From { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? Until { get; set; }

    [JsonConverter(typeof(FlexibleTimeListConverter))]
    public List<string>? At { get; set; }

    public List<int>? AtSecond { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? FirstSpawn { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? Respawn { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? BaseRespawn { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? RespawnVariance { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? DecrementPerKill { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? MinimumBase { get; set; }

    [JsonConverter(typeof(FlexibleTimeConverter))]
    public string? Aegis { get; set; }
}

public sealed class SideEntry
{
    public string? Day { get; set; }

    public string? Night { get; set; }

    public bool? IgnoreNightstalkerNight { get; set; }
}

#pragma warning restore CA1002

/// <summary>Reads a time written either as a string ("7:00") or a number (420).</summary>
public sealed class FlexibleTimeConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number => reader.GetDouble().ToString(CultureInfo.InvariantCulture),
            JsonTokenType.Null => null,
            _ => throw new JsonException("Expected a time such as \"7:00\" or a number of seconds"),
        };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}

public sealed class FlexibleTimeListConverter : JsonConverter<List<string>?>
{
    public override List<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("Expected a list of times");
        }

        var item = new FlexibleTimeConverter();
        var list = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            list.Add(item.Read(ref reader, typeof(string), options) ?? string.Empty);
        }

        return list;
    }

    public override void Write(Utf8JsonWriter writer, List<string>? value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value ?? [])
        {
            writer.WriteStringValue(item);
        }

        writer.WriteEndArray();
    }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TimerConfigFile))]
internal sealed partial class TimerConfigJsonContext : JsonSerializerContext;

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Watchtower.Timers.Config;

/// <summary>
/// Reads timers.jsonc into its editable form and writes it back (used by the Settings timer editor and by
/// import). Writing keeps every known setting; hand-written comments are replaced by a standard header.
/// </summary>
public static class TimerConfigWriter
{
    public const string Header =
        "// Watchtower timers. Saved from Settings; you can also edit this file directly (changes apply immediately).\n" +
        "// Times are \"m:ss\" strings or seconds on the game clock. Field reference: timers.schema.json next to this file.\n" +
        "// Delete this file to get the patch 7.42 defaults back.\n";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = TimerConfigJsonContext.Default,
    };

    private static readonly JsonTypeInfo<TimerConfigFile> FileTypeInfo =
        (JsonTypeInfo<TimerConfigFile>)WriteOptions.GetTypeInfo(typeof(TimerConfigFile));

    /// <summary>Parses the raw (editable) form. Null if the text is not valid JSON.</summary>
    public static TimerConfigFile? Parse(string text)
    {
        try
        {
            return JsonSerializer.Deserialize(text, TimerConfigJsonContext.Default.TimerConfigFile);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Write(TimerConfigFile file)
    {
        file.Schema ??= "./" + TimerConfigStore.SchemaFileName;
        file.SchemaVersion ??= 1;
        return Header + JsonSerializer.Serialize(file, FileTypeInfo) + "\n";
    }

    /// <summary>Parses "60, 30, 10" into lead times; null (with an error) if anything is invalid.</summary>
    public static List<int>? ParseLeads(string text, out string? error)
    {
        error = null;
        var leads = new List<int>();
        foreach (var part in text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 600)
            {
                error = $"\"{part}\" is not a warning time (use seconds between 1 and 600, e.g. 60, 30, 10).";
                return null;
            }

            leads.Add(seconds);
        }

        return leads.Distinct().OrderDescending().ToList();
    }

    public static string FormatLeads(IEnumerable<int> leads) => string.Join(", ", leads);
}

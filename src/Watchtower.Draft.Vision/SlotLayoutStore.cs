using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Watchtower.Draft.Vision;

/// <summary>
/// Calibrated slot layouts per resolution, in <c>roi-profiles.json</c> next to settings.json. Lookup:
/// the exact resolution, else one with the same aspect ratio (the HUD scales with height), else the
/// built-in default.
/// </summary>
public sealed class SlotLayoutStore
{
    public const string FileName = "roi-profiles.json";

    private readonly ILogger _log;
    private readonly Lock _gate = new();
    private Dictionary<string, SlotLayout> _profiles = new(StringComparer.OrdinalIgnoreCase);

    public SlotLayoutStore(string configDirectory, ILogger? logger = null)
    {
        Path = System.IO.Path.Combine(configDirectory, FileName);
        _log = logger ?? NullLogger.Instance;
        Load();
    }

    public event EventHandler? Changed;

    public string Path { get; }

    public IReadOnlyDictionary<string, SlotLayout> Profiles
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, SlotLayout>(_profiles, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public static string Key(int width, int height) => string.Create(CultureInfo.InvariantCulture, $"{width}x{height}");

    /// <summary>The layout for a game area, and where it came from ("calibrated", "same aspect: 2560x1440", "default").</summary>
    public (SlotLayout Layout, string Source) For(int width, int height)
    {
        lock (_gate)
        {
            if (_profiles.TryGetValue(Key(width, height), out var exact))
            {
                return (exact, "calibrated for " + Key(width, height));
            }

            var aspect = (double)width / height;
            foreach (var (key, layout) in _profiles.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (TryParseKey(key, out var w, out var h) && Math.Abs(((double)w / h) - aspect) < 0.01)
                {
                    return (layout, "calibrated for " + key + " (same aspect ratio)");
                }
            }

            return (SlotLayout.Default, "default (not calibrated yet)");
        }
    }

    public void Save(int width, int height, SlotLayout layout)
    {
        if (layout.Validate() is { } problem)
        {
            throw new ArgumentException($"The slot layout is not usable: {problem}.", nameof(layout));
        }

        lock (_gate)
        {
            _profiles[Key(width, height)] = layout;
            Write();
        }

        _log.LogInformation("Saved the draft slot calibration for {Resolution}", Key(width, height));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Remove(int width, int height)
    {
        bool removed;
        lock (_gate)
        {
            removed = _profiles.Remove(Key(width, height));
            if (removed)
            {
                Write();
            }
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    private static bool TryParseKey(string key, out int width, out int height)
    {
        width = height = 0;
        var parts = key.Split('x');
        return parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out width)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out height)
            && width > 0 && height > 0;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return;
            }

            var file = JsonSerializer.Deserialize(File.ReadAllText(Path), SlotLayoutJsonContext.Default.SlotLayoutFile);
            var valid = new Dictionary<string, SlotLayout>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, layout) in file?.Profiles ?? [])
            {
                if (TryParseKey(key, out _, out _) && layout.Validate() is null)
                {
                    valid[key] = layout;
                }
                else
                {
                    _log.LogWarning("Ignoring an unusable slot calibration for {Resolution}", key);
                }
            }

            _profiles = valid;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.LogWarning(ex, "{File} could not be read; using the default slot layout", FileName);
        }
    }

    private void Write()
    {
        var file = new SlotLayoutFile { Profiles = new Dictionary<string, SlotLayout>(_profiles, StringComparer.OrdinalIgnoreCase) };
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(file, SlotLayoutJsonContext.Default.SlotLayoutFile));
        File.Move(temp, Path, overwrite: true);
    }
}

internal sealed class SlotLayoutFile
{
    public int FormatVersion { get; set; } = 1;

    public Dictionary<string, SlotLayout> Profiles { get; set; } = [];
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(SlotLayoutFile))]
internal sealed partial class SlotLayoutJsonContext : JsonSerializerContext;

using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Watchtower.Draft.Data;

/// <summary>One hero from the public hero constants. Ids are Valve's, shared by OpenDota, STRATZ and GSI.</summary>
public sealed partial record HeroDefinition
{
    public const string NpcPrefix = "npc_dota_hero_";

    public required int Id { get; init; }

    /// <summary>Internal name, e.g. <c>npc_dota_hero_antimage</c> (what GSI reports).</summary>
    public required string NpcName { get; init; }

    /// <summary>Short name, e.g. <c>antimage</c>: icon file name. Always matches <c>[a-z0-9_]+</c>.</summary>
    public required string ShortName { get; init; }

    /// <summary>Localized name, e.g. "Anti-Mage".</summary>
    public required string DisplayName { get; init; }

    public string PrimaryAttribute { get; init; } = string.Empty;

    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>Path of the portrait on Valve's CDN, e.g. <c>/apps/dota2/images/dota_react/heroes/antimage.png</c>.</summary>
    public string? IconPath { get; init; }

    [JsonIgnore]
    public bool IsCarry => Roles.Contains("Carry", StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public bool IsSupport => Roles.Contains("Support", StringComparer.OrdinalIgnoreCase);

    /// <summary>True for names safe to use as file names and URL segments.</summary>
    public static bool IsValidShortName(string? name) => name is { Length: > 0 and <= 64 } && ShortNamePattern().IsMatch(name);

    [GeneratedRegex("^[a-z0-9_]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ShortNamePattern();
}

/// <summary>The hero list, cached in <c>cache/meta/heroes.json</c>.</summary>
public sealed class HeroCatalog
{
    public const int CurrentFormatVersion = 1;

    private Dictionary<int, HeroDefinition>? _byId;
    private Dictionary<string, HeroDefinition>? _byName;

    public int FormatVersion { get; set; } = CurrentFormatVersion;

    public string Source { get; set; } = MetaSources.OpenDota;

    public DateTimeOffset FetchedAt { get; set; }

    public List<HeroDefinition> Heroes { get; set; } = [];

    public HeroDefinition? Find(int id) => (_byId ??= Heroes.ToDictionary(h => h.Id)).GetValueOrDefault(id);

    /// <summary>Finds a hero by short name (<c>antimage</c>) or internal name (<c>npc_dota_hero_antimage</c>).</summary>
    public HeroDefinition? FindByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        _byName ??= Heroes.ToDictionary(h => h.ShortName, StringComparer.OrdinalIgnoreCase);
        var key = name.StartsWith(HeroDefinition.NpcPrefix, StringComparison.OrdinalIgnoreCase) ? name[HeroDefinition.NpcPrefix.Length..] : name;
        return _byName.GetValueOrDefault(key);
    }

    /// <summary>
    /// Finds a hero from what a person types: id, short or internal name, display name ignoring case,
    /// spaces and punctuation ("natures prophet"), or an unambiguous start of one ("crystal").
    /// </summary>
    public HeroDefinition? Resolve(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        if (int.TryParse(trimmed, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            return Find(id);
        }

        if (FindByName(trimmed) is { } byName)
        {
            return byName;
        }

        var key = Simplify(trimmed);
        if (key.Length == 0)
        {
            return null;
        }

        var exact = Heroes.Where(h => Simplify(h.DisplayName) == key || Simplify(h.ShortName) == key).ToList();
        if (exact.Count == 1)
        {
            return exact[0];
        }

        var prefix = Heroes.Where(h => Simplify(h.DisplayName).StartsWith(key, StringComparison.Ordinal) || Simplify(h.ShortName).StartsWith(key, StringComparison.Ordinal)).ToList();
        return prefix.Count == 1 ? prefix[0] : null;
    }

    private static string Simplify(string text) =>
        new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}

public static class MetaSources
{
    public const string OpenDota = "opendota";
    public const string Stratz = "stratz";

    public static string DisplayName(string? source) => source switch
    {
        Stratz => "STRATZ",
        OpenDota => "OpenDota",
        _ => source ?? "unknown",
    };
}

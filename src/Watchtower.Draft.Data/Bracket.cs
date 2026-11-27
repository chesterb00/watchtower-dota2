using System.Text.Json.Serialization;

namespace Watchtower.Draft.Data;

/// <summary>Rank brackets in the pairs both STRATZ and the draft assistant use.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Bracket>))]
public enum Bracket
{
    All,
    HeraldGuardian,
    CrusaderArchon,
    LegendAncient,
    DivineImmortal,
}

public static class Brackets
{
    public static IReadOnlyList<Bracket> Every { get; } =
        [Bracket.All, Bracket.HeraldGuardian, Bracket.CrusaderArchon, Bracket.LegendAncient, Bracket.DivineImmortal];

    public static string DisplayName(this Bracket bracket) => bracket switch
    {
        Bracket.HeraldGuardian => "Herald – Guardian",
        Bracket.CrusaderArchon => "Crusader – Archon",
        Bracket.LegendAncient => "Legend – Ancient",
        Bracket.DivineImmortal => "Divine – Immortal",
        _ => "All brackets",
    };

    /// <summary>File name stem in the dataset cache.</summary>
    public static string FileStem(this Bracket bracket) => bracket switch
    {
        Bracket.HeraldGuardian => "herald-guardian",
        Bracket.CrusaderArchon => "crusader-archon",
        Bracket.LegendAncient => "legend-ancient",
        Bracket.DivineImmortal => "divine-immortal",
        _ => "all",
    };

    /// <summary>Parses an enum name ("DivineImmortal") or file stem ("divine-immortal"); defaults to <see cref="Bracket.All"/>.</summary>
    public static Bracket ParseOrDefault(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Bracket.All;
        }

        var trimmed = text.Trim();
        if (Enum.TryParse<Bracket>(trimmed, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !int.TryParse(trimmed, out _))
        {
            return parsed;
        }

        return Every.FirstOrDefault(b => string.Equals(b.FileStem(), trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>OpenDota medal numbers (1 = Herald ... 8 = Immortal) in this bracket; empty for All.</summary>
    public static IReadOnlyList<int> OpenDotaMedals(this Bracket bracket) => bracket switch
    {
        Bracket.HeraldGuardian => [1, 2],
        Bracket.CrusaderArchon => [3, 4],
        Bracket.LegendAncient => [5, 6],
        Bracket.DivineImmortal => [7, 8],
        _ => [],
    };

    /// <summary>STRATZ <c>RankBracketBasicEnum</c> value; null for All (no filter).</summary>
    public static string? StratzBasicBracket(this Bracket bracket) => bracket switch
    {
        Bracket.HeraldGuardian => "HERALD_GUARDIAN",
        Bracket.CrusaderArchon => "CRUSADER_ARCHON",
        Bracket.LegendAncient => "LEGEND_ANCIENT",
        Bracket.DivineImmortal => "DIVINE_IMMORTAL",
        _ => null,
    };

    /// <summary>STRATZ <c>RankBracket</c> values; empty for All (no filter).</summary>
    public static IReadOnlyList<string> StratzRankBrackets(this Bracket bracket) => bracket switch
    {
        Bracket.HeraldGuardian => ["HERALD", "GUARDIAN"],
        Bracket.CrusaderArchon => ["CRUSADER", "ARCHON"],
        Bracket.LegendAncient => ["LEGEND", "ANCIENT"],
        Bracket.DivineImmortal => ["DIVINE", "IMMORTAL"],
        _ => [],
    };
}

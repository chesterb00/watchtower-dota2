using System.Text.Json.Serialization;

namespace Watchtower.Draft.Data.Storage;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(MetaDataset))]
[JsonSerializable(typeof(MetaDatasetHeader))]
[JsonSerializable(typeof(HeroCatalog))]
[JsonSerializable(typeof(HeroProfiles))]
internal sealed partial class MetaJsonContext : JsonSerializerContext;

/// <summary>The dataset fields before the hero list: enough for status displays without loading everything.</summary>
public sealed class MetaDatasetHeader
{
    public int FormatVersion { get; set; }

    public string Source { get; set; } = string.Empty;

    public Bracket Bracket { get; set; }

    public string Patch { get; set; } = string.Empty;

    public DateTimeOffset FetchedAt { get; set; }

    public bool MatchupsAreBracketSpecific { get; set; }

    public bool HasSynergy { get; set; }

    public bool PositionsAreEstimated { get; set; }

    public int HeroCount { get; set; }
}

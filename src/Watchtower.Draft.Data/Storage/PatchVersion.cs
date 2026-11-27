using System.Globalization;
using System.Text.RegularExpressions;

namespace Watchtower.Draft.Data.Storage;

/// <summary>Dota patch names such as "7.42" or "7.41c", ordered by version.</summary>
public readonly partial record struct PatchVersion(int Major, int Minor, char Letter) : IComparable<PatchVersion>
{
    public const string UnknownFolder = "unknown";

    public static bool TryParse(string? text, out PatchVersion version)
    {
        var match = text is null ? Match.Empty : Pattern().Match(text.Trim());
        if (!match.Success)
        {
            version = default;
            return false;
        }

        version = new PatchVersion(
            int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            match.Groups[3].Success && match.Groups[3].Length == 1 ? match.Groups[3].Value[0] : '\0');
        return true;
    }

    /// <summary>The cache folder name for a patch: the canonical name, or "unknown" for anything unexpected.</summary>
    public static string FolderName(string? patch) => TryParse(patch, out var version) ? version.ToString() : UnknownFolder;

    public int CompareTo(PatchVersion other) =>
        Major != other.Major ? Major.CompareTo(other.Major)
        : Minor != other.Minor ? Minor.CompareTo(other.Minor)
        : Letter.CompareTo(other.Letter);

    public override string ToString() =>
        Letter == '\0' ? $"{Major}.{Minor:00}" : $"{Major}.{Minor:00}{Letter}";

    [GeneratedRegex(@"^(\d{1,2})\.(\d{1,3})([a-z])?$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

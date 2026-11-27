using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.Draft.Data.Http;

namespace Watchtower.Draft.Data.Icons;

/// <summary>
/// Hero portraits from Valve's CDN, cached as <c>cache/meta/icons/&lt;short&gt;.png</c>. They become the
/// portrait matcher's templates (Issue 11). Only missing or invalid files are downloaded.
/// </summary>
public sealed class HeroIconCache(MetaHttpClient http, string directory, ILogger? logger = null)
{
    public static readonly Uri CdnBase = new("https://cdn.cloudflare.steamstatic.com");
    public const int MaxIconBytes = 2 * 1024 * 1024;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly ILogger _log = logger ?? NullLogger.Instance;

    public string Directory { get; } = directory;

    public static Uri IconUri(HeroDefinition hero) =>
        new(CdnBase, hero.IconPath ?? $"/apps/dota2/images/dota_react/heroes/{hero.ShortName}.png");

    public string PathFor(HeroDefinition hero) =>
        HeroDefinition.IsValidShortName(hero.ShortName)
            ? Path.Combine(Directory, hero.ShortName + ".png")
            : throw new ArgumentException("Unexpected hero name.", nameof(hero));

    public bool Has(HeroDefinition hero) => IsPng(PathFor(hero));

    public IReadOnlyList<HeroDefinition> Missing(IEnumerable<HeroDefinition> heroes) => heroes.Where(h => !Has(h)).ToList();

    /// <summary>Downloads missing portraits. Returns how many were downloaded and the heroes that failed.</summary>
    public async Task<(int Downloaded, IReadOnlyList<string> Failed)> DownloadMissingAsync(
        IEnumerable<HeroDefinition> heroes,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var missing = Missing(heroes);
        var failed = new List<string>();
        var downloaded = 0;
        System.IO.Directory.CreateDirectory(Directory);
        for (var i = 0; i < missing.Count; i++)
        {
            var hero = missing[i];
            try
            {
                var bytes = await http.GetBytesAsync(IconUri(hero), cancellationToken).ConfigureAwait(false);
                if (bytes.Length > MaxIconBytes || !bytes.AsSpan().StartsWith(PngSignature))
                {
                    failed.Add(hero.DisplayName);
                    _log.LogWarning("The portrait of {Hero} is not a PNG ({Bytes} bytes)", hero.ShortName, bytes.Length);
                }
                else
                {
                    var path = PathFor(hero);
                    var temp = path + ".tmp";
                    await File.WriteAllBytesAsync(temp, bytes, cancellationToken).ConfigureAwait(false);
                    File.Move(temp, path, overwrite: true);
                    downloaded++;
                }
            }
            catch (MetaHttpException ex)
            {
                failed.Add(hero.DisplayName);
                _log.LogWarning("The portrait of {Hero} could not be downloaded: {Error}", hero.ShortName, ex.Message);
            }

            progress?.Report((i + 1.0) / missing.Count);
        }

        return (downloaded, failed);
    }

    private static bool IsPng(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < PngSignature.Length || info.Length > MaxIconBytes)
            {
                return false;
            }

            Span<byte> head = stackalloc byte[8];
            using var stream = info.OpenRead();
            return stream.Read(head) == head.Length && head.SequenceEqual(PngSignature);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

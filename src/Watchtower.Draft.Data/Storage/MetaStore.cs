using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Watchtower.Draft.Data.Storage;

/// <summary>Result of loading a dataset from the cache.</summary>
public sealed record MetaLoadResult(MetaDataset? Dataset, string? Path, TimeSpan Elapsed, bool UsedPrevious, string? Problem);

/// <summary>What is cached for one bracket (read from the file header only).</summary>
public sealed record MetaDatasetInfo(MetaDatasetHeader Header, string Path, long SizeBytes, bool HasPrevious);

/// <summary>
/// The offline meta cache:
/// <code>
/// cache/meta/heroes.json                    hero list
/// cache/meta/icons/&lt;short&gt;.png              portraits (Valve CDN)
/// cache/meta/&lt;patch&gt;/&lt;bracket&gt;.json        current dataset
/// cache/meta/&lt;patch&gt;/&lt;bracket&gt;.prev.json   the one it replaced (rollback)
/// </code>
/// Writes are atomic (temp file, then replace). Loading prefers the newest patch and falls back to the
/// previous file, then older patches, when a file is damaged.
/// </summary>
public sealed class MetaStore
{
    public const int PatchesToKeep = 3;
    public const int DefaultMinimumHeroes = 100;

    private const string CurrentSuffix = ".json";
    private const string PreviousSuffix = ".prev.json";
    private const string RolledBackSuffix = ".rolledback.json";

    private readonly ILogger _log;
    private readonly Lock _gate = new();

    public MetaStore(string directory, ILogger? logger = null, int minimumHeroes = DefaultMinimumHeroes)
    {
        Directory = directory;
        MinimumHeroes = minimumHeroes;
        _log = logger ?? NullLogger.Instance;
    }

    public string Directory { get; }

    public int MinimumHeroes { get; }

    public string IconDirectory => Path.Combine(Directory, "icons");

    public string HeroesPath => Path.Combine(Directory, "heroes.json");

    public HeroCatalog? LoadHeroes()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(HeroesPath))
                {
                    return null;
                }

                using var stream = File.OpenRead(HeroesPath);
                var catalog = JsonSerializer.Deserialize(stream, MetaJsonContext.Default.HeroCatalog);
                return catalog is { FormatVersion: HeroCatalog.CurrentFormatVersion, Heroes.Count: > 0 } ? catalog : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _log.LogWarning(ex, "The cached hero list could not be read");
                return null;
            }
        }
    }

    public void SaveHeroes(HeroCatalog catalog)
    {
        lock (_gate)
        {
            WriteAtomically(HeroesPath, JsonSerializer.SerializeToUtf8Bytes(catalog, MetaJsonContext.Default.HeroCatalog), keepPrevious: false);
        }
    }

    /// <summary>Loads the newest usable dataset for <paramref name="bracket"/>.</summary>
    public MetaLoadResult Load(Bracket bracket)
    {
        var watch = Stopwatch.StartNew();
        string? problem = null;
        lock (_gate)
        {
            foreach (var (path, isPrevious) in Candidates(bracket))
            {
                try
                {
                    MetaDataset? dataset;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan))
                    {
                        dataset = JsonSerializer.Deserialize(stream, MetaJsonContext.Default.MetaDataset);
                    }

                    var invalid = dataset is null ? "empty file" : dataset.Validate(MinimumHeroes)
                        ?? (dataset.Bracket != bracket ? $"file holds {dataset.Bracket}" : null);
                    if (invalid is null)
                    {
                        watch.Stop();
                        if (problem is not null)
                        {
                            _log.LogWarning("Meta data for {Bracket}: {Problem}; using {File}", bracket, problem, Path.GetFileName(path));
                        }

                        return new MetaLoadResult(dataset, path, watch.Elapsed, isPrevious, problem);
                    }

                    problem ??= $"{Path.GetFileName(path)} is not usable ({invalid})";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    problem ??= $"{Path.GetFileName(path)} could not be read ({ex.GetType().Name})";
                }
            }
        }

        watch.Stop();
        return new MetaLoadResult(null, null, watch.Elapsed, false, problem ?? "no data has been downloaded yet");
    }

    public MetaDatasetInfo? GetInfo(Bracket bracket)
    {
        lock (_gate)
        {
            foreach (var (path, isPrevious) in Candidates(bracket))
            {
                if (isPrevious)
                {
                    continue;
                }

                try
                {
                    using var stream = File.OpenRead(path);
                    var header = JsonSerializer.Deserialize(stream, MetaJsonContext.Default.MetaDatasetHeader);
                    if (header is not null)
                    {
                        return new MetaDatasetInfo(header, path, new FileInfo(path).Length, File.Exists(PreviousPathOf(path)));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    // Fall through to older files; Load() reports details.
                }
            }
        }

        return null;
    }

    /// <summary>OpenDota hero profiles cached for <paramref name="patch"/>, or null.</summary>
    public HeroProfiles? LoadProfiles(string patch)
    {
        lock (_gate)
        {
            var path = ProfilesPath(patch);
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                using var stream = File.OpenRead(path);
                return JsonSerializer.Deserialize(stream, MetaJsonContext.Default.HeroProfiles);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _log.LogWarning(ex, "Cached hero profiles for {Patch} could not be read", patch);
                return null;
            }
        }
    }

    public void SaveProfiles(HeroProfiles profiles)
    {
        lock (_gate)
        {
            WriteAtomically(ProfilesPath(profiles.Patch), JsonSerializer.SerializeToUtf8Bytes(profiles, MetaJsonContext.Default.HeroProfiles), keepPrevious: false);
        }
    }

    private string ProfilesPath(string patch) => Path.Combine(Directory, PatchVersion.FolderName(patch), "opendota-profiles.json");

    public IReadOnlyList<MetaDatasetInfo> GetAllInfo() =>
        Brackets.Every.Select(GetInfo).OfType<MetaDatasetInfo>().ToList();

    /// <summary>Validates and writes a dataset, keeping the file it replaces as the rollback copy.</summary>
    public string Save(MetaDataset dataset)
    {
        dataset.HeroCount = dataset.Heroes.Count;
        if (dataset.Validate(MinimumHeroes) is { } invalid)
        {
            throw new InvalidDataException($"The {dataset.Bracket.DisplayName()} data is not usable: {invalid}.");
        }

        lock (_gate)
        {
            var folder = Path.Combine(Directory, PatchVersion.FolderName(dataset.Patch));
            var path = Path.Combine(folder, dataset.Bracket.FileStem() + CurrentSuffix);
            WriteAtomically(path, JsonSerializer.SerializeToUtf8Bytes(dataset, MetaJsonContext.Default.MetaDataset), keepPrevious: true);
            TryDelete(Path.Combine(folder, dataset.Bracket.FileStem() + RolledBackSuffix));
            PruneOldPatches();
            _log.LogInformation(
                "Saved {Source} meta data for {Bracket}, patch {Patch} ({Heroes} heroes, {Kb} KB)",
                dataset.Source,
                dataset.Bracket,
                dataset.Patch,
                dataset.Heroes.Count,
                new FileInfo(path).Length / 1024);
            return path;
        }
    }

    /// <summary>
    /// Goes back to the data used before the last update: the previous file of the same patch, or else the
    /// older patch. Returns a description, or null when there is nothing to go back to.
    /// </summary>
    public string? RollBack(Bracket bracket)
    {
        lock (_gate)
        {
            var folders = PatchFolders();
            var index = folders.FindIndex(folder => File.Exists(Path.Combine(folder, bracket.FileStem() + CurrentSuffix)));
            if (index < 0)
            {
                return null;
            }

            var current = Path.Combine(folders[index], bracket.FileStem() + CurrentSuffix);

            var previous = PreviousPathOf(current);
            if (File.Exists(previous))
            {
                var swap = current + ".swap";
                TryDelete(swap);
                File.Replace(previous, current, swap, ignoreMetadataErrors: true);
                File.Move(swap, previous);
                _log.LogInformation("Rolled back {Bracket} meta data to the previous download", bracket);
                return "Restored the data from before the last update.";
            }

            var older = folders.Skip(index + 1).Any(folder => File.Exists(Path.Combine(folder, bracket.FileStem() + CurrentSuffix)));
            if (!older)
            {
                return null;
            }

            var rolledBack = Path.Combine(Path.GetDirectoryName(current)!, bracket.FileStem() + RolledBackSuffix);
            TryDelete(rolledBack);
            File.Move(current, rolledBack);
            _log.LogInformation("Rolled back {Bracket} meta data to the previous patch", bracket);
            return "Restored the data of the previous patch.";
        }
    }

    private IEnumerable<(string Path, bool IsPrevious)> Candidates(Bracket bracket)
    {
        foreach (var folder in PatchFolders())
        {
            var current = Path.Combine(folder, bracket.FileStem() + CurrentSuffix);
            if (File.Exists(current))
            {
                yield return (current, false);
            }

            var previous = Path.Combine(folder, bracket.FileStem() + PreviousSuffix);
            if (File.Exists(previous))
            {
                yield return (previous, true);
            }
        }
    }

    /// <summary>Patch folders, newest first.</summary>
    private List<string> PatchFolders()
    {
        if (!System.IO.Directory.Exists(Directory))
        {
            return [];
        }

        return System.IO.Directory.EnumerateDirectories(Directory)
            .Select(path => (Path: path, Name: Path.GetFileName(path)))
            .Where(d => d.Name == PatchVersion.UnknownFolder || PatchVersion.TryParse(d.Name, out _))
            .OrderByDescending(d => PatchVersion.TryParse(d.Name, out var v) ? v : new PatchVersion(-1, 0, '\0'))
            .Select(d => d.Path)
            .ToList();
    }

    private void PruneOldPatches()
    {
        foreach (var folder in PatchFolders().Skip(PatchesToKeep))
        {
            try
            {
                System.IO.Directory.Delete(folder, recursive: true);
                _log.LogInformation("Removed old meta data folder {Folder}", Path.GetFileName(folder));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Could not remove old meta data folder {Folder}", Path.GetFileName(folder));
            }
        }
    }

    private static string PreviousPathOf(string currentPath) =>
        currentPath[..^CurrentSuffix.Length] + PreviousSuffix;

    private static void WriteAtomically(string path, byte[] content, bool keepPrevious)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
        {
            File.Replace(temp, path, keepPrevious ? PreviousPathOf(path) : null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temp, path);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

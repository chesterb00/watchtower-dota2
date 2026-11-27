using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.Draft.Data.Http;
using Watchtower.Draft.Data.Icons;
using Watchtower.Draft.Data.Sources;
using Watchtower.Draft.Data.Storage;

namespace Watchtower.Draft.Data.Sync;

public sealed record MetaSyncRequest
{
    /// <summary>The user's STRATZ token, or null to use OpenDota.</summary>
    public string? StratzToken { get; init; }

    public IReadOnlyList<Bracket> Brackets { get; init; } = Data.Brackets.Every;

    public bool DownloadIcons { get; init; } = true;
}

public sealed record MetaSyncProgress(string Message, double Fraction);

public enum MetaSyncOutcome
{
    Succeeded,
    Failed,

    /// <summary>A match started; nothing was changed.</summary>
    Blocked,
    Cancelled,
}

public sealed record MetaSyncResult
{
    public required MetaSyncOutcome Outcome { get; init; }

    public string? Source { get; init; }

    public string? Patch { get; init; }

    public IReadOnlyList<Bracket> Saved { get; init; } = [];

    public int HeroCount { get; init; }

    public int IconsDownloaded { get; init; }

    public IReadOnlyList<string> IconsFailed { get; init; } = [];

    /// <summary>Why STRATZ was not used although a token was given (OpenDota was used instead).</summary>
    public string? StratzError { get; init; }

    public string? Error { get; init; }

    public int Requests { get; init; }

    public TimeSpan Duration { get; init; }

    public bool Succeeded => Outcome == MetaSyncOutcome.Succeeded;

    public string Describe()
    {
        var text = Outcome switch
        {
            MetaSyncOutcome.Succeeded => $"Updated from {MetaSources.DisplayName(Source)}: patch {Patch}, {HeroCount} heroes, {Saved.Count} bracket(s).",
            MetaSyncOutcome.Blocked => "Stopped because a match started. Nothing was changed; update again after the match.",
            MetaSyncOutcome.Cancelled => "Cancelled. Nothing was changed.",
            _ => $"Update failed: {Error} The previous data is still used.",
        };
        if (StratzError is not null)
        {
            text += $"\nSTRATZ could not be used ({StratzError}), so OpenDota was used instead.";
        }

        if (IconsFailed.Count > 0)
        {
            text += $"\n{IconsFailed.Count} hero portrait(s) could not be downloaded.";
        }

        return text;
    }
}

/// <summary>
/// "Update patch &amp; meta data": hero list, patch, then datasets from STRATZ (with a token) or OpenDota,
/// then portraits. Nothing is written until every dataset is complete and valid, so a failed, blocked
/// or cancelled update leaves the previous data in place.
/// </summary>
public sealed class MetaSyncService(MetaStore store, MetaHttpClient http, ILoggerFactory? loggerFactory = null, TimeProvider? time = null)
{
    private readonly ILoggerFactory _loggers = loggerFactory ?? NullLoggerFactory.Instance;
    private readonly ILogger _log = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger("Watchtower.MetaSync");
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<MetaSyncResult> SyncAsync(MetaSyncRequest request, IProgress<MetaSyncProgress>? progress, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var startRequests = http.RequestCount;
        string? stratzError = null;
        MetaSyncResult Finish(MetaSyncResult result) => result with { Duration = watch.Elapsed, Requests = http.RequestCount - startRequests, StratzError = result.StratzError ?? stratzError };

        try
        {
            var openDota = new OpenDotaSource(http, _loggers.CreateLogger<OpenDotaSource>());
            progress?.Report(new MetaSyncProgress("Downloading the hero list...", 0));
            var catalog = await LoadHeroesAsync(openDota, cancellationToken).ConfigureAwait(false);
            var latest = await TryLatestPatchAsync(openDota, cancellationToken).ConfigureAwait(false);
            var patch = latest?.Name ?? store.GetInfo(Bracket.All)?.Header.Patch ?? "unknown";
            var fetchedAt = _time.GetUtcNow();

            List<MetaDataset>? datasets = null;
            string? source = null;
            if (!string.IsNullOrWhiteSpace(request.StratzToken))
            {
                try
                {
                    var stratz = new StratzSource(http, request.StratzToken.Trim(), _loggers.CreateLogger<StratzSource>());
                    datasets = await stratz.GetDatasetsAsync(
                        catalog,
                        patch,
                        latest?.Date,
                        request.Brackets,
                        fetchedAt,
                        Scaled(progress, "Downloading STRATZ statistics...", 0.05, 0.9),
                        cancellationToken).ConfigureAwait(false);
                    datasets = Checked(datasets);
                    source = MetaSources.Stratz;
                }
                catch (Exception ex) when (ex is StratzException or MetaHttpException or JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
                {
                    stratzError = ex.Message;
                    datasets = null;
                    _log.LogWarning("STRATZ update failed, falling back to OpenDota: {Error}", ex.Message);
                }
            }

            HeroProfiles? profiles = null;
            if (datasets is null)
            {
                var cached = store.LoadProfiles(patch);
                var message = cached is not null && cached.IsFreshFor(patch, fetchedAt)
                    ? "Downloading OpenDota statistics (about 3 minutes)..."
                    : "Downloading OpenDota statistics (about 10 minutes the first time in a patch)...";
                (datasets, profiles) = await openDota.GetDatasetsAsync(
                    catalog,
                    patch,
                    request.Brackets,
                    fetchedAt,
                    cached,
                    Scaled(progress, message, 0.05, 0.9),
                    cancellationToken).ConfigureAwait(false);
                datasets = Checked(datasets);
                source = MetaSources.OpenDota;
            }

            // Everything is downloaded and valid: only now touch the cache, stamped with the finish time.
            var completedAt = _time.GetUtcNow();
            catalog.FetchedAt = completedAt;
            datasets.ForEach(d => d.FetchedAt = completedAt);
            store.SaveHeroes(catalog);
            if (profiles is not null)
            {
                store.SaveProfiles(profiles);
            }

            foreach (var dataset in datasets)
            {
                store.Save(dataset);
            }

            var iconsDownloaded = 0;
            IReadOnlyList<string> iconsFailed = [];
            if (request.DownloadIcons)
            {
                var icons = new HeroIconCache(http, store.IconDirectory, _loggers.CreateLogger<HeroIconCache>());
                (iconsDownloaded, iconsFailed) = await icons.DownloadMissingAsync(
                    catalog.Heroes,
                    Scaled(progress, "Downloading hero portraits...", 0.9, 1.0),
                    cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(new MetaSyncProgress("Done.", 1));
            var result = Finish(new MetaSyncResult
            {
                Outcome = MetaSyncOutcome.Succeeded,
                Source = source,
                Patch = patch,
                Saved = datasets.Select(d => d.Bracket).ToList(),
                HeroCount = catalog.Heroes.Count,
                IconsDownloaded = iconsDownloaded,
                IconsFailed = iconsFailed,
            });
            _log.LogInformation(
                "Meta update finished: {Source}, patch {Patch}, {Brackets} bracket(s), {Requests} requests, {Seconds:0.0} s",
                source,
                patch,
                result.Saved.Count,
                result.Requests,
                result.Duration.TotalSeconds);
            return result;
        }
        catch (NetworkBlockedException)
        {
            _log.LogInformation("Meta update stopped: a match started");
            return Finish(new MetaSyncResult { Outcome = MetaSyncOutcome.Blocked });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _log.LogInformation("Meta update cancelled");
            return Finish(new MetaSyncResult { Outcome = MetaSyncOutcome.Cancelled });
        }
        catch (Exception ex) when (ex is MetaHttpException or JsonException or InvalidDataException or IOException or UnauthorizedAccessException or MetaRequestRefusedException)
        {
            _log.LogWarning(ex, "Meta update failed");
            return Finish(new MetaSyncResult { Outcome = MetaSyncOutcome.Failed, Error = ex.Message.TrimEnd('.') + "." });
        }
    }

    private List<MetaDataset> Checked(List<MetaDataset> datasets)
    {
        foreach (var dataset in datasets)
        {
            dataset.HeroCount = dataset.Heroes.Count;
            if (dataset.Validate(store.MinimumHeroes) is { } invalid)
            {
                throw new InvalidDataException($"The {MetaSources.DisplayName(dataset.Source)} {dataset.Bracket.DisplayName()} data is not usable: {invalid}.");
            }

            // Only STRATZ measures win rates and matchups on the same games. OpenDota's matchups come from
            // its smaller parsed-match sample (higher-level games), where pub-strong heroes often do worse,
            // so the two legitimately disagree there; its "wins" field is documented as the hero's own wins.
            if (dataset.Source == MetaSources.Stratz && MetaSanity.CheckMatchupDirection(dataset) is { } reversed)
            {
                throw new InvalidDataException(reversed);
            }
        }

        return datasets;
    }

    private async Task<HeroCatalog> LoadHeroesAsync(OpenDotaSource openDota, CancellationToken cancellationToken)
    {
        try
        {
            var heroes = await openDota.GetHeroesAsync(cancellationToken).ConfigureAwait(false);
            if (heroes.Count >= store.MinimumHeroes)
            {
                return new HeroCatalog { Source = MetaSources.OpenDota, FetchedAt = _time.GetUtcNow(), Heroes = heroes };
            }

            _log.LogWarning("The hero list has only {Count} heroes", heroes.Count);
        }
        catch (Exception ex) when (ex is MetaHttpException or JsonException)
        {
            _log.LogWarning("The hero list could not be downloaded: {Error}", ex.Message);
        }

        return store.LoadHeroes() ?? throw new MetaHttpException("The hero list could not be downloaded.");
    }

    private async Task<(string Name, DateTimeOffset? Date)?> TryLatestPatchAsync(OpenDotaSource openDota, CancellationToken cancellationToken)
    {
        try
        {
            return await openDota.GetLatestPatchAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MetaHttpException or JsonException)
        {
            _log.LogWarning("The patch list could not be downloaded: {Error}", ex.Message);
            return null;
        }
    }

    private static Progress? Scaled(IProgress<MetaSyncProgress>? progress, string message, double from, double to) =>
        progress is null ? null : new Progress(fraction => progress.Report(new MetaSyncProgress(message, from + ((to - from) * fraction))));

    /// <summary>Synchronous progress relay (System.Progress would post to a captured context).</summary>
    private sealed class Progress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

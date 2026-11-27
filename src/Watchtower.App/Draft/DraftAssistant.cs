using System.IO;
using Microsoft.Extensions.Logging;
using Watchtower.Core.Configuration;
using Watchtower.Draft.Data;
using Watchtower.Draft.Scoring;
using Watchtower.Draft.Vision.Matching;

namespace Watchtower.App.Draft;

/// <summary>What the draft panel shows. Plain data, built off the UI thread.</summary>
internal sealed record DraftView
{
    public required string Title { get; init; }

    /// <summary>A problem to show instead of (or above) suggestions, e.g. no meta data yet.</summary>
    public string? Notice { get; init; }

    public required IReadOnlyList<HeroChip> Allies { get; init; }

    public required IReadOnlyList<HeroChip> Enemies { get; init; }

    public required IReadOnlyList<PositionView> Positions { get; init; }

    public required bool IsBlind { get; init; }

    public required bool Compact { get; init; }

    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

    public static DraftView Waiting(string title, string notice) => new()
    {
        Title = title,
        Notice = notice,
        Allies = [],
        Enemies = [],
        Positions = [],
        IsBlind = true,
        Compact = false,
    };
}

internal sealed record HeroChip(int Id, string Name, string? IconPath, int? Position);

internal sealed record PositionView(int Position, string Name, string? TakenBy, bool Pinned, IReadOnlyList<SuggestionView> Rows);

internal sealed record SuggestionView(
    int HeroId,
    string Name,
    string? IconPath,
    string Badge,
    double EstimatedWinRate,
    bool IsFavorite,
    bool LowConfidence,
    bool IsExtraFavorite,
    BadgeTone Tone);

/// <summary>How a badge is coloured: an advantage, a warning, or plain information.</summary>
internal enum BadgeTone
{
    Neutral,
    Good,
    Bad,
}

/// <summary>
/// The draft assistant: takes the recognised picks, scores every position with the cached meta data of
/// your bracket, and builds the panel content (picks, per-position suggestions with badges, favorites,
/// compact / pinned view). The scoring model is built in the background on the first scan of a draft and
/// kept until the bracket or the data changes.
/// </summary>
internal sealed class DraftAssistant
{
    /// <summary>Favorite bonus in "Prioritize" mode (log-odds; ≈ +2.5 percentage points).</summary>
    public const double PrioritizeBonus = 0.1;

    private readonly MetaDataController _meta;
    private readonly AppSettings _settings;
    private readonly ILogger _log;
    private readonly Lock _gate = new();
    private DraftScorer? _scorer;
    private HeroCatalog? _heroes;
    private string? _modelKey;
    private bool _loading;
    private string? _loadProblem;
    private DraftRecognition? _last;

    public DraftAssistant(MetaDataController meta, AppSettings settings, ILogger logger)
    {
        _meta = meta;
        _settings = settings;
        _log = logger;
    }

    /// <summary>Raised on the calling thread whenever the panel content changes.</summary>
    public event EventHandler<DraftView>? Updated;

    public DraftView? Current { get; private set; }

    /// <summary>True once a model for the selected bracket is ready.</summary>
    public bool IsReady
    {
        get
        {
            lock (_gate)
            {
                return _scorer is not null && _modelKey == ModelKey();
            }
        }
    }

    /// <summary>A new scan result: rescore if the picks changed (or nothing was shown yet).</summary>
    public void OnRecognition(DraftRecognition recognition)
    {
        bool changed;
        lock (_gate)
        {
            changed = _last is null || _last.Session != recognition.Session
                || !_last.Allies.SequenceEqual(recognition.Allies) || !_last.Enemies.SequenceEqual(recognition.Enemies)
                || _last.Health.State != recognition.Health.State;
            _last = recognition;
        }

        EnsureModel();
        if (changed || Current is null)
        {
            Publish();
        }
    }

    /// <summary>Settings changed (view, favorites): rebuild the panel from the last scan.</summary>
    public void Refresh() => Publish();

    /// <summary>The bracket or the data changed: rebuild the model next time it is needed.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _scorer = null;
            _modelKey = null;
            _loadProblem = null;
        }
    }

    /// <summary>Forget the last draft (hero selection ended).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _last = null;
            Current = null;
        }
    }

    /// <summary>Builds the panel content for a draft (also used for previews and tests).</summary>
    public DraftView Build(IReadOnlyList<int> allies, IReadOnlyList<int> enemies, RoiHealth? health)
    {
        DraftScorer? scorer;
        HeroCatalog? heroes;
        string? problem;
        lock (_gate)
        {
            scorer = _scorer;
            heroes = _heroes;
            problem = _loadProblem;
        }

        var bracket = Brackets.ParseOrDefault(_settings.Draft.Bracket);
        if (scorer is null)
        {
            return DraftView.Waiting(bracket.DisplayName(), problem ?? "Loading the hero statistics…");
        }

        var dataset = scorer.Model.Dataset;
        var draft = _settings.Draft;
        var perPosition = Math.Clamp(draft.SuggestionsPerPosition, 3, 5);
        var options = scorer.Model.Options with
        {
            SuggestionsPerPosition = 40, // ranked deep enough to find the best favorite outside the top rows
            FavoriteBonus = draft.FavoriteMode == FavoriteModes.Highlight ? 0 : PrioritizeBonus,
            Favorites = heroes is null ? new Dictionary<int, IReadOnlySet<int>>() : ScoringOptions.FavoritesFrom(draft.FavoritesByPosition, heroes),
        };
        var result = scorer.Score(new DraftState { Allies = allies, Enemies = enemies }, options);

        var openPositions = result.Positions.Where(p => p.IsOpen).Select(p => p.Position).ToHashSet();
        var pinned = draft.PinnedPositions.Where(openPositions.Contains).ToHashSet();
        var shown = !draft.CompactView ? result.Positions
            : result.Positions.Where(p => p.IsOpen && (pinned.Count == 0 || pinned.Contains(p.Position))).ToList();

        var positions = shown.Select(p =>
        {
            var rows = p.Suggestions.Take(perPosition).Select(s => Row(s, extra: false)).ToList();
            if (!rows.Any(r => r.IsFavorite) && p.Suggestions.Skip(perPosition).FirstOrDefault(s => s.IsFavorite) is { } favorite)
            {
                rows.Add(Row(favorite, extra: true));
            }

            return new PositionView(
                p.Position,
                Positions.Name(p.Position),
                p.AllyHeroId is { } ally ? scorer.Model.NameOf(ally) : null,
                draft.PinnedPositions.Contains(p.Position),
                p.IsOpen ? rows : []);
        }).ToList();

        string? notice = health is { State: RoiHealthState.Shifted or RoiHealthState.NotRecognised or RoiHealthState.NoPortraits } ? health.Message : null;
        if (dataset.Source == MetaSources.OpenDota && notice is null && enemies.Count > 0)
        {
            notice = "Counters are approximate (OpenDota data); a STRATZ token gives better numbers.";
        }

        return new DraftView
        {
            Title = $"{bracket.DisplayName()} · {MetaSources.DisplayName(dataset.Source)} · patch {dataset.Patch}",
            Notice = notice,
            Allies = result.Draft.Allies.Select(id => Chip(id, result.AllyPositions.TryGetValue(id, out var position) ? position : null)).ToList(),
            Enemies = result.Draft.Enemies.Select(id => Chip(id, null)).ToList(),
            Positions = positions,
            IsBlind = result.IsBlind,
            Compact = draft.CompactView,
        };

        SuggestionView Row(Suggestion s, bool extra) => new(
            s.HeroId,
            s.HeroName,
            IconPath(s.HeroId),
            s.Badge,
            s.EstimatedWinRate,
            s.IsFavorite,
            s.LowConfidence,
            extra,
            s.Badge.StartsWith('+') ? BadgeTone.Good : s.Badge.Contains('−', StringComparison.Ordinal) ? BadgeTone.Bad : BadgeTone.Neutral);

        HeroChip Chip(int id, int? position) => new(id, scorer.Model.NameOf(id), IconPath(id), position);

        string? IconPath(int id) =>
            heroes?.Find(id) is { } hero && File.Exists(Path.Combine(_meta.Store.IconDirectory, hero.ShortName + ".png"))
                ? Path.Combine(_meta.Store.IconDirectory, hero.ShortName + ".png")
                : null;
    }

    private void Publish()
    {
        DraftRecognition? last;
        lock (_gate)
        {
            last = _last;
        }

        var view = Build(last?.Allies ?? [], last?.Enemies ?? [], last?.Health);
        Current = view;
        Updated?.Invoke(this, view);
    }

    private string ModelKey() => Brackets.ParseOrDefault(_settings.Draft.Bracket).ToString();

    /// <summary>
    /// A full panel for a typical draft (two allies and two enemies among the most played heroes), for the
    /// placement preview in the calibration window. Loads the model now if needed.
    /// </summary>
    public DraftView Preview()
    {
        if (!IsReady)
        {
            LoadModel(ModelKey());
        }

        DraftScorer? scorer;
        lock (_gate)
        {
            scorer = _scorer;
        }

        if (scorer is null)
        {
            return Build([], [], null);
        }

        var popular = scorer.Model.Dataset.Heroes.OrderByDescending(h => h.Matches).Select(h => h.HeroId).Where(scorer.Model.Contains).Take(4).ToList();
        return popular.Count < 4 ? Build([], [], null) : Build([popular[0], popular[3]], [popular[1], popular[2]], null);
    }

    /// <summary>Starts building the scoring model in the background if it is missing or stale.</summary>
    private void EnsureModel()
    {
        var key = ModelKey();
        lock (_gate)
        {
            if (_loading || (_scorer is not null && _modelKey == key))
            {
                return;
            }

            _loading = true;
        }

        _ = Task.Run(() =>
        {
            try
            {
                LoadModel(key);
            }
            finally
            {
                lock (_gate)
                {
                    _loading = false;
                }
            }

            Publish();
        });
    }

    private void LoadModel(string key)
    {
        var heroes = _meta.Store.LoadHeroes();
        var load = _meta.LoadSelected();
        lock (_gate)
        {
            _heroes = heroes;
            if (load.Dataset is { } dataset)
            {
                _scorer = new DraftScorer(ScoringModel.Build(dataset, heroes));
                _modelKey = key;
                _loadProblem = null;
                _log.LogInformation("Draft scoring ready: {Bracket}, {Source} patch {Patch} (loaded in {Ms:0} ms)", dataset.Bracket, dataset.Source, dataset.Patch, load.Elapsed.TotalMilliseconds);
            }
            else
            {
                _scorer = null;
                _loadProblem = "No hero statistics for this bracket yet: choose Update patch & meta data in the tray (outside a match).";
                _log.LogWarning("Draft scoring unavailable: {Problem}", load.Problem);
            }
        }
    }
}

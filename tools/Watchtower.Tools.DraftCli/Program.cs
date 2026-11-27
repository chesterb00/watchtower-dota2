using System.Diagnostics;
using System.Globalization;
using Watchtower.Core.Configuration;
using Watchtower.Draft.Data;
using Watchtower.Draft.Data.Storage;
using Watchtower.Draft.Scoring;

// DraftCli: scores a draft typed on the command line, with the meta data Watchtower downloaded.
//
//   DraftCli [--allies axe,lion] [--enemies huskar,lina] [--bans pudge] [--bracket divine-immortal]
//            [--top 5] [--fav "1:antimage,juggernaut;5:lion"] [--explain] [--dir <meta folder>]
//   DraftCli bench [--bracket ...] [--dir ...]
//
// Heroes can be ids, short names (antimage), or display names with or without spaces ("natures prophet").

var arguments = args.ToList();
var bench = arguments.Remove("bench");
if (arguments.Any(a => a is "-h" or "--help" or "/?"))
{
    PrintUsage();
    return 0;
}

var options = ParseOptions(arguments);
var dir = options.GetValueOrDefault("dir") ?? Path.Combine(AppPaths.Resolve().CacheDirectory, "meta");
var store = new MetaStore(dir);
var bracket = Brackets.ParseOrDefault(options.GetValueOrDefault("bracket") ?? "All");
var heroes = store.LoadHeroes();
var load = store.Load(bracket);
if (heroes is null || load.Dataset is not { } dataset)
{
    Console.Error.WriteLine($"No {bracket.DisplayName()} data in {dir} ({load.Problem}). Run an update first (tray > Update patch & meta data, or MetaSync update).");
    return 2;
}

var watch = Stopwatch.StartNew();
var model = ScoringModel.Build(dataset, heroes);
var buildTime = watch.Elapsed;
var scorer = new DraftScorer(model);

if (bench)
{
    return Bench(scorer, model);
}

var problems = new List<string>();
var draft = new DraftState
{
    Allies = Heroes("allies"),
    Enemies = Heroes("enemies"),
    Bans = Heroes("bans"),
};
if (problems.Count > 0)
{
    Console.Error.WriteLine(string.Join(Environment.NewLine, problems));
    return 2;
}

var scoring = model.Options with
{
    SuggestionsPerPosition = options.TryGetValue("top", out var top) ? int.Parse(top, CultureInfo.InvariantCulture) : 5,
    Favorites = ParseFavorites(options.GetValueOrDefault("fav")),
};

scorer.Score(draft, scoring); // warm-up, as the app does once per dataset
watch.Restart();
var result = scorer.Score(draft, scoring);
var scoreTime = watch.Elapsed;

Console.WriteLine(
    $"{bracket.DisplayName()} · {MetaSources.DisplayName(dataset.Source)} · patch {dataset.Patch} · {dataset.FetchedAt.LocalDateTime:yyyy-MM-dd HH:mm}"
    + $" · model {buildTime.TotalMilliseconds:0.0} ms · scored in {scoreTime.TotalMilliseconds:0.00} ms");
Console.WriteLine($"Allies:  {Names(result.Draft.Allies, id => result.AllyPositions.TryGetValue(id, out var p) ? $" (pos {p})" : string.Empty)}");
Console.WriteLine($"Enemies: {Names(result.Draft.Enemies, _ => string.Empty)}");
if (result.Draft.Bans.Count > 0)
{
    Console.WriteLine($"Bans:    {Names([.. result.Draft.Bans], _ => string.Empty)}");
}

if (model.MatchupsFromSeparateSample)
{
    Console.WriteLine("Note: OpenDota matchups come from a separate, smaller sample and are weighted down (add a STRATZ token for better numbers).");
}

Console.WriteLine(result.IsBlind ? "No enemies revealed: blind-pick suggestions." : string.Empty);
foreach (var position in result.Positions)
{
    var taken = position.AllyHeroId is { } ally ? $"  [taken by {model.NameOf(ally)}]" : string.Empty;
    Console.WriteLine($"Pos {position.Position}  {Positions.Name(position.Position)}{taken}");
    var rank = 0;
    foreach (var s in position.Suggestions)
    {
        var star = s.IsFavorite ? "*" : " ";
        var low = s.LowConfidence ? "~" : " ";
        Console.WriteLine($"  {++rank}.{star}{s.HeroName,-20} {s.Score,7:+0.000;-0.000}{low} {s.EstimatedWinRate,6:P1}  {s.Badge}");
        if (options.ContainsKey("explain"))
        {
            var p = s.Parts;
            Console.WriteLine(
                $"       meta {p.Meta:+0.000;-0.000} ({s.PositionWinRate:P1} over {s.PositionMatches:N0})  counter {p.Counter:+0.000;-0.000}"
                + $"  synergy {p.Synergy:+0.000;-0.000}  favorite {p.Favorite:+0.000;-0.000}  blind risk -{p.BlindRisk:0.000}");
        }
    }
}

Console.WriteLine("(* favorite, ~ low confidence; score in log-odds, % = estimated win chance)");
return 0;

int[] Heroes(string key)
{
    if (options.GetValueOrDefault(key) is not { } text)
    {
        return [];
    }

    var ids = new List<int>();
    foreach (var part in text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
    {
        if (heroes.Resolve(part) is { } hero)
        {
            ids.Add(hero.Id);
        }
        else
        {
            problems.Add($"Unknown or ambiguous hero in --{key}: {part}");
        }
    }

    return [.. ids];
}

IReadOnlyDictionary<int, IReadOnlySet<int>> ParseFavorites(string? text)
{
    var byPosition = new Dictionary<string, List<string>>();
    foreach (var group in (text ?? string.Empty).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
    {
        var parts = group.Split(':', 2);
        if (parts.Length == 2)
        {
            byPosition[parts[0].Trim()] = [.. parts[1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
        }
    }

    return ScoringOptions.FavoritesFrom(byPosition, heroes);
}

string Names(IReadOnlyList<int> ids, Func<int, string> suffix) =>
    ids.Count == 0 ? "-" : string.Join(", ", ids.Select(id => model.NameOf(id) + suffix(id)));

static int Bench(DraftScorer scorer, ScoringModel model)
{
    var random = new Random(9);
    var ids = model.Dataset.Heroes.Select(h => h.HeroId).Where(model.Contains).ToArray();
    var times = new List<double>();
    for (var run = 0; run < 2000; run++)
    {
        var shuffled = ids.OrderBy(_ => random.Next()).ToArray();
        var allies = random.Next(0, 5);
        var enemies = random.Next(0, 6);
        var draft = new DraftState
        {
            Allies = shuffled[..allies],
            Enemies = shuffled[allies..(allies + enemies)],
            Bans = shuffled[(allies + enemies)..(allies + enemies + random.Next(0, 15))],
        };
        var watch = Stopwatch.StartNew();
        scorer.Score(draft);
        times.Add(watch.Elapsed.TotalMilliseconds);
    }

    times.Sort();
    Console.WriteLine($"{times.Count} random drafts, all 5 positions: median {times[times.Count / 2]:0.000} ms, p99 {times[(int)(times.Count * 0.99)]:0.000} ms, max {times[^1]:0.000} ms (first runs include JIT)");
    return 0;
}

static Dictionary<string, string> ParseOptions(List<string> rest)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < rest.Count; i++)
    {
        if (rest[i].StartsWith("--", StringComparison.Ordinal))
        {
            var key = rest[i][2..];
            result[key] = i + 1 < rest.Count && !rest[i + 1].StartsWith("--", StringComparison.Ordinal) ? rest[++i] : "true";
        }
    }

    return result;
}

static void PrintUsage() => Console.WriteLine("""
    DraftCli: score a draft with Watchtower's cached meta data.

      DraftCli [--allies axe,lion] [--enemies huskar,lina] [--bans pudge] [--bracket divine-immortal]
               [--top 5] [--fav "1:antimage,juggernaut;5:lion"] [--explain] [--dir <meta folder>]
      DraftCli bench [--bracket divine-immortal] [--dir <meta folder>]

    Brackets: all, herald-guardian, crusader-archon, legend-ancient, divine-immortal.
    The meta folder defaults to Watchtower's cache (cache\meta).
    """);

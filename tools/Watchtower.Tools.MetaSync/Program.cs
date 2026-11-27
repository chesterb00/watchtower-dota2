using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Watchtower.Draft.Data;
using Watchtower.Draft.Data.Http;
using Watchtower.Draft.Data.Sources;
using Watchtower.Draft.Data.Storage;
using Watchtower.Draft.Data.Sync;

// MetaSync: runs Watchtower's meta data update into a folder (not the app's cache) and inspects it.
//
//   MetaSync update [--dir <folder>] [--stratz-token-env <VAR>] [--no-icons]
//   MetaSync test-token --stratz-token-env <VAR>
//   MetaSync show   [--dir <folder>] [--bracket divine-immortal] [--hero antimage]
//
// The STRATZ token is read from an environment variable you set yourself, so it never appears in a
// command line or shell history. Same network policy as the app: aggregate hero statistics only.

if (args.Length == 0 || args[0] is "-h" or "--help" or "/?")
{
    PrintUsage();
    return 0;
}

var options = ParseOptions(args.Skip(1).ToArray());
var dir = Path.GetFullPath(options.GetValueOrDefault("dir") ?? Path.Combine(Environment.CurrentDirectory, "meta-sync-output"));
var store = new MetaStore(dir);
string? token = null;
if (options.GetValueOrDefault("stratz-token-env") is { } variable)
{
    token = Environment.GetEnvironmentVariable(variable);
    if (string.IsNullOrWhiteSpace(token))
    {
        Console.Error.WriteLine($"Environment variable {variable} is empty.");
        return 2;
    }
}

using var loggers = new ConsoleLoggerFactory();
using var http = new MetaHttpClient(() => true, logger: loggers.CreateLogger("Http"));
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

switch (args[0])
{
    case "update":
    {
        Console.WriteLine($"Updating into {dir} using {(token is null ? "OpenDota" : "STRATZ")}...");
        var lastLine = string.Empty;
        var progress = new ConsoleProgress(p =>
        {
            var line = $"  {p.Fraction,4:P0}  {p.Message}";
            if (line != lastLine)
            {
                lastLine = line;
                Console.WriteLine(line);
            }
        });
        var result = await new MetaSyncService(store, http, loggers).SyncAsync(
            new MetaSyncRequest { StratzToken = token, DownloadIcons = !options.ContainsKey("no-icons") },
            progress,
            cts.Token);
        Console.WriteLine(result.Describe());
        Console.WriteLine($"{result.Requests} requests in {result.Duration.TotalSeconds:0} s; OpenDota allowance left today: {http.OpenDotaRemainingToday?.ToString(CultureInfo.InvariantCulture) ?? "?"}");
        if (!result.Succeeded)
        {
            return 1;
        }

        ShowAll();
        return 0;
    }

    case "test-token":
    {
        if (token is null)
        {
            Console.Error.WriteLine("Pass --stratz-token-env <VAR>.");
            return 2;
        }

        try
        {
            Console.WriteLine($"Token works; STRATZ knows patch {await new StratzSource(http, token).TestTokenAsync(cts.Token)}.");
            return 0;
        }
        catch (Exception ex) when (ex is StratzException or MetaHttpException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    case "show":
        ShowAll();
        if (options.GetValueOrDefault("hero") is { } heroName)
        {
            ShowHero(Brackets.ParseOrDefault(options.GetValueOrDefault("bracket")), heroName);
        }

        return 0;

    default:
        PrintUsage();
        return 2;
}

void ShowAll()
{
    foreach (var bracket in Brackets.Every)
    {
        var watch = Stopwatch.StartNew();
        var load = store.Load(bracket);
        watch.Stop();
        if (load.Dataset is not { } d)
        {
            Console.WriteLine($"{bracket.DisplayName(),-20} none ({load.Problem})");
            continue;
        }

        var size = new FileInfo(load.Path!).Length / 1024;
        Console.WriteLine(
            $"{bracket.DisplayName(),-20} {MetaSources.DisplayName(d.Source),-8} patch {d.Patch}  {d.Heroes.Count} heroes  "
            + $"{d.Heroes.Sum(h => (long)h.Matches),12:N0} hero-games  {d.Heroes.Sum(h => h.Vs.Count),6} vs  {d.Heroes.Sum(h => h.With.Count),6} with  "
            + $"{size,5} KB  loads in {load.Elapsed.TotalMilliseconds:0} ms  direction r={MetaSanity.MatchupDirectionCorrelation(d):0.00}");
    }
}

void ShowHero(Bracket bracket, string name)
{
    var heroes = store.LoadHeroes();
    var hero = heroes?.FindByName(name);
    var dataset = store.Load(bracket).Dataset;
    var meta = hero is null ? null : dataset?.Find(hero.Id);
    if (hero is null || meta is null || heroes is null)
    {
        Console.WriteLine($"No data for {name} in {bracket.DisplayName()}.");
        return;
    }

    Console.WriteLine($"\n{hero.DisplayName} ({string.Join(", ", hero.Roles)}), {bracket.DisplayName()}: {meta.WinRate:P1} over {meta.Matches:N0} games");
    for (var p = 0; p < 5; p++)
    {
        var share = meta.Matches == 0 ? 0 : (double)meta.PositionMatches[p] / meta.Matches;
        var rate = meta.PositionMatches[p] == 0 ? 0 : (double)meta.PositionWins[p] / meta.PositionMatches[p];
        Console.WriteLine($"  pos {p + 1}: {share,6:P0} of games, {rate:P1} win rate");
    }

    string Line(MatchupStat m) => $"{heroes.Find(m.HeroId)?.DisplayName ?? m.HeroId.ToString(CultureInfo.InvariantCulture),-20} {(double)m.Wins / m.Matches,6:P1} over {m.Matches,7:N0}";
    var vs = meta.Vs.Where(m => m.Matches >= 30).OrderBy(m => (double)m.Wins / m.Matches).ToList();
    Console.WriteLine("  hardest matchups:");
    vs.Take(5).ToList().ForEach(m => Console.WriteLine("    " + Line(m)));
    Console.WriteLine("  easiest matchups:");
    vs.TakeLast(5).Reverse().ToList().ForEach(m => Console.WriteLine("    " + Line(m)));
}

static Dictionary<string, string> ParseOptions(string[] rest)
{
    var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < rest.Length; i++)
    {
        if (rest[i].StartsWith("--", StringComparison.Ordinal))
        {
            var key = rest[i][2..];
            options[key] = i + 1 < rest.Length && !rest[i + 1].StartsWith("--", StringComparison.Ordinal) ? rest[++i] : "true";
        }
    }

    return options;
}

static void PrintUsage() => Console.WriteLine("""
    MetaSync: run Watchtower's meta data update into a folder and inspect it.

      MetaSync update [--dir <folder>] [--stratz-token-env <VAR>] [--no-icons]
      MetaSync test-token --stratz-token-env <VAR>
      MetaSync show   [--dir <folder>] [--bracket divine-immortal] [--hero antimage]

    Without a STRATZ token the update uses OpenDota (about 6 minutes). Put the token in an environment
    variable first, e.g. in PowerShell:  $env:STRATZ_TOKEN = '<token>'
    """);

internal sealed class ConsoleProgress(Action<MetaSyncProgress> report) : IProgress<MetaSyncProgress>
{
    public void Report(MetaSyncProgress value) => report(value);
}

/// <summary>Prints Information and above (retries, rate-limit pauses, warnings) with a timestamp.</summary>
internal sealed class ConsoleLoggerFactory : ILoggerFactory
{
    public ILogger CreateLogger(string categoryName) => new ConsoleLogger();

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    private sealed class ConsoleLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Console.WriteLine($"  [{DateTime.Now:HH:mm:ss}] {logLevel}: {formatter(state, exception)}");
            }
        }
    }
}

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Watchtower.Draft.Data.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory() => Path = Directory.CreateTempSubdirectory("watchtower-meta-tests-").FullName;

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

internal static class Fixtures
{
    public static string Read(string name) => File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
}

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Body, string? Authorization, string UserAgent);

/// <summary>
/// A made-up Dota world (heroes with hidden strengths) and the OpenDota / STRATZ / CDN answers about it.
/// Win rates follow strength, so matchups point the right way.
/// </summary>
internal sealed partial class SyntheticWorld
{
    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    public SyntheticWorld(int heroCount = 110)
    {
        var random = new Random(42);
        for (var i = 0; i < heroCount; i++)
        {
            var id = i + 1 + (i / 20); // a few id gaps, like the real list
            var roles = (i % 3) switch
            {
                0 => new[] { "Carry", "Escape" },
                1 => new[] { "Support", "Disabler" },
                _ => new[] { "Initiator", "Durable" },
            };
            Heroes.Add((id, $"hero{id}", $"Hero {id}", roles, (random.NextDouble() - 0.5) * 0.6));
        }
    }

    public List<(int Id, string Short, string Display, string[] Roles, double Strength)> Heroes { get; } = [];

    public string Patch { get; set; } = "7.42";

    /// <summary>When true, STRATZ "vs" win counts are the opponent's (a reversed source).</summary>
    public bool ReverseStratzMatchups { get; set; }

    /// <summary>
    /// When true, OpenDota matchups come from a population where pub-strong heroes do badly, as in the
    /// real API (its matchups are a parsed, higher-level sample).
    /// </summary>
    public bool OpenDotaMatchupsFromOtherPopulation { get; set; }

    public static double WinChance(double a, double b) => 1 / (1 + Math.Exp(-(a - b) * 4));

    public string HeroesJson()
    {
        var root = new JsonObject();
        foreach (var h in Heroes)
        {
            root[h.Id.ToString(CultureInfo.InvariantCulture)] = new JsonObject
            {
                ["id"] = h.Id,
                ["name"] = "npc_dota_hero_" + h.Short,
                ["localized_name"] = h.Display,
                ["primary_attr"] = "str",
                ["roles"] = new JsonArray(h.Roles.Select(r => (JsonNode?)r).ToArray()),
                ["img"] = $"/apps/dota2/images/dota_react/heroes/{h.Short}.png?",
            };
        }

        return root.ToJsonString();
    }

    public string PatchJson() =>
        new JsonArray(
            new JsonObject { ["name"] = "7.41", ["date"] = "2026-03-24T00:50:59.580Z", ["id"] = 60 },
            new JsonObject { ["name"] = Patch, ["date"] = "2026-11-18T21:28:07.019Z", ["id"] = 61 }).ToJsonString();

    public string HeroStatsJson()
    {
        var list = new JsonArray();
        foreach (var h in Heroes)
        {
            var row = new JsonObject { ["id"] = h.Id, ["localized_name"] = h.Display };
            var total = 0;
            var totalWins = 0;
            for (var medal = 1; medal <= 8; medal++)
            {
                var picks = 1000 + (medal * 100) + h.Id;
                var wins = (int)(picks * WinChance(h.Strength, 0));
                row[$"{medal}_pick"] = picks;
                row[$"{medal}_win"] = wins;
                total += picks;
                totalWins += wins;
            }

            row["pub_pick"] = total;
            row["pub_win"] = totalWins;
            list.Add(row);
        }

        return list.ToJsonString();
    }

    public string MatchupsJson(int heroId)
    {
        var me = Heroes.Single(h => h.Id == heroId);
        var list = new JsonArray();
        foreach (var other in Heroes.Where(h => h.Id != heroId))
        {
            var games = 200 + ((heroId * other.Id) % 50);
            var chance = OpenDotaMatchupsFromOtherPopulation ? WinChance(other.Strength, me.Strength) : WinChance(me.Strength, other.Strength);
            list.Add(new JsonObject
            {
                ["hero_id"] = other.Id,
                ["games_played"] = games,
                ["wins"] = (int)(games * chance),
            });
        }

        return list.ToJsonString();
    }

    public string LaneRolesJson(int heroId)
    {
        var me = Heroes.Single(h => h.Id == heroId);
        var list = new JsonArray();
        var lanes = me.Roles.Contains("Support") ? new[] { (1, 600), (3, 300) } : new[] { (1, 500), (2, 200), (3, 300) };
        foreach (var (lane, games) in lanes)
        {
            list.Add(new JsonObject
            {
                ["hero_id"] = heroId,
                ["lane_role"] = lane,
                ["time"] = 1800,
                ["games"] = games.ToString(CultureInfo.InvariantCulture),
                ["wins"] = ((int)(games * WinChance(me.Strength, 0))).ToString(CultureInfo.InvariantCulture),
            });
        }

        return list.ToJsonString();
    }

    /// <summary>Median GPM by role: supports farm least.</summary>
    public string BenchmarksJson(int heroId)
    {
        var me = Heroes.Single(h => h.Id == heroId);
        var gpm = me.Roles.Contains("Support") ? 320 : me.Roles.Contains("Carry") ? 620 : 480;
        return new JsonObject
        {
            ["hero_id"] = heroId,
            ["result"] = new JsonObject
            {
                ["gold_per_min"] = new JsonArray(
                    new JsonObject { ["percentile"] = 0.4, ["value"] = gpm - 30 },
                    new JsonObject { ["percentile"] = 0.5, ["value"] = gpm },
                    new JsonObject { ["percentile"] = 0.6, ["value"] = gpm + 30 }),
            },
        }.ToJsonString();
    }

    /// <summary>Answers the STRATZ query shapes Watchtower sends.</summary>
    public string StratzJson(string body)
    {
        var query = JsonNode.Parse(body)!["query"]!.GetValue<string>();
        if (query.Contains("gameVersions", StringComparison.Ordinal))
        {
            return new JsonObject
            {
                ["data"] = new JsonObject
                {
                    ["constants"] = new JsonObject
                    {
                        ["gameVersions"] = new JsonArray(
                            new JsonObject { ["id"] = 60, ["name"] = "7.41" },
                            new JsonObject { ["id"] = 61, ["name"] = "7.42" }),
                    },
                },
            }.ToJsonString();
        }

        if (query.Contains("winWeek", StringComparison.Ordinal))
        {
            var heroStats = new JsonObject();
            var week = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            for (var p = 1; p <= 5; p++)
            {
                var rows = new JsonArray();
                foreach (var h in Heroes)
                {
                    var core = !h.Roles.Contains("Support");
                    var matches = (core ? p <= 3 : p >= 4) ? 3000 : 100;
                    rows.Add(new JsonObject { ["heroId"] = h.Id, ["week"] = week, ["matchCount"] = matches, ["winCount"] = (int)(matches * WinChance(h.Strength, 0)) });

                    // A week from the previous patch: must be ignored.
                    rows.Add(new JsonObject { ["heroId"] = h.Id, ["week"] = week - (60 * 86400), ["matchCount"] = 99999, ["winCount"] = 0 });
                }

                heroStats[$"p{p}"] = rows;
            }

            return new JsonObject { ["data"] = new JsonObject { ["heroStats"] = heroStats } }.ToJsonString();
        }

        var ids = HeroIds().Match(query).Groups[1].Value
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.Parse(s, CultureInfo.InvariantCulture));
        var matchUp = new JsonArray();
        foreach (var id in ids)
        {
            var me = Heroes.Single(h => h.Id == id);
            var vs = new JsonArray();
            var with = new JsonArray();
            foreach (var other in Heroes.Where(h => h.Id != id))
            {
                var chance = ReverseStratzMatchups ? WinChance(other.Strength, me.Strength) : WinChance(me.Strength, other.Strength);
                vs.Add(new JsonObject { ["heroId2"] = other.Id, ["matchCount"] = 1000, ["winCount"] = (int)(1000 * chance) });
                with.Add(new JsonObject { ["heroId2"] = other.Id, ["matchCount"] = 800, ["winCount"] = 400 });
            }

            matchUp.Add(new JsonObject { ["heroId"] = id, ["vs"] = vs, ["with"] = with });
        }

        return new JsonObject { ["data"] = new JsonObject { ["heroStats"] = new JsonObject { ["matchUp"] = matchUp } } }.ToJsonString();
    }

    [GeneratedRegex(@"heroIds:\s*\[([^\]]*)\]")]
    private static partial Regex HeroIds();
}

/// <summary>The fake network: answers from a <see cref="SyntheticWorld"/> and records every request.</summary>
internal sealed partial class FakeApi(SyntheticWorld world) : HttpMessageHandler
{
    private readonly Lock _gate = new();

    /// <summary>Requests in arrival order (requests may overlap, so this is guarded).</summary>
    public List<RecordedRequest> Requests { get; } = [];

    /// <summary>Return a response to override the world's answer, or null to keep it.</summary>
    public Func<HttpRequestMessage, string?, HttpResponseMessage?>? Override { get; set; }

    /// <summary>Runs before each request is answered, with the request count so far.</summary>
    public Action<int>? BeforeAnswer { get; set; }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        HttpResponseMessage? overridden;
        lock (_gate)
        {
            Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, body, request.Headers.Authorization?.ToString(), request.Headers.UserAgent.ToString()));
            BeforeAnswer?.Invoke(Requests.Count);
            overridden = Override?.Invoke(request, body);
        }

        if (overridden is not null)
        {
            return overridden;
        }

        var uri = request.RequestUri!;
        var path = uri.AbsolutePath;
        return uri.Host switch
        {
            "api.opendota.com" when path == "/api/constants/heroes" => Json(world.HeroesJson()),
            "api.opendota.com" when path == "/api/constants/patch" => Json(world.PatchJson()),
            "api.opendota.com" when path == "/api/heroStats" => Json(world.HeroStatsJson()),
            "api.opendota.com" when MatchupsPath().Match(path) is { Success: true } m =>
                Json(world.MatchupsJson(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))),
            "api.opendota.com" when path == "/api/scenarios/laneRoles" =>
                Json(world.LaneRolesJson(int.Parse(uri.Query.Split('=')[1], CultureInfo.InvariantCulture))),
            "api.opendota.com" when path == "/api/benchmarks" =>
                Json(world.BenchmarksJson(int.Parse(uri.Query.Split('=')[1], CultureInfo.InvariantCulture))),
            "api.stratz.com" => Json(world.StratzJson(body!)),
            "cdn.cloudflare.steamstatic.com" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(SyntheticWorld.Png) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    [GeneratedRegex(@"^/api/heroes/(\d+)/matchups$")]
    private static partial Regex MatchupsPath();
}

internal static class Datasets
{
    /// <summary>A full-size dataset: <paramref name="heroes"/> heroes, each with vs and with rows for all others.</summary>
    public static MetaDataset FullSize(
        int heroes = 127,
        Bracket bracket = Bracket.All,
        string patch = "7.42",
        string source = MetaSources.Stratz,
        DateTimeOffset? fetchedAt = null)
    {
        var dataset = new MetaDataset
        {
            Source = source,
            Bracket = bracket,
            Patch = patch,
            FetchedAt = fetchedAt ?? new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero),
            MatchupsAreBracketSpecific = true,
            HasSynergy = true,
        };
        for (var h = 1; h <= heroes; h++)
        {
            var meta = new HeroMeta { HeroId = h, Matches = 100_000 + h, Wins = 50_000 };
            for (var p = 0; p < 5; p++)
            {
                meta.PositionMatches[p] = 20_000;
                meta.PositionWins[p] = 10_000 + p;
            }

            for (var o = 1; o <= heroes; o++)
            {
                if (o != h)
                {
                    meta.Vs.Add(new MatchupStat(o, 5_000 + o, 2_500));
                    meta.With.Add(new MatchupStat(o, 4_000 + o, 2_000));
                }
            }

            dataset.Heroes.Add(meta);
        }

        return dataset;
    }
}

using System.Net;
using Watchtower.Draft.Data.Http;
using Watchtower.Draft.Data.Icons;
using Watchtower.Draft.Data.Sources;
using Watchtower.Draft.Data.Storage;
using Watchtower.Draft.Data.Sync;

namespace Watchtower.Draft.Data.Tests;

public sealed class MetaSyncServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _dir = new();
    private readonly SyntheticWorld _world = new();
    private readonly FakeApi _api;
    private readonly MetaStore _store;
    private readonly MetaHttpClient _http;
    private bool _inMatch;

    public MetaSyncServiceTests()
    {
        _api = new FakeApi(_world);
        _store = new MetaStore(_dir.Combine("meta"));
        _http = new MetaHttpClient(() => !_inMatch, MetaHttpOptions.Immediate, _api);
    }

    public void Dispose()
    {
        _http.Dispose();
        _dir.Dispose();
    }

    private MetaSyncService Service() => new(_store, _http, time: new ManualTimeProvider(Now));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpenDota_update_writes_every_bracket_the_hero_list_and_portraits()
    {
        var progress = new List<MetaSyncProgress>();

        var result = await Service().SyncAsync(new MetaSyncRequest(), new ListProgress(progress), Ct);

        Assert.True(result.Succeeded, result.Describe());
        Assert.Equal(MetaSources.OpenDota, result.Source);
        Assert.Equal("7.42", result.Patch);
        Assert.Equal(Brackets.Every, result.Saved);
        Assert.Equal(110, result.HeroCount);
        Assert.Equal(110, result.IconsDownloaded);
        Assert.Equal(_api.Requests.Count, result.Requests);
        Assert.Equal(3 + (110 * 3) + 110, _api.Requests.Count); // matchups, lanes, benchmarks; portraits

        var divine = _store.Load(Bracket.DivineImmortal).Dataset!;
        Assert.Equal(MetaSources.OpenDota, divine.Source);
        Assert.False(divine.MatchupsAreBracketSpecific);
        Assert.False(divine.HasSynergy);
        Assert.True(divine.PositionsAreEstimated);
        Assert.Equal(Now, divine.FetchedAt);
        Assert.True(MetaSanity.MatchupDirectionCorrelation(divine) > 0.5);
        var carry = divine.Find(_world.Heroes[0].Id)!; // roles: Carry
        Assert.Equal(0, Array.IndexOf(carry.PositionMatches, carry.PositionMatches.Max()));
        Assert.NotEqual(divine.Heroes[0].Matches, _store.Load(Bracket.HeraldGuardian).Dataset!.Heroes[0].Matches);

        Assert.Equal(110, _store.LoadHeroes()!.Heroes.Count);
        Assert.True(File.Exists(Path.Combine(_store.IconDirectory, "hero1.png")));
        Assert.Equal(1.0, progress[^1].Fraction);
        Assert.All(progress.Zip(progress.Skip(1)), pair => Assert.True(pair.Second.Fraction >= pair.First.Fraction));
    }

    [Fact]
    public async Task Only_aggregate_hero_endpoints_are_ever_requested()
    {
        await Service().SyncAsync(new MetaSyncRequest { StratzToken = "token" }, null, Ct);

        Assert.All(_api.Requests, r =>
        {
            Assert.DoesNotContain("player", r.Uri.AbsolutePath, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("matches", r.Uri.AbsolutePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(r.Authorization is null || r.Uri.Host == MetaHosts.Stratz, $"token sent to {r.Uri.Host}");
        });
    }

    [Fact]
    public async Task STRATZ_update_uses_bracket_specific_data_with_synergy()
    {
        var result = await Service().SyncAsync(new MetaSyncRequest { StratzToken = " my-token " }, null, Ct);

        Assert.True(result.Succeeded, result.Describe());
        Assert.Equal(MetaSources.Stratz, result.Source);
        Assert.Null(result.StratzError);
        var stratzRequests = _api.Requests.Where(r => r.Uri.Host == MetaHosts.Stratz).ToList();
        Assert.Equal(5 * (1 + (int)Math.Ceiling(110 / (double)StratzSource.HeroesPerMatchupQuery)), stratzRequests.Count);
        Assert.All(stratzRequests, r => Assert.Equal("Bearer my-token", r.Authorization));
        Assert.DoesNotContain(_api.Requests, r => r.Uri.AbsolutePath.Contains("matchups", StringComparison.Ordinal));

        var divine = _store.Load(Bracket.DivineImmortal).Dataset!;
        Assert.Equal(MetaSources.Stratz, divine.Source);
        Assert.True(divine.MatchupsAreBracketSpecific);
        Assert.True(divine.HasSynergy);
        Assert.False(divine.PositionsAreEstimated);
        Assert.False(_store.Load(Bracket.All).Dataset!.MatchupsAreBracketSpecific);

        var support = divine.Find(_world.Heroes[1].Id)!; // roles: Support
        Assert.Equal([100, 100, 100, 3000, 3000], support.PositionMatches); // the old-patch week was left out
        Assert.Equal(6300, support.Matches);
        Assert.Equal(109, support.Vs.Count);
        Assert.Equal(109, support.With.Count);
        Assert.Contains(stratzRequests, r => r.Body!.Contains("bracketBasicIds: [DIVINE_IMMORTAL]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rejected_token_falls_back_to_OpenDota_and_says_why()
    {
        _api.Override = (request, _) => request.RequestUri!.Host == MetaHosts.Stratz
            ? FakeApi.Json("""{"message":"A bearer token is required"}""", HttpStatusCode.Forbidden)
            : null;

        var result = await Service().SyncAsync(new MetaSyncRequest { StratzToken = "bad" }, null, Ct);

        Assert.True(result.Succeeded, result.Describe());
        Assert.Equal(MetaSources.OpenDota, result.Source);
        Assert.Contains("did not accept the token", result.StratzError, StringComparison.Ordinal);
        Assert.Contains("OpenDota was used instead", result.Describe(), StringComparison.Ordinal);
        Assert.Single(_api.Requests, r => r.Uri.Host == MetaHosts.Stratz);
    }

    [Fact]
    public async Task A_STRATZ_schema_error_falls_back_to_OpenDota()
    {
        _api.Override = (request, _) => request.RequestUri!.Host == MetaHosts.Stratz
            ? FakeApi.Json("""{"errors":[{"message":"The field `winWeek` does not exist on the type `HeroStatsQuery`."}]}""")
            : null;

        var result = await Service().SyncAsync(new MetaSyncRequest { StratzToken = "token" }, null, Ct);

        Assert.True(result.Succeeded);
        Assert.Equal(MetaSources.OpenDota, result.Source);
        Assert.Contains("winWeek", result.StratzError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reversed_matchup_numbers_are_rejected()
    {
        _world.ReverseStratzMatchups = true;

        var result = await Service().SyncAsync(new MetaSyncRequest { StratzToken = "token" }, null, Ct);

        Assert.Equal(MetaSources.OpenDota, result.Source);
        Assert.Contains("reversed", result.StratzError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hero_profiles_are_cached_per_patch_and_reused()
    {
        await Service().SyncAsync(new MetaSyncRequest { DownloadIcons = false }, null, Ct);
        _api.Requests.Clear();

        var result = await Service().SyncAsync(new MetaSyncRequest { DownloadIcons = false }, null, Ct);

        Assert.True(result.Succeeded, result.Describe());
        Assert.Equal(3 + 110, _api.Requests.Count); // hero list, patch, hero stats + matchups only
        Assert.DoesNotContain(_api.Requests, r => r.Uri.AbsolutePath is "/api/benchmarks" or "/api/scenarios/laneRoles");
        var profiles = _store.LoadProfiles("7.42")!;
        Assert.Equal(110, profiles.Heroes.Count);
        Assert.Equal(320, profiles.Find(_world.Heroes[1].Id)!.MedianGpm);
    }

    [Fact]
    public async Task Profiles_of_another_patch_are_not_reused()
    {
        await Service().SyncAsync(new MetaSyncRequest { DownloadIcons = false }, null, Ct);
        _api.Requests.Clear();
        _world.Patch = "7.43";

        await Service().SyncAsync(new MetaSyncRequest { DownloadIcons = false }, null, Ct);

        Assert.Equal(110, _api.Requests.Count(r => r.Uri.AbsolutePath == "/api/benchmarks"));
    }

    [Fact]
    public async Task OpenDota_matchups_from_a_different_population_are_accepted()
    {
        // Live finding: OpenDota's matchup sample disagrees with public win rates (correlation -0.29).
        _world.OpenDotaMatchupsFromOtherPopulation = true;

        var result = await Service().SyncAsync(new MetaSyncRequest { DownloadIcons = false }, null, Ct);

        Assert.True(result.Succeeded, result.Describe());
        Assert.True(MetaSanity.MatchupDirectionCorrelation(_store.Load(Bracket.All).Dataset!) < -0.5);
    }

    [Fact]
    public async Task A_match_starting_mid_update_stops_it_and_changes_nothing()
    {
        await Service().SyncAsync(new MetaSyncRequest { DownloadIcons = false }, null, Ct);
        var before = File.ReadAllBytes(_store.Load(Bracket.All).Path!);
        _api.Requests.Clear();
        _world.Patch = "7.43";
        _api.BeforeAnswer = count => _inMatch = count >= 50;

        var result = await Service().SyncAsync(new MetaSyncRequest(), null, Ct);

        Assert.Equal(MetaSyncOutcome.Blocked, result.Outcome);
        Assert.InRange(_api.Requests.Count, 50, 50 + OpenDotaSource.ParallelRequests - 1); // requests already past the gate finish
        Assert.Equal("7.42", _store.Load(Bracket.All).Dataset!.Patch);
        Assert.Equal(before, File.ReadAllBytes(_store.Load(Bracket.All).Path!));
        Assert.False(Directory.Exists(Path.Combine(_store.Directory, "7.43")));
        Assert.Contains("match started", result.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_changes_nothing()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _api.BeforeAnswer = count =>
        {
            if (count == 20)
            {
                cts.Cancel();
            }
        };

        var result = await Service().SyncAsync(new MetaSyncRequest(), null, cts.Token);

        Assert.Equal(MetaSyncOutcome.Cancelled, result.Outcome);
        Assert.Null(_store.Load(Bracket.All).Dataset);
        Assert.Null(_store.LoadHeroes());
    }

    [Fact]
    public async Task An_OpenDota_outage_keeps_the_previous_data()
    {
        await Service().SyncAsync(new MetaSyncRequest { DownloadIcons = false }, null, Ct);
        _api.Override = (request, _) => request.RequestUri!.AbsolutePath.Contains("/matchups", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : null;

        var result = await Service().SyncAsync(new MetaSyncRequest(), null, Ct);

        Assert.Equal(MetaSyncOutcome.Failed, result.Outcome);
        Assert.Contains("500", result.Error, StringComparison.Ordinal);
        Assert.Contains("previous data is still used", result.Describe(), StringComparison.Ordinal);
        Assert.NotNull(_store.Load(Bracket.All).Dataset);
    }

    [Fact]
    public async Task The_cached_hero_list_is_used_when_the_download_fails()
    {
        await Service().SyncAsync(new MetaSyncRequest { DownloadIcons = false }, null, Ct);
        _api.Override = (request, _) => request.RequestUri!.AbsolutePath == "/api/constants/heroes"
            ? new HttpResponseMessage(HttpStatusCode.BadGateway)
            : null;

        var result = await Service().SyncAsync(new MetaSyncRequest { DownloadIcons = false }, null, Ct);

        Assert.True(result.Succeeded, result.Describe());
        Assert.Equal(110, result.HeroCount);
    }

    [Fact]
    public async Task Stops_early_when_the_OpenDota_daily_allowance_is_too_low()
    {
        _api.Override = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath != "/api/heroStats")
            {
                return null;
            }

            var response = FakeApi.Json(_world.HeroStatsJson());
            response.Headers.Add("X-Rate-Limit-Remaining-Day", "40");
            return response;
        };

        var result = await Service().SyncAsync(new MetaSyncRequest(), null, Ct);

        Assert.Equal(MetaSyncOutcome.Failed, result.Outcome);
        Assert.Contains("allowance for today", result.Error, StringComparison.Ordinal);
        Assert.Equal(3, _api.Requests.Count);
    }

    [Fact]
    public async Task Token_check_returns_the_newest_game_version()
    {
        var version = await new StratzSource(_http, "token").TestTokenAsync(Ct);

        Assert.Equal("7.42", version);
    }

    [Fact]
    public async Task Portraits_that_are_not_PNG_are_rejected_and_existing_ones_are_kept()
    {
        var heroes = new HeroCatalog
        {
            Heroes =
            [
                new HeroDefinition { Id = 1, NpcName = "npc_dota_hero_hero1", ShortName = "hero1", DisplayName = "Hero 1", IconPath = "/apps/dota2/images/dota_react/heroes/hero1.png" },
                new HeroDefinition { Id = 2, NpcName = "npc_dota_hero_hero2", ShortName = "hero2", DisplayName = "Hero 2" },
            ],
        };
        var icons = new HeroIconCache(_http, _store.IconDirectory);
        _api.Override = (request, _) => request.RequestUri!.AbsolutePath.EndsWith("hero2.png", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>not an image</html>") }
            : null;

        var (downloaded, failed) = await icons.DownloadMissingAsync(heroes.Heroes, null, Ct);
        var again = await icons.DownloadMissingAsync(heroes.Heroes, null, Ct);

        Assert.Equal(1, downloaded);
        Assert.Equal(["Hero 2"], failed);
        Assert.True(icons.Has(heroes.Heroes[0]));
        Assert.False(icons.Has(heroes.Heroes[1]));
        Assert.Equal(0, again.Downloaded);
        Assert.Equal(3, _api.Requests.Count);
    }

    private sealed class ListProgress(List<MetaSyncProgress> list) : IProgress<MetaSyncProgress>
    {
        public void Report(MetaSyncProgress value) => list.Add(value);
    }
}

public sealed class StratzParserTests
{
    [Fact]
    public void Weeks_cover_the_patch_and_are_capped()
    {
        var now = new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);

        Assert.Equal(3, StratzSource.WeeksToFetch(now.AddDays(-9), now));
        Assert.Equal(1 + 1, StratzSource.WeeksToFetch(now.AddDays(-1), now));
        Assert.Equal(StratzSource.MaxWeeks, StratzSource.WeeksToFetch(now.AddDays(-200), now));
        Assert.Equal(2, StratzSource.WeeksToFetch(null, now));
    }

    [Fact]
    public void Queries_inline_only_numbers_and_bracket_names()
    {
        var matchups = StratzQueries.Matchups([1, 2, 155], Bracket.HeraldGuardian);
        var positions = StratzQueries.Positions(Bracket.DivineImmortal, 2);

        Assert.Contains("heroIds: [1, 2, 155]", matchups, StringComparison.Ordinal);
        Assert.Contains("bracketBasicIds: [HERALD_GUARDIAN]", matchups, StringComparison.Ordinal);
        Assert.DoesNotContain("bracket", StratzQueries.Matchups([1], Bracket.All), StringComparison.Ordinal);
        Assert.Contains("p5: winWeek(take: 2, positionIds: [POSITION_5], bracketIds: [DIVINE, IMMORTAL])", positions, StringComparison.Ordinal);
    }
}

using System.Net;
using System.Net.Http.Headers;
using Watchtower.Draft.Data.Http;
using Watchtower.Draft.Data.Sources;

namespace Watchtower.Draft.Data.Tests;

public sealed class MetaHttpPolicyTests
{
    [Theory]
    [InlineData("https://api.opendota.com/api/constants/heroes")]
    [InlineData("https://api.opendota.com/api/constants/patch")]
    [InlineData("https://api.opendota.com/api/heroStats")]
    [InlineData("https://api.opendota.com/api/heroes/1/matchups")]
    [InlineData("https://api.opendota.com/api/heroes/155/matchups")]
    [InlineData("https://api.opendota.com/api/scenarios/laneRoles?hero_id=14")]
    [InlineData("https://api.opendota.com/api/benchmarks?hero_id=103")]
    [InlineData("https://cdn.cloudflare.steamstatic.com/apps/dota2/images/dota_react/heroes/antimage.png")]
    public void Hero_statistics_requests_are_allowed(string url) =>
        Assert.True(MetaHttpPolicy.IsAllowed(new HttpRequestMessage(HttpMethod.Get, url), null, out var reason), reason);

    [Theory]
    [InlineData("http://api.opendota.com/api/heroStats")] // not HTTPS
    [InlineData("https://api.opendota.com:8443/api/heroStats")] // odd port
    [InlineData("https://api.opendota.com/api/players/39734272")] // player profile
    [InlineData("https://api.opendota.com/api/players/39734272/matches")]
    [InlineData("https://api.opendota.com/api/matches/8123456789")] // match details
    [InlineData("https://api.opendota.com/api/live")]
    [InlineData("https://api.opendota.com/api/search?q=name")]
    [InlineData("https://api.opendota.com/api/heroes/1/players")]
    [InlineData("https://api.opendota.com/api/heroStats?account_id=1")]
    [InlineData("https://api.opendota.com/api/scenarios/laneRoles?hero_id=1&account_id=2")]
    [InlineData("https://api.opendota.com/api/benchmarks?account_id=2")]
    [InlineData("https://example.com/api/heroStats")]
    [InlineData("https://api.opendota.com.evil.example/api/heroStats")]
    [InlineData("https://cdn.cloudflare.steamstatic.com/steamcommunity/public/images/avatars/ab.jpg")]
    [InlineData("https://cdn.cloudflare.steamstatic.com/apps/dota2/images/dota_react/heroes/../../x.png")]
    [InlineData("https://user:pw@api.opendota.com/api/heroStats")]
    public void Anything_else_is_refused(string url) =>
        Assert.False(MetaHttpPolicy.IsAllowed(new HttpRequestMessage(HttpMethod.Get, url), null, out _));

    [Fact]
    public void OpenDota_must_be_GET() =>
        Assert.False(MetaHttpPolicy.IsAllowed(new HttpRequestMessage(HttpMethod.Post, "https://api.opendota.com/api/heroStats"), "{}", out _));

    [Fact]
    public void The_token_is_only_ever_sent_to_STRATZ()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "https://api.opendota.com/api/heroStats");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "secret");

        Assert.False(MetaHttpPolicy.IsAllowed(request, null, out var reason));
        Assert.Contains("credentials", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_query_Watchtower_sends_to_STRATZ_passes()
    {
        Assert.Null(MetaHttpPolicy.CheckGraphQl(StratzQueries.GameVersions));
        foreach (var bracket in Brackets.Every)
        {
            Assert.Null(MetaHttpPolicy.CheckGraphQl(StratzQueries.Positions(bracket, 3)));
            Assert.Null(MetaHttpPolicy.CheckGraphQl(StratzQueries.Matchups([1, 2, 3, 155], bracket)));
        }
    }

    [Theory]
    [InlineData("{ player(steamAccountId: 1) { matches { id } } }", "player")]
    [InlineData("query { heroStats { winWeek { heroId } } player(steamAccountId: 1) { id } }", "player")]
    [InlineData("{ heroStats { matchUp(heroId: 1) { heroId } } match(id: 1) { id } }", "match")]
    [InlineData("{ heroStats(matchId: 5) { winWeek { heroId } } }", "matchId")]
    [InlineData("{ heroStats { stats { steamAccount { name } } } }", "steamAccount")]
    [InlineData("{ live { matches { matchId } } }", "live")]
    [InlineData("mutation { heroStats { x } }", "queries")]
    [InlineData("{ leaderboard { season } }", "leaderboard")]
    [InlineData("{ guild(id: 1) { name } }", "guild")]
    [InlineData("{ __schema { types { name } } }", "introspection")]
    [InlineData("{ x: items { id } }", "items")]
    [InlineData("{ heroStats { winWeek { heroId } }", "read")]
    public void STRATZ_queries_for_players_matches_or_other_data_are_refused(string query, string expected)
    {
        var problem = MetaHttpPolicy.CheckGraphQl(query);

        Assert.NotNull(problem);
        Assert.Contains(expected, problem, StringComparison.Ordinal);
    }

    [Fact]
    public void STRATZ_requests_must_be_POST_to_graphql_with_a_query()
    {
        static HttpRequestMessage Post(string url) => new(HttpMethod.Post, url);
        var body = """{"query":"{ heroStats { winWeek { heroId } } }"}""";

        Assert.True(MetaHttpPolicy.IsAllowed(Post("https://api.stratz.com/graphql"), body, out var reason), reason);
        Assert.False(MetaHttpPolicy.IsAllowed(new HttpRequestMessage(HttpMethod.Get, "https://api.stratz.com/graphql"), body, out _));
        Assert.False(MetaHttpPolicy.IsAllowed(Post("https://api.stratz.com/api/v1/Player/1"), body, out _));
        Assert.False(MetaHttpPolicy.IsAllowed(Post("https://api.stratz.com/graphql"), "not json", out _));
        Assert.False(MetaHttpPolicy.IsAllowed(Post("https://api.stratz.com/graphql"), """{"query":"{ player(steamAccountId: 1) { id } }"}""", out _));
    }
}

public sealed class MetaHttpClientTests
{
    private readonly FakeApi _api = new(new SyntheticWorld(3));
    private bool _inMatch;

    private MetaHttpClient Client(MetaHttpOptions? options = null) =>
        new(() => !_inMatch, options ?? MetaHttpOptions.Immediate, _api);

    [Fact]
    public async Task Sends_a_generic_user_agent_to_OpenDota_and_STRATZ_API_to_STRATZ()
    {
        using var client = Client();

        await client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken);
        await client.PostGraphQlAsync(StratzSource.Endpoint, StratzQueries.GameVersions, "tok", TestContext.Current.CancellationToken);

        Assert.Equal("Watchtower-Dota-Overlay/0.1", _api.Requests[0].UserAgent);
        Assert.Null(_api.Requests[0].Authorization);
        Assert.Equal("STRATZ_API", _api.Requests[1].UserAgent);
        Assert.Equal("Bearer tok", _api.Requests[1].Authorization);
    }

    [Fact]
    public async Task Nothing_is_sent_during_a_match()
    {
        using var client = Client();
        _inMatch = true;

        await Assert.ThrowsAsync<NetworkBlockedException>(() =>
            client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken));
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task Refused_requests_never_reach_the_network()
    {
        using var client = Client();

        await Assert.ThrowsAsync<MetaRequestRefusedException>(() =>
            client.GetStringAsync(new Uri("https://api.opendota.com/api/players/1"), TestContext.Current.CancellationToken));
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task Rate_limits_and_server_errors_are_retried()
    {
        var failures = 2;
        _api.Override = (_, _) => failures-- > 0
            ? new HttpResponseMessage(failures == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.BadGateway)
            : null;
        using var client = Client();

        var json = await client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken);

        Assert.StartsWith("[", json, StringComparison.Ordinal);
        Assert.Equal(3, _api.Requests.Count);
    }

    [Fact]
    public async Task Gives_up_after_the_last_attempt_with_a_readable_error()
    {
        _api.Override = (_, _) => FakeApi.Json("""{"error":"down for maintenance"}""", HttpStatusCode.ServiceUnavailable);
        using var client = Client();

        var ex = await Assert.ThrowsAsync<MetaHttpException>(() =>
            client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.Status);
        Assert.Contains("down for maintenance", ex.Message, StringComparison.Ordinal);
        Assert.Equal(3, _api.Requests.Count);
    }

    [Fact]
    public async Task Client_errors_are_not_retried_and_redirects_are_not_followed()
    {
        _api.Override = (_, _) =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://example.com/");
            return redirect;
        };
        using var client = Client();

        var ex = await Assert.ThrowsAsync<MetaHttpException>(() =>
            client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken));

        Assert.Contains("redirect", ex.Message, StringComparison.Ordinal);
        Assert.Single(_api.Requests);
    }

    [Fact]
    public async Task Requests_to_one_host_are_paced()
    {
        using var client = Client(MetaHttpOptions.Immediate with { OpenDotaInterval = TimeSpan.FromMilliseconds(300) });
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken);
        await client.GetStringAsync(new Uri("https://cdn.cloudflare.steamstatic.com/apps/dota2/images/dota_react/heroes/hero1.png"), TestContext.Current.CancellationToken);
        var otherHost = watch.Elapsed;
        await client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken);

        Assert.True(otherHost < TimeSpan.FromMilliseconds(250), $"another host is not held back ({otherHost.TotalMilliseconds} ms)");
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(280), $"the second OpenDota request waited ({watch.Elapsed.TotalMilliseconds} ms)");
    }

    [Fact]
    public async Task A_refused_OpenDota_request_holds_every_request_for_a_minute()
    {
        // OpenDota counts refused requests too, so retrying inside the same minute only makes it worse.
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 8, 35, 20, TimeSpan.Zero));
        _api.Override = (_, _) => FakeApi.Json("""{"error":"minute rate limit exceeded"}""", HttpStatusCode.TooManyRequests);
        var options = MetaHttpOptions.Immediate with { MaxAttempts = 1, OpenDotaMinuteMargin = TimeSpan.FromSeconds(3) };
        using var client = new MetaHttpClient(() => true, options, _api, time);

        await Assert.ThrowsAsync<MetaHttpException>(() =>
            client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken));

        Assert.Equal(new DateTimeOffset(2026, 11, 27, 8, 36, 23, TimeSpan.Zero), client.NextStart(MetaHosts.OpenDota));
    }

    [Fact]
    public async Task A_nearly_used_minute_allowance_pauses_before_it_runs_out()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 11, 27, 8, 35, 50, TimeSpan.Zero));
        var remaining = 10;
        _api.Override = (_, _) =>
        {
            var response = FakeApi.Json("[]");
            response.Headers.Add("X-Rate-Limit-Remaining-Minute", (remaining--).ToString(System.Globalization.CultureInfo.InvariantCulture));
            return response;
        };
        var options = MetaHttpOptions.Immediate with { OpenDotaMinuteMargin = TimeSpan.FromSeconds(3) };
        using var client = new MetaHttpClient(() => true, options, _api, time);

        for (var i = 0; i < 6; i++)
        {
            await client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken);
            Assert.True(client.NextStart(MetaHosts.OpenDota) <= time.GetUtcNow(), "no pause while plenty is left");
        }

        await client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken); // 4 left

        Assert.Equal(new DateTimeOffset(2026, 11, 27, 8, 36, 53, TimeSpan.Zero), client.NextStart(MetaHosts.OpenDota));
    }

    [Fact]
    public async Task Reads_the_OpenDota_daily_allowance()
    {
        _api.Override = (_, _) =>
        {
            var response = FakeApi.Json("[]");
            response.Headers.Add("X-Rate-Limit-Remaining-Day", "1234");
            return response;
        };
        using var client = Client();

        await client.GetStringAsync(new Uri("https://api.opendota.com/api/heroStats"), TestContext.Current.CancellationToken);

        Assert.Equal(1234, client.OpenDotaRemainingToday);
    }

    [Fact]
    public async Task Graphql_body_is_json_with_the_query()
    {
        using var client = Client();

        await client.PostGraphQlAsync(StratzSource.Endpoint, "{ constants { gameVersions { id } } }", "t", TestContext.Current.CancellationToken);

        Assert.Equal("""{"query":"{ constants { gameVersions { id } } }"}""", _api.Requests[0].Body);
    }
}

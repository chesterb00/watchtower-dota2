using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.App.Draft;
using Watchtower.Core.Configuration;
using Watchtower.Draft.Data;
using Watchtower.Draft.Data.Http;
using Watchtower.Draft.Data.Sync;

namespace Watchtower.App.Tests;

public sealed class StratzTokenStoreTests
{
    [Fact]
    public void Token_is_encrypted_at_rest_and_round_trips()
    {
        var settings = new AppSettings();
        var saves = 0;
        var store = new StratzTokenStore(settings, () => saves++);

        Assert.True(store.Save("  Bearer eyJhbGciOiJIUzI1NiJ9.payload.signature  "));

        Assert.True(store.HasToken);
        Assert.Equal(1, saves);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", settings.Data.StratzTokenProtected, StringComparison.Ordinal);
        Assert.Equal("eyJhbGciOiJIUzI1NiJ9.payload.signature", store.Load());

        store.Clear();
        Assert.False(store.HasToken);
        Assert.Null(store.Load());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two words")]
    [InlineData("Bearer ")]
    public void Things_that_are_not_tokens_are_refused(string text)
    {
        var settings = new AppSettings();

        Assert.False(new StratzTokenStore(settings, () => { }).Save(text));
        Assert.Null(settings.Data.StratzTokenProtected);
    }

    [Fact]
    public void A_token_from_another_user_or_pc_reads_as_missing()
    {
        Assert.Null(StratzTokenStore.Unprotect("bm90IGEgZHBhcGkgYmxvYg=="));
        Assert.Null(StratzTokenStore.Unprotect("not base64!"));
        Assert.Null(StratzTokenStore.Unprotect(null));
    }

    [Fact]
    public void The_token_is_never_exported()
    {
        var settings = new AppSettings();
        new StratzTokenStore(settings, () => { }).Save("secret-token");

        var bundle = SettingsBundle.Create(settings, "{}", DateTimeOffset.UnixEpoch);

        Assert.DoesNotContain(settings.Data.StratzTokenProtected!, bundle, StringComparison.Ordinal);
    }
}

public sealed class MetaDataControllerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("watchtower-app-meta-").FullName;
    private readonly AppSettings _settings = new();
    private readonly MiniApi _api = new();
    private bool _inMatch;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private MetaDataController Controller(StratzTokenStore? tokens = null) => new(
        Path.Combine(_dir, "meta"),
        _settings,
        tokens ?? new StratzTokenStore(_settings, () => { }),
        () => !_inMatch,
        NullLoggerFactory.Instance,
        _api,
        MetaHttpOptions.Immediate,
        minimumHeroes: 3);

    [Fact]
    public async Task An_update_runs_in_the_background_and_reports_once()
    {
        using var controller = Controller();
        var finished = new List<(MetaSyncResult Result, bool SyncingDuringEvent)>();
        controller.Finished += (_, result) => finished.Add((result, controller.IsSyncing));

        var first = controller.StartSync();
        var second = controller.StartSync();
        var result = await first.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Same(first, second);
        Assert.True(result.Succeeded, result.Describe());
        Assert.Equal(MetaSources.OpenDota, result.Source);
        Assert.Single(finished);
        Assert.False(finished[0].SyncingDuringEvent);
        Assert.False(controller.IsSyncing);
        Assert.Same(result, controller.LastResult);
        Assert.NotNull(controller.LoadSelected().Dataset);
        Assert.Equal(3, result.IconsDownloaded);
    }

    [Fact]
    public async Task The_selected_bracket_comes_from_settings()
    {
        _settings.Draft.Bracket = "LegendAncient";
        using var controller = Controller();

        await controller.StartSync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(Bracket.LegendAncient, controller.SelectedBracket);
        Assert.Equal(Bracket.LegendAncient, controller.LoadSelected().Dataset!.Bracket);
    }

    [Fact]
    public async Task Nothing_is_downloaded_during_a_match()
    {
        _inMatch = true;
        using var controller = Controller();

        var result = await controller.StartSync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(MetaSyncOutcome.Blocked, result.Outcome);
        Assert.Equal(0, _api.Count);
    }

    [Fact]
    public async Task A_saved_token_is_used_and_a_STRATZ_failure_falls_back()
    {
        var tokens = new StratzTokenStore(_settings, () => { });
        tokens.Save("my-token");
        using var controller = Controller(tokens);

        var result = await controller.StartSync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(MetaSources.OpenDota, result.Source);
        Assert.NotNull(result.StratzError);
        Assert.Equal("Bearer my-token", _api.StratzAuthorization);
    }

    [Fact]
    public async Task Token_test_reports_a_rejected_token_in_plain_words()
    {
        using var controller = Controller();

        var (ok, message) = await controller.TestTokenAsync("bad", TestContext.Current.CancellationToken);

        Assert.False(ok);
        Assert.Contains("did not accept the token", message, StringComparison.Ordinal);
    }

    /// <summary>Three heroes from OpenDota and the CDN; STRATZ rejects every token.</summary>
    private sealed class MiniApi : HttpMessageHandler
    {
        private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0];

        public int Count { get; private set; }

        public string? StratzAuthorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            if (uri.Host == MetaHosts.Stratz)
            {
                StratzAuthorization = request.Headers.Authorization?.ToString();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }

            if (uri.Host == MetaHosts.SteamCdn)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) });
            }

            var json = path switch
            {
                "/api/constants/heroes" => """
                    {"1":{"id":1,"name":"npc_dota_hero_antimage","localized_name":"Anti-Mage","roles":["Carry"],"img":"/apps/dota2/images/dota_react/heroes/antimage.png?"},
                     "2":{"id":2,"name":"npc_dota_hero_axe","localized_name":"Axe","roles":["Initiator"],"img":"/apps/dota2/images/dota_react/heroes/axe.png?"},
                     "5":{"id":5,"name":"npc_dota_hero_crystal_maiden","localized_name":"Crystal Maiden","roles":["Support"],"img":"/apps/dota2/images/dota_react/heroes/crystal_maiden.png?"}}
                    """,
                "/api/constants/patch" => """[{"name":"7.42","date":"2026-11-18T21:28:07.019Z","id":61}]""",
                "/api/heroStats" => """
                    [{"id":1,"1_pick":100,"1_win":55,"2_pick":100,"2_win":55,"3_pick":100,"3_win":55,"4_pick":100,"4_win":55,"5_pick":100,"5_win":55,"6_pick":100,"6_win":55,"7_pick":100,"7_win":55,"8_pick":100,"8_win":55,"pub_pick":800,"pub_win":440},
                     {"id":2,"1_pick":100,"1_win":50,"2_pick":100,"2_win":50,"3_pick":100,"3_win":50,"4_pick":100,"4_win":50,"5_pick":100,"5_win":50,"6_pick":100,"6_win":50,"7_pick":100,"7_win":50,"8_pick":100,"8_win":50,"pub_pick":800,"pub_win":400},
                     {"id":5,"1_pick":100,"1_win":45,"2_pick":100,"2_win":45,"3_pick":100,"3_win":45,"4_pick":100,"4_win":45,"5_pick":100,"5_win":45,"6_pick":100,"6_win":45,"7_pick":100,"7_win":45,"8_pick":100,"8_win":45,"pub_pick":800,"pub_win":360}]
                    """,
                "/api/scenarios/laneRoles" => """[{"hero_id":1,"lane_role":1,"time":1800,"games":"100","wins":"50"}]""",
                "/api/benchmarks" => """{"result":{"gold_per_min":[{"percentile":0.5,"value":450}]}}""",
                _ when path.EndsWith("/matchups", StringComparison.Ordinal) => """[{"hero_id":1,"games_played":50,"wins":25},{"hero_id":2,"games_played":40,"wins":20},{"hero_id":5,"games_played":30,"wins":15}]""",
                _ => null,
            };
            return Task.FromResult(json is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}

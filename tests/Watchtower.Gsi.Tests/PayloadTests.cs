using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Watchtower.Gsi.Http;
using Watchtower.Gsi.Recording;
using Watchtower.Gsi.State;

namespace Watchtower.Gsi.Tests;

public sealed class PayloadTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 26, 20, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Parser_reads_player_mode_payload()
    {
        using var doc = JsonDocument.Parse(Payloads.PlayerInGame);

        var state = GsiPayloadParser.Parse(doc.RootElement, Now);

        Assert.Equal(47, state.Provider!.Version);
        Assert.Equal(GameRulesState.GameInProgress, state.Map!.GameState);
        Assert.Equal(641, state.Map.ClockTime);
        Assert.False(state.Map.IsDaytime);
        Assert.False(state.Map.IsPaused);
        Assert.Equal("8123456789", state.Map.MatchId);
        Assert.Equal(Team.Dire, state.Player!.Team);
        Assert.Equal("npc_dota_hero_axe", state.Hero!.Name);
        Assert.Equal(0, state.Draft!.PropertyCount);
        var roshan = Assert.Single(state.Events);
        Assert.Equal("roshan_killed", roshan.Type);
        Assert.Equal(730, roshan.GameTime);
    }

    [Fact]
    public void Parsed_model_has_no_identity_fields_at_all()
    {
        var identity = new[] { "steam", "account", "name" };
        var playerProperties = typeof(PlayerInfo).GetProperties().Select(p => p.Name.ToLowerInvariant());

        Assert.DoesNotContain(playerProperties, p => identity.Any(p.Contains));
    }

    [Fact]
    public void Parser_tolerates_strings_for_numbers_missing_blocks_and_unknown_states()
    {
        using var doc = JsonDocument.Parse("""
            { "map": { "clock_time": "-75", "game_state": "DOTA_GAMERULES_STATE_SOMETHING_NEW", "paused": 1 } }
            """);

        var state = GsiPayloadParser.Parse(doc.RootElement, Now);

        Assert.Equal(-75, state.Map!.ClockTime);
        Assert.Equal(GameRulesState.Unknown, state.Map.GameState);
        Assert.Equal("DOTA_GAMERULES_STATE_SOMETHING_NEW", state.Map.RawGameState);
        Assert.True(state.Map.IsPaused);
        Assert.Null(state.Player);
        Assert.Null(state.Hero);
        Assert.Empty(state.Events);
    }

    [Fact]
    public void Spectator_payloads_are_recognised_and_carry_no_local_hero()
    {
        using var doc = JsonDocument.Parse("""
            { "player": { "team2": { "player0": { "steamid": "1", "name": "x" } } },
              "hero": { "team2": { "player0": { "name": "npc_dota_hero_axe" } } } }
            """);

        var state = GsiPayloadParser.Parse(doc.RootElement, Now);

        Assert.Equal(Team.Spectator, state.Player!.Team);
        Assert.Null(state.Hero);
    }

    [Fact]
    public void Redactor_removes_token_ids_and_player_names_but_keeps_hero_and_map_names()
    {
        var node = JsonNode.Parse(Payloads.PlayerInGame)!;

        GsiRedactor.Redact(node);
        var text = node.ToJsonString();

        Assert.DoesNotContain("76561198000000000", text, StringComparison.Ordinal);
        Assert.DoesNotContain("39734272", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SomePlayer", text, StringComparison.Ordinal);
        Assert.DoesNotContain("OldName", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Payloads.Token, text, StringComparison.Ordinal);
        Assert.Contains("npc_dota_hero_axe", text, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"start\"", text, StringComparison.Ordinal);
        Assert.Contains("\"team_name\":\"dire\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Redactor_covers_spectator_layout()
    {
        var node = JsonNode.Parse("""{ "player": { "team2": { "player0": { "steamid": "765", "name": "Pro Player", "kills": 3 } } } }""");

        GsiRedactor.Redact(node);

        Assert.Equal("""{"player":{"team2":{"player0":{"kills":3}}}}""", node!.ToJsonString());
    }

    [Fact]
    public void Processor_rejects_missing_or_wrong_token_and_malformed_json()
    {
        var store = new GameStateStore();
        var processor = new GsiPayloadProcessor(Payloads.Token, store);

        Assert.Equal(GsiProcessResult.Malformed, processor.Process(Encoding.UTF8.GetBytes("{ nope")));
        Assert.Equal(GsiProcessResult.Malformed, processor.Process(Encoding.UTF8.GetBytes("[]")));
        Assert.Equal(GsiProcessResult.Unauthorized, processor.Process(Encoding.UTF8.GetBytes("""{ "map": {} }""")));
        Assert.Equal(GsiProcessResult.Unauthorized, processor.Process(Encoding.UTF8.GetBytes(
            """{ "auth": { "token": "ffffffffffffffffffffffffffffffff" } }""")));
        Assert.Null(store.Current);

        Assert.Equal(GsiProcessResult.Accepted, processor.Process(Encoding.UTF8.GetBytes(Payloads.PlayerInGame)));
        Assert.Equal(GameRulesState.GameInProgress, store.Current!.Map!.GameState);
    }

    [Fact]
    public void Recorder_writes_redacted_jsonl_that_reads_back()
    {
        var store = new GameStateStore();
        using var recorder = new GsiSessionRecorder(_dir.Path);
        var processor = new GsiPayloadProcessor(Payloads.Token, store, recorder);
        var path = recorder.Start();

        processor.Process(Encoding.UTF8.GetBytes(Payloads.PlayerInGame));
        processor.Process(Encoding.UTF8.GetBytes(Payloads.PlayerInGame));
        recorder.Stop();
        processor.Process(Encoding.UTF8.GetBytes(Payloads.PlayerInGame)); // not recorded

        var text = File.ReadAllText(path);
        Assert.DoesNotContain("SomePlayer", text, StringComparison.Ordinal);
        Assert.DoesNotContain("76561198000000000", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Payloads.Token, text, StringComparison.Ordinal);
        var entries = GsiSessionRecorder.Read(path).ToList();
        Assert.Equal(2, entries.Count);
        Assert.Equal("npc_dota_hero_axe", entries[0].Payload["hero"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public void Store_tracks_connection_and_goes_stale_after_missed_heartbeats()
    {
        var time = new ManualTimeProvider(Now);
        var store = new GameStateStore(time);
        var statuses = new List<GsiConnectionStatus>();
        store.StatusChanged += (_, s) => statuses.Add(s);
        var state = new GameState(Now, null, null, null, null, null, []);

        Assert.Equal(GsiConnectionStatus.WaitingForData, store.Status);
        store.Update(state);
        time.Advance(TimeSpan.FromSeconds(10));
        store.CheckStaleness();
        Assert.Equal(GsiConnectionStatus.Connected, store.Status);

        time.Advance(TimeSpan.FromSeconds(2));
        store.CheckStaleness();
        Assert.Equal(GsiConnectionStatus.Lost, store.Status);

        store.Update(state);
        Assert.Equal(new[] { GsiConnectionStatus.Connected, GsiConnectionStatus.Lost, GsiConnectionStatus.Connected }, statuses);
        Assert.Equal(2, store.PayloadCount);
    }
}

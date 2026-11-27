using Watchtower.Gsi.Modes;
using Watchtower.Gsi.Simulation;
using Watchtower.Gsi.State;

namespace Watchtower.Gsi.Tests;

public sealed class ModeControllerTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 26, 20, 0, 0, TimeSpan.Zero);
    private readonly ManualTimeProvider _time = new(Start);
    private readonly GameStateStore _store;
    private readonly ModeController _modes;

    public ModeControllerTests()
    {
        _store = new GameStateStore(_time);
        _modes = new ModeController(_store, _time);
    }

    [Theory]
    [InlineData(GameRulesState.HeroSelection, Team.Radiant, OverlayMode.Draft)]
    [InlineData(GameRulesState.HeroSelection, Team.Dire, OverlayMode.Draft)]
    [InlineData(GameRulesState.HeroSelection, Team.Spectator, OverlayMode.Hidden)]
    [InlineData(GameRulesState.HeroSelection, Team.Unknown, OverlayMode.Hidden)]
    [InlineData(GameRulesState.StrategyTime, Team.Radiant, OverlayMode.Hud)]
    [InlineData(GameRulesState.TeamShowcase, Team.Radiant, OverlayMode.Hud)]
    [InlineData(GameRulesState.WaitForMapToLoad, Team.Radiant, OverlayMode.Hud)]
    [InlineData(GameRulesState.PreGame, Team.Dire, OverlayMode.Hud)]
    [InlineData(GameRulesState.GameInProgress, Team.Spectator, OverlayMode.Hud)]
    [InlineData(GameRulesState.PostGame, Team.Radiant, OverlayMode.Hidden)]
    [InlineData(GameRulesState.WaitForPlayersToLoad, Team.Radiant, OverlayMode.Hidden)]
    [InlineData(GameRulesState.Unknown, Team.Radiant, OverlayMode.Hidden)]
    public void Game_state_maps_to_overlay_mode(GameRulesState state, Team team, OverlayMode expected) =>
        Assert.Equal(expected, ModeController.Map(GsiConnectionStatus.Connected, Payload(state, team)));

    [Fact]
    public void No_map_block_or_no_connection_means_hidden()
    {
        Assert.Equal(OverlayMode.Hidden, ModeController.Map(GsiConnectionStatus.Connected, new GameState(Start, null, null, null, null, null, [])));
        Assert.Equal(OverlayMode.Hidden, ModeController.Map(GsiConnectionStatus.Lost, Payload(GameRulesState.GameInProgress, Team.Radiant)));
    }

    [Fact]
    public void Synthetic_match_switches_hidden_draft_hud_hidden()
    {
        var modes = new List<OverlayMode>();
        _modes.ModeChanged += (_, mode) => modes.Add(mode);

        foreach (var (_, payload) in SyntheticMatch.Generate(new SyntheticMatchOptions { GameMinutes = 1, PreGameSeconds = 3 }))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(payload.ToJsonString());
            _store.Update(GsiPayloadParser.Parse(doc.RootElement, _time.GetUtcNow()));
        }

        Assert.Equal(new[] { OverlayMode.Draft, OverlayMode.Hud, OverlayMode.Hidden }, modes);
    }

    [Fact]
    public void Lost_connection_hides_everything()
    {
        _store.Update(Payload(GameRulesState.GameInProgress, Team.Radiant));
        Assert.Equal(OverlayMode.Hud, _modes.Mode);

        _time.Advance(TimeSpan.FromSeconds(30));
        _store.CheckStaleness();

        Assert.Equal(OverlayMode.Hidden, _modes.Mode);
    }

    [Fact]
    public void Capture_lease_exists_only_during_hero_selection()
    {
        Assert.Null(_modes.TryAcquireCaptureLease());

        _store.Update(Payload(GameRulesState.StrategyTime, Team.Radiant));
        Assert.Null(_modes.TryAcquireCaptureLease());

        _store.Update(Payload(GameRulesState.HeroSelection, Team.Radiant));
        var lease = _modes.TryAcquireCaptureLease();
        Assert.NotNull(lease);
        Assert.True(lease.IsValid);
    }

    [Fact]
    public void Capture_lease_is_revoked_the_moment_hero_selection_ends_and_never_revives()
    {
        _store.Update(Payload(GameRulesState.HeroSelection, Team.Radiant));
        var lease = _modes.TryAcquireCaptureLease()!;

        _store.Update(Payload(GameRulesState.StrategyTime, Team.Radiant));
        Assert.False(lease.IsValid);

        _store.Update(Payload(GameRulesState.HeroSelection, Team.Radiant)); // e.g. a new match
        Assert.False(lease.IsValid);
        Assert.True(_modes.TryAcquireCaptureLease()!.IsValid);
    }

    [Fact]
    public void Capture_lease_expires_without_fresh_hero_selection_payloads()
    {
        _store.Update(Payload(GameRulesState.HeroSelection, Team.Radiant));
        var lease = _modes.TryAcquireCaptureLease()!;

        _time.Advance(TimeSpan.FromSeconds(4));
        Assert.True(lease.IsValid);
        _store.Update(Payload(GameRulesState.HeroSelection, Team.Radiant)); // heartbeat keeps it alive
        _time.Advance(TimeSpan.FromSeconds(4));
        Assert.True(lease.IsValid);

        _time.Advance(TimeSpan.FromSeconds(2)); // > 5 s since the last hero-selection payload
        Assert.False(lease.IsValid);
        Assert.Null(_modes.TryAcquireCaptureLease());
    }

    [Fact]
    public void Spectating_a_draft_never_grants_a_lease()
    {
        _store.Update(Payload(GameRulesState.HeroSelection, Team.Spectator));

        Assert.Equal(OverlayMode.Hidden, _modes.Mode);
        Assert.Null(_modes.TryAcquireCaptureLease());
    }

    private GameState Payload(GameRulesState state, Team team) => new(
        _time.GetUtcNow(),
        null,
        new MapState("start", "0", 0, 0, true, false, 0, 0, state, null, false, null, null, null, null),
        new PlayerInfo(team, "playing"),
        null,
        null,
        []);
}

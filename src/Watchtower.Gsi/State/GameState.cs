namespace Watchtower.Gsi.State;

/// <summary>Values of GSI <c>map.game_state</c>.</summary>
public enum GameRulesState
{
    Unknown,
    Init,
    WaitForPlayersToLoad,
    CustomGameSetup,
    PlayerDraft,
    HeroSelection,
    StrategyTime,
    TeamShowcase,
    WaitForMapToLoad,
    PreGame,
    ScenarioSetup,
    GameInProgress,
    PostGame,
    Disconnect,
}

public enum Team
{
    Unknown,
    Radiant,
    Dire,

    /// <summary>Spectating / broadcasting (the GSI player block is keyed by team instead).</summary>
    Spectator,
}

/// <summary>
/// One parsed GSI payload. Deliberately contains NO player identity (no Steam ID, account ID or name):
/// those fields are never extracted (docs/FAIR_PLAY.md, rule 6).
/// </summary>
public sealed record GameState(
    DateTimeOffset ReceivedAt,
    ProviderInfo? Provider,
    MapState? Map,
    PlayerInfo? Player,
    HeroInfo? Hero,
    DraftInfo? Draft,
    IReadOnlyList<GsiEvent> Events);

public sealed record ProviderInfo(string? Name, int? AppId, int? Version, long? Timestamp);

public sealed record MapState(
    string? Name,
    string? MatchId,
    int? GameTime,
    int? ClockTime,
    bool? IsDaytime,
    bool? IsNightstalkerNight,
    int? RadiantScore,
    int? DireScore,
    GameRulesState GameState,
    string? RawGameState,
    bool? IsPaused,
    string? WinTeam,
    string? CustomGameName,
    string? RoshanState,
    int? RoshanStateEndSeconds);

/// <summary>The local player's side and activity only.</summary>
public sealed record PlayerInfo(Team Team, string? Activity);

/// <summary>The local player's hero (player mode only).</summary>
public sealed record HeroInfo(int? Id, string? Name);

/// <summary>Shape of the GSI draft block. In player mode Valve may send little or nothing; recordings tell.</summary>
public sealed record DraftInfo(int PropertyCount, string? ActiveTeam, IReadOnlyList<string> Keys);

public sealed record GsiEvent(string Type, int? GameTime, string? Team);

using Watchtower.Gsi.Config;
using Watchtower.Gsi.State;
using Watchtower.Gsi.Steam;

namespace Watchtower.Gsi;

public enum NoticeSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>Something the user may need to do. <see cref="Id"/> is stable so a notice is shown only once.</summary>
public sealed record GsiNotice(string Id, NoticeSeverity Severity, string Title, string Message);

/// <summary>
/// What Valve actually sent to this (player-mode) client so far. Answers the open questions from the plan:
/// does GSI expose the draft, your own hero during picks, and Roshan state/events?
/// </summary>
public sealed record GsiObservations(
    bool SawDraftBlock,
    bool SawDraftContentDuringHeroSelection,
    bool SawOwnHeroDuringHeroSelection,
    bool SawRoshanState,
    IReadOnlyList<string> EventTypes,
    IReadOnlyList<string> GameStates);

public sealed record GsiStatusSnapshot(
    string? DotaDirectory,
    string? ConfigPath,
    GsiConfigState ConfigState,
    bool AutoInstallConfig,
    string? ConfigError,
    string? ListenerEndpoint,
    string? ListenerError,
    GsiConnectionStatus Connection,
    Modes.OverlayMode Mode,
    TimeSpan? SinceLastPayload,
    long PayloadCount,
    GameState? State,
    DisplayModeInfo DisplayMode,
    bool IsRecording,
    string? RecordingFile,
    string RecordingsDirectory,
    GsiObservations Observations,
    IReadOnlyList<GsiNotice> Notices);

public static class GameRulesStateExtensions
{
    public static string ToDisplayName(this GameRulesState state) => state switch
    {
        GameRulesState.Init => "Initialising",
        GameRulesState.WaitForPlayersToLoad => "Waiting for players",
        GameRulesState.CustomGameSetup => "Custom game setup",
        GameRulesState.PlayerDraft => "Player draft",
        GameRulesState.HeroSelection => "Hero selection",
        GameRulesState.StrategyTime => "Strategy time",
        GameRulesState.TeamShowcase => "Team showcase",
        GameRulesState.WaitForMapToLoad => "Loading map",
        GameRulesState.PreGame => "Pre-game",
        GameRulesState.ScenarioSetup => "Scenario setup",
        GameRulesState.GameInProgress => "In game",
        GameRulesState.PostGame => "Post-game",
        GameRulesState.Disconnect => "Disconnected",
        _ => "Menus",
    };
}

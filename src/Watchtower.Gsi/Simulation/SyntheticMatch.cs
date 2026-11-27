using System.Text.Json.Nodes;

namespace Watchtower.Gsi.Simulation;

public sealed record SyntheticMatchOptions
{
    public string Team { get; init; } = "radiant";

    public string HeroName { get; init; } = "npc_dota_hero_axe";

    public int HeroId { get; init; } = 2;

    public int HeroSelectionSeconds { get; init; } = 30;

    public int StrategySeconds { get; init; } = 10;

    public int PreGameSeconds { get; init; } = 90;

    public int GameMinutes { get; init; } = 20;

    /// <summary>Game clock second at which a 10-second pause starts (null = no pause).</summary>
    public int? PauseAtClock { get; init; } = 180;

    /// <summary>Game clock second of a synthetic roshan_killed event (null = none).</summary>
    public int? RoshanKillAtClock { get; init; } = 12 * 60;
}

/// <summary>
/// Generates a plausible player-mode GSI session (one payload per second) for development and tests,
/// before real recordings exist. Payload shapes follow community GSI documentation and are marked
/// <c>"synthetic": true</c>. Contains no player identity.
/// </summary>
public static class SyntheticMatch
{
    public static IEnumerable<(TimeSpan At, JsonObject Payload)> Generate(SyntheticMatchOptions? options = null)
    {
        options ??= new SyntheticMatchOptions();
        var second = 0;
        var gameTime = 0;
        var heroPickedAt = options.HeroSelectionSeconds / 2;

        // Main menu: provider only.
        for (var i = 0; i < 3; i++)
        {
            yield return (TimeSpan.FromSeconds(second++), Payload(options, null, null, null));
        }

        for (var i = 0; i < options.HeroSelectionSeconds; i++)
        {
            var hero = i >= heroPickedAt ? options : null;
            yield return (TimeSpan.FromSeconds(second++), Payload(options, Map("DOTA_GAMERULES_STATE_HERO_SELECTION", 0, 0, false), hero, null));
        }

        for (var i = 0; i < options.StrategySeconds; i++)
        {
            yield return (TimeSpan.FromSeconds(second++), Payload(options, Map("DOTA_GAMERULES_STATE_STRATEGY_TIME", 0, 0, false), options, null));
        }

        for (var i = 0; i < 2; i++)
        {
            yield return (TimeSpan.FromSeconds(second++), Payload(options, Map("DOTA_GAMERULES_STATE_WAIT_FOR_MAP_TO_LOAD", 0, 0, false), options, null));
        }

        for (var clock = -options.PreGameSeconds; clock < 0; clock++)
        {
            yield return (TimeSpan.FromSeconds(second++), Payload(options, Map("DOTA_GAMERULES_STATE_PRE_GAME", gameTime++, clock, false), options, null));
        }

        for (var clock = 0; clock <= options.GameMinutes * 60; clock++)
        {
            if (options.PauseAtClock == clock)
            {
                for (var p = 0; p < 10; p++)
                {
                    yield return (TimeSpan.FromSeconds(second++), Payload(options, Map("DOTA_GAMERULES_STATE_GAME_IN_PROGRESS", gameTime, clock, true), options, null));
                }
            }

            JsonArray? events = null;
            if (options.RoshanKillAtClock == clock)
            {
                events = [new JsonObject { ["game_time"] = gameTime, ["event_type"] = "roshan_killed", ["team"] = options.Team, ["killer_player_id"] = 0 }];
            }

            yield return (TimeSpan.FromSeconds(second++), Payload(options, Map("DOTA_GAMERULES_STATE_GAME_IN_PROGRESS", gameTime++, clock, false), options, events));
        }

        for (var i = 0; i < 5; i++)
        {
            yield return (TimeSpan.FromSeconds(second++), Payload(options, Map("DOTA_GAMERULES_STATE_POST_GAME", gameTime, options.GameMinutes * 60, false), options, null));
        }
    }

    private static JsonObject Map(string state, int gameTime, int clock, bool paused) => new()
    {
        ["name"] = "start",
        ["matchid"] = "0",
        ["game_time"] = gameTime,
        ["clock_time"] = clock,
        ["daytime"] = clock < 0 || (clock / 300) % 2 == 0,
        ["nightstalker_night"] = false,
        ["radiant_score"] = 0,
        ["dire_score"] = 0,
        ["game_state"] = state,
        ["paused"] = paused,
        ["win_team"] = "none",
        ["customgamename"] = string.Empty,
        ["ward_purchase_cooldown"] = 0,
    };

    private static JsonObject Payload(SyntheticMatchOptions options, JsonObject? map, SyntheticMatchOptions? hero, JsonArray? events)
    {
        var payload = new JsonObject
        {
            ["synthetic"] = true,
            ["provider"] = new JsonObject { ["name"] = "Dota 2", ["appid"] = 570, ["version"] = 47, ["timestamp"] = 1_764_160_000 },
        };
        if (map is not null)
        {
            payload["map"] = map;
            payload["player"] = new JsonObject { ["team_name"] = options.Team, ["activity"] = "playing" };
            payload["draft"] = new JsonObject();
        }

        if (hero is not null)
        {
            payload["hero"] = new JsonObject { ["id"] = hero.HeroId, ["name"] = hero.HeroName };
        }

        if (events is not null)
        {
            payload["events"] = events;
        }

        return payload;
    }
}

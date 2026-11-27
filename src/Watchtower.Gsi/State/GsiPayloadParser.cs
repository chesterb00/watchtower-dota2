using System.Globalization;
using System.Text.Json;

namespace Watchtower.Gsi.State;

/// <summary>
/// Tolerant GSI JSON parser: unknown fields are ignored, numbers may arrive as strings, and missing blocks
/// stay null. Player identity fields (steamid, accountid, name) are never read.
/// </summary>
public static class GsiPayloadParser
{
    private static readonly Dictionary<string, GameRulesState> States = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DOTA_GAMERULES_STATE_INIT"] = GameRulesState.Init,
        ["DOTA_GAMERULES_STATE_WAIT_FOR_PLAYERS_TO_LOAD"] = GameRulesState.WaitForPlayersToLoad,
        ["DOTA_GAMERULES_STATE_CUSTOM_GAME_SETUP"] = GameRulesState.CustomGameSetup,
        ["DOTA_GAMERULES_STATE_PLAYER_DRAFT"] = GameRulesState.PlayerDraft,
        ["DOTA_GAMERULES_STATE_HERO_SELECTION"] = GameRulesState.HeroSelection,
        ["DOTA_GAMERULES_STATE_STRATEGY_TIME"] = GameRulesState.StrategyTime,
        ["DOTA_GAMERULES_STATE_TEAM_SHOWCASE"] = GameRulesState.TeamShowcase,
        ["DOTA_GAMERULES_STATE_WAIT_FOR_MAP_TO_LOAD"] = GameRulesState.WaitForMapToLoad,
        ["DOTA_GAMERULES_STATE_PRE_GAME"] = GameRulesState.PreGame,
        ["DOTA_GAMERULES_STATE_SCENARIO_SETUP"] = GameRulesState.ScenarioSetup,
        ["DOTA_GAMERULES_STATE_GAME_IN_PROGRESS"] = GameRulesState.GameInProgress,
        ["DOTA_GAMERULES_STATE_POST_GAME"] = GameRulesState.PostGame,
        ["DOTA_GAMERULES_STATE_DISCONNECT"] = GameRulesState.Disconnect,
    };

    public static GameRulesState ParseGameState(string? value) =>
        value is not null && States.TryGetValue(value, out var state) ? state : GameRulesState.Unknown;

    public static GameState Parse(JsonElement root, DateTimeOffset receivedAt)
    {
        return new GameState(
            receivedAt,
            ParseProvider(Obj(root, "provider")),
            ParseMap(Obj(root, "map")),
            ParsePlayer(Obj(root, "player")),
            ParseHero(Obj(root, "hero")),
            ParseDraft(Obj(root, "draft")),
            ParseEvents(root));
    }

    private static ProviderInfo? ParseProvider(JsonElement? provider) =>
        provider is not { } p ? null : new ProviderInfo(Str(p, "name"), Int(p, "appid"), Int(p, "version"), Long(p, "timestamp"));

    private static MapState? ParseMap(JsonElement? map)
    {
        if (map is not { } m)
        {
            return null;
        }

        var rawState = Str(m, "game_state");
        return new MapState(
            Str(m, "name"),
            Str(m, "matchid"),
            Int(m, "game_time"),
            Int(m, "clock_time"),
            Bool(m, "daytime"),
            Bool(m, "nightstalker_night"),
            Int(m, "radiant_score"),
            Int(m, "dire_score"),
            ParseGameState(rawState),
            rawState,
            Bool(m, "paused"),
            Str(m, "win_team"),
            Str(m, "customgamename"),
            Str(m, "roshan_state"),
            Int(m, "roshan_state_end_seconds"));
    }

    private static PlayerInfo? ParsePlayer(JsonElement? player)
    {
        if (player is not { } p)
        {
            return null;
        }

        if (p.TryGetProperty("team2", out _) || p.TryGetProperty("team3", out _))
        {
            return new PlayerInfo(Team.Spectator, null);
        }

        var team = Str(p, "team_name")?.ToLowerInvariant() switch
        {
            "radiant" => Team.Radiant,
            "dire" => Team.Dire,
            _ => Team.Unknown,
        };
        return new PlayerInfo(team, Str(p, "activity"));
    }

    private static HeroInfo? ParseHero(JsonElement? hero)
    {
        if (hero is not { } h || h.TryGetProperty("team2", out _) || h.TryGetProperty("team3", out _))
        {
            return null;
        }

        var id = Int(h, "id");
        var name = Str(h, "name");
        return id is null && name is null ? null : new HeroInfo(id, name);
    }

    private static DraftInfo? ParseDraft(JsonElement? draft)
    {
        if (draft is not { } d)
        {
            return null;
        }

        var keys = d.EnumerateObject().Select(p => p.Name).ToList();
        return new DraftInfo(keys.Count, Str(d, "activeteam"), keys);
    }

    private static List<GsiEvent> ParseEvents(JsonElement root)
    {
        var events = new List<GsiEvent>();
        if (root.TryGetProperty("events", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && Str(item, "event_type") is { } type)
                {
                    events.Add(new GsiEvent(type, Int(item, "game_time"), Str(item, "team")));
                }
            }
        }

        return events;
    }

    private static JsonElement? Obj(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    private static string? Str(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    private static long? Long(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
            JsonValueKind.Number when value.TryGetDouble(out var real) && double.IsFinite(real) => (long)Math.Floor(real),
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    private static int? Int(JsonElement parent, string name) =>
        Long(parent, name) is { } value && value is >= int.MinValue and <= int.MaxValue ? (int)value : null;

    private static bool? Bool(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when value.TryGetInt32(out var number) => number != 0,
            JsonValueKind.String => value.GetString() is "true" or "1" ? true : value.GetString() is "false" or "0" ? false : null,
            _ => null,
        };
    }
}

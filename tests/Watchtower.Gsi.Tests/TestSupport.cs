namespace Watchtower.Gsi.Tests;

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory() => Path = Directory.CreateTempSubdirectory("watchtower-gsi-tests-").FullName;

    public string Path { get; }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public string WriteFile(string relativePath, string content)
    {
        var full = Combine(relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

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

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public void Advance(TimeSpan by) => _now += by;
}

internal static class Ports
{
    /// <summary>An unused loopback port in the valid config range (ephemeral ports are all above 1024).</summary>
    public static int Free()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

internal static class Payloads
{
    public const string Token = "0123456789abcdef0123456789abcdef";

    /// <summary>A realistic player-mode payload including identity fields that must never survive.</summary>
    public const string PlayerInGame = """
        {
          "provider": { "name": "Dota 2", "appid": 570, "version": 47, "timestamp": 1764160000 },
          "map": { "name": "start", "matchid": "8123456789", "game_time": 731, "clock_time": 641, "daytime": false,
                   "nightstalker_night": false, "radiant_score": 7, "dire_score": 9,
                   "game_state": "DOTA_GAMERULES_STATE_GAME_IN_PROGRESS", "paused": false, "win_team": "none",
                   "customgamename": "", "ward_purchase_cooldown": 0 },
          "player": { "steamid": "76561198000000000", "accountid": "39734272", "name": "SomePlayer",
                      "activity": "playing", "team_name": "dire", "kills": 2 },
          "hero": { "id": 2, "name": "npc_dota_hero_axe", "level": 9, "alive": true },
          "draft": {},
          "events": [ { "game_time": 730, "event_type": "roshan_killed", "team": "dire", "killed_by_player_id": 7 } ],
          "previously": { "player": { "name": "OldName", "kills": 1 } },
          "auth": { "token": "0123456789abcdef0123456789abcdef" }
        }
        """;
}

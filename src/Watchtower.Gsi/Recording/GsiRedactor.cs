using System.Text.Json.Nodes;

namespace Watchtower.Gsi.Recording;

/// <summary>
/// Strips identity and secrets from a raw GSI payload before it is ever written to disk: the auth token,
/// any Steam/account IDs anywhere, and player names (any "name" inside a "player" subtree, which also covers
/// spectator mode and the "previously"/"added" diff blocks). Hero and map names are kept.
/// </summary>
public static class GsiRedactor
{
    private static readonly HashSet<string> AlwaysRemove = new(StringComparer.OrdinalIgnoreCase)
    {
        "auth",
        "token",
        "steamid",
        "steam_id",
        "steamid64",
        "accountid",
        "account_id",
        "persona",
        "personaname",
    };

    private static readonly HashSet<string> RemoveUnderPlayer = new(StringComparer.OrdinalIgnoreCase)
    {
        "name",
        "player_name",
    };

    public static void Redact(JsonNode? root) => Walk(root, underPlayer: false);

    private static void Walk(JsonNode? node, bool underPlayer)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(pair => pair.Key).ToList())
                {
                    if (AlwaysRemove.Contains(key) || (underPlayer && RemoveUnderPlayer.Contains(key)))
                    {
                        obj.Remove(key);
                    }
                    else
                    {
                        Walk(obj[key], underPlayer || string.Equals(key, "player", StringComparison.OrdinalIgnoreCase));
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    Walk(item, underPlayer);
                }

                break;
        }
    }
}

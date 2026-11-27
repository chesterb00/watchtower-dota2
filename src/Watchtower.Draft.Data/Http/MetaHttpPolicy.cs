using System.Text.Json;
using System.Text.RegularExpressions;

namespace Watchtower.Draft.Data.Http;

public static class MetaHosts
{
    public const string OpenDota = "api.opendota.com";
    public const string Stratz = "api.stratz.com";
    public const string SteamCdn = "cdn.cloudflare.steamstatic.com";
}

/// <summary>
/// The only network requests Watchtower may make (fair-play rule: aggregate hero statistics only, never
/// anything about players or matches). Every request passes through here before it is sent:
/// <list type="bullet">
///   <item>HTTPS on port 443 to one of three hosts.</item>
///   <item>OpenDota: GET of the hero constants, patch list, hero stats, hero matchups, lane roles and hero benchmarks.</item>
///   <item>STRATZ: POST of a GraphQL <em>query</em> whose fields are only <c>heroStats</c> / <c>constants</c>, with no player, match or account fields anywhere.</item>
///   <item>Valve CDN: GET of hero portraits.</item>
///   <item>The STRATZ token (Authorization header) is only ever sent to STRATZ.</item>
/// </list>
/// </summary>
public static partial class MetaHttpPolicy
{
    /// <summary>GraphQL root fields STRATZ queries may select.</summary>
    public static IReadOnlySet<string> AllowedStratzRootFields { get; } = new HashSet<string>(StringComparer.Ordinal) { "heroStats", "constants" };

    /// <summary>GraphQL fields that would reach player, match or account data; refused anywhere in a query.</summary>
    public static IReadOnlySet<string> ForbiddenStratzFields { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "player", "players", "playerId", "steamAccount", "steamAccountId", "steamAccountIds", "match", "matches",
        "matchId", "matchIds", "live", "guild", "team", "league", "page", "stratz", "user", "profile", "behavior",
        "playerStats", "leaderboard", "proSteamAccount", "playerHero", "imp",
    };

    public static bool IsAllowed(HttpRequestMessage request, string? body, out string reason)
    {
        reason = Check(request, body) ?? string.Empty;
        return reason.Length == 0;
    }

    private static string? Check(HttpRequestMessage request, string? body)
    {
        if (request.RequestUri is not { IsAbsoluteUri: true } uri)
        {
            return "the address is not absolute";
        }

        if (uri.Scheme != Uri.UriSchemeHttps || uri.Port != 443 || uri.UserInfo.Length > 0)
        {
            return $"only HTTPS on port 443 is allowed ({uri.Scheme}://{uri.Host}:{uri.Port})";
        }

        var host = uri.IdnHost.ToLowerInvariant();
        if (request.Headers.Authorization is not null && host != MetaHosts.Stratz)
        {
            return $"credentials may only be sent to {MetaHosts.Stratz}";
        }

        return host switch
        {
            MetaHosts.OpenDota => CheckOpenDota(request, uri),
            MetaHosts.Stratz => CheckStratz(request, uri, body),
            MetaHosts.SteamCdn => request.Method == HttpMethod.Get && uri.Query.Length == 0 && CdnPath().IsMatch(uri.AbsolutePath)
                ? null
                : $"only hero portraits may be fetched from {MetaHosts.SteamCdn}",
            _ => $"{host} is not an allowed host",
        };
    }

    private static string? CheckOpenDota(HttpRequestMessage request, Uri uri)
    {
        if (request.Method != HttpMethod.Get)
        {
            return "OpenDota requests must be GET";
        }

        var path = uri.AbsolutePath;
        if (OpenDotaPath().IsMatch(path) && uri.Query.Length == 0)
        {
            return null;
        }

        return path is "/api/scenarios/laneRoles" or "/api/benchmarks" && HeroIdQuery().IsMatch(uri.Query)
            ? null
            : $"OpenDota path {path}{uri.Query} is not on the allowlist (hero statistics only)";
    }

    private static string? CheckStratz(HttpRequestMessage request, Uri uri, string? body)
    {
        if (request.Method != HttpMethod.Post || uri.AbsolutePath != "/graphql" || uri.Query.Length > 0)
        {
            return "STRATZ requests must be POST /graphql";
        }

        if (string.IsNullOrEmpty(body))
        {
            return "STRATZ request has no query";
        }

        string? query;
        try
        {
            using var json = JsonDocument.Parse(body);
            query = json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String
                ? q.GetString()
                : null;
        }
        catch (JsonException)
        {
            return "STRATZ request body is not JSON";
        }

        return query is null ? "STRATZ request has no query" : CheckGraphQl(query);
    }

    /// <summary>Checks a GraphQL document: one query operation, allowed root fields, no forbidden fields anywhere.</summary>
    public static string? CheckGraphQl(string query)
    {
        var tokens = Tokenize(query);
        if (tokens is null)
        {
            return "the GraphQL query could not be read";
        }

        if (tokens.Any(t => t.Text is "mutation" or "subscription" or "fragment" && t.Depth == 0))
        {
            return "only GraphQL queries are allowed";
        }

        var forbidden = tokens.FirstOrDefault(t => t.IsName && ForbiddenStratzFields.Contains(t.Text));
        if (forbidden.Text is not null)
        {
            return $"the GraphQL field '{forbidden.Text}' is not allowed (no player or match data)";
        }

        // Root fields: names at selection depth 1 outside arguments, skipping aliases ("a: field").
        var roots = new List<string>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (!t.IsName || t.Depth != 1 || t.InArguments)
            {
                continue;
            }

            if (i + 1 < tokens.Count && tokens[i + 1].Text == ":")
            {
                continue; // alias
            }

            if (t.Text.StartsWith("__", StringComparison.Ordinal))
            {
                return "GraphQL introspection is not needed";
            }

            roots.Add(t.Text);
        }

        if (roots.Count == 0)
        {
            return "the GraphQL query selects nothing";
        }

        var notAllowed = roots.FirstOrDefault(r => !AllowedStratzRootFields.Contains(r));
        return notAllowed is null ? null : $"the GraphQL root field '{notAllowed}' is not allowed";
    }

    private readonly record struct Token(string Text, int Depth, bool InArguments, bool IsName);

    private static List<Token>? Tokenize(string query)
    {
        var tokens = new List<Token>();
        var depth = 0;
        var parens = 0;
        var i = 0;
        while (i < query.Length)
        {
            var c = query[i];
            if (char.IsWhiteSpace(c) || c == ',')
            {
                i++;
            }
            else if (c == '#')
            {
                while (i < query.Length && query[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '"')
            {
                i++;
                while (i < query.Length && query[i] != '"')
                {
                    i += query[i] == '\\' ? 2 : 1;
                }

                if (i >= query.Length)
                {
                    return null;
                }

                i++;
                tokens.Add(new Token("\"\"", depth, parens > 0, IsName: false));
            }
            else if (c == '{')
            {
                depth++;
                i++;
            }
            else if (c == '}')
            {
                if (--depth < 0)
                {
                    return null;
                }

                i++;
            }
            else if (c == '(')
            {
                parens++;
                i++;
            }
            else if (c == ')')
            {
                if (--parens < 0)
                {
                    return null;
                }

                i++;
            }
            else if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < query.Length && (char.IsLetterOrDigit(query[i]) || query[i] == '_'))
                {
                    i++;
                }

                var name = query[start..i];
                // Variables ($x) and enum/argument values are names too, but argument names and values are
                // still checked against the forbidden list, so "heroStats(matchId: 1)" is refused as well.
                tokens.Add(new Token(name, depth, parens > 0, IsName: true));
            }
            else
            {
                tokens.Add(new Token(c.ToString(), depth, parens > 0, IsName: false));
                i++;
            }
        }

        return depth == 0 && parens == 0 ? tokens : null;
    }

    [GeneratedRegex(@"^/api/(constants/(heroes|patch)|heroStats|heroes/\d{1,3}/matchups)$", RegexOptions.CultureInvariant)]
    private static partial Regex OpenDotaPath();

    [GeneratedRegex(@"^\?hero_id=\d{1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex HeroIdQuery();

    [GeneratedRegex(@"^/apps/dota2/images/dota_react/heroes/[a-z0-9_]{1,64}\.png$", RegexOptions.CultureInvariant)]
    private static partial Regex CdnPath();
}

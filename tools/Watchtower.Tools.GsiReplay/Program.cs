using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Watchtower.Core.Configuration;
using Watchtower.Gsi.Recording;
using Watchtower.Gsi.Simulation;

// GsiReplay: feeds GSI payloads to a running Watchtower on 127.0.0.1, exactly like Dota 2 would.
//
//   GsiReplay synthetic [--speed 10] [--minutes 20] [--team radiant|dire] [--draft-seconds 30]
//   GsiReplay replay <recording.jsonl> [--speed 1]
//   common: [--port 47570] [--token <hex>]   (defaults come from Watchtower's settings.json)

if (args.Length == 0 || args[0] is "-h" or "--help" or "/?")
{
    PrintUsage();
    return 0;
}

var mode = args[0];
var options = ParseOptions(args.Skip(1).ToArray());
var settings = new SettingsStore(AppPaths.Resolve().SettingsFile).Load();
var port = options.TryGetValue("port", out var portText) ? int.Parse(portText, CultureInfo.InvariantCulture) : settings.Gsi.Port;
var token = options.GetValueOrDefault("token") ?? settings.Gsi.AuthToken;
var speed = options.TryGetValue("speed", out var speedText) ? double.Parse(speedText, CultureInfo.InvariantCulture) : mode == "synthetic" ? 10 : 1;

if (token is null)
{
    Console.Error.WriteLine("No auth token: start Watchtower once (it creates one) or pass --token.");
    return 2;
}

IEnumerable<(TimeSpan At, JsonObject Payload)> payloads;
switch (mode)
{
    case "synthetic":
        payloads = SyntheticMatch.Generate(new SyntheticMatchOptions
        {
            GameMinutes = options.TryGetValue("minutes", out var minutes) ? int.Parse(minutes, CultureInfo.InvariantCulture) : 20,
            Team = options.GetValueOrDefault("team") ?? "radiant",
            HeroSelectionSeconds = options.TryGetValue("draft-seconds", out var draft) ? int.Parse(draft, CultureInfo.InvariantCulture) : 30,
        });
        break;
    case "replay" when options.TryGetValue("", out var file):
        payloads = GsiSessionRecorder.Read(file);
        break;
    default:
        PrintUsage();
        return 2;
}

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(5) };
var clock = Stopwatch.StartNew();
var sent = 0;
var lastState = string.Empty;
Console.WriteLine($"Replaying to 127.0.0.1:{port} at {speed}x. Ctrl+C to stop.");
try
{
    foreach (var (at, payload) in payloads)
    {
        var due = TimeSpan.FromTicks((long)(at.Ticks / speed));
        var wait = due - clock.Elapsed;
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, cancel.Token);
        }

        payload["auth"] = new JsonObject { ["token"] = token };
        using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(string.Empty, content, cancel.Token);
        sent++;
        if (!response.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"Watchtower answered {(int)response.StatusCode} {response.ReasonPhrase}; stopping.");
            return 1;
        }

        var state = payload["map"]?["game_state"]?.GetValue<string>() ?? "(menus)";
        var clockTime = payload["map"]?["clock_time"]?.GetValue<int>();
        if (state != lastState || sent % 60 == 0)
        {
            Console.WriteLine($"{sent,6} sent · {state.Replace("DOTA_GAMERULES_STATE_", string.Empty, StringComparison.Ordinal),-20} clock {clockTime}");
            lastState = state;
        }
    }
}
catch (OperationCanceledException)
{
    Console.WriteLine("Stopped.");
}
catch (HttpRequestException ex)
{
    Console.Error.WriteLine($"Could not reach Watchtower on 127.0.0.1:{port}: {ex.Message}");
    return 1;
}

Console.WriteLine($"Done: {sent} payloads.");
return 0;

static Dictionary<string, string> ParseOptions(string[] args)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length)
        {
            result[args[i][2..]] = args[++i];
        }
        else
        {
            result[string.Empty] = args[i];
        }
    }

    return result;
}

static void PrintUsage() => Console.WriteLine("""
    GsiReplay: send GSI payloads to a running Watchtower (127.0.0.1 only).

      GsiReplay synthetic [--speed 10] [--minutes 20] [--team radiant|dire] [--draft-seconds 30]
      GsiReplay replay <recording.jsonl> [--speed 1]

      --port <n>     listener port (default: settings.json)
      --token <hex>  auth token    (default: settings.json)
    """);

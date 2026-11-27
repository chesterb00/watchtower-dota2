using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Watchtower.Gsi.Http;
using Watchtower.Gsi.Simulation;
using Watchtower.Gsi.State;

namespace Watchtower.Gsi.Tests;

public sealed class GsiHttpListenerTests : IAsyncLifetime
{
    private readonly GameStateStore _store = new();
    private GsiHttpListener _listener = null!;
    private HttpClient _http = null!;

    public ValueTask InitializeAsync()
    {
        _listener = new GsiHttpListener(0, new GsiPayloadProcessor(Payloads.Token, _store));
        _listener.Start();
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_listener.LocalEndpoint!.Port}/") };
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _listener.DisposeAsync();
    }

    [Fact]
    public void Binds_to_loopback_only()
    {
        Assert.Equal(IPAddress.Loopback, _listener.LocalEndpoint!.Address);
    }

    [Fact]
    public async Task Valid_payload_is_accepted_and_stored()
    {
        using var response = await PostAsync(Payloads.PlayerInGame);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(GsiConnectionStatus.Connected, _store.Status);
        Assert.Equal(Team.Dire, _store.Current!.Player!.Team);
    }

    [Fact]
    public async Task Wrong_token_is_401_and_nothing_is_stored()
    {
        using var response = await PostAsync(Payloads.PlayerInGame.Replace(Payloads.Token, "ffffffffffffffffffffffffffffffff", StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(_store.Current);
    }

    [Fact]
    public async Task Non_post_is_405_and_garbage_is_400()
    {
        using var get = await _http.GetAsync(string.Empty, TestContext.Current.CancellationToken);
        using var garbage = await PostAsync("not json");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, garbage.StatusCode);
    }

    [Fact]
    public async Task Oversized_body_is_rejected_with_413_before_it_is_read()
    {
        // The listener answers from the headers alone and closes, so the body is never buffered.
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _listener.LocalEndpoint!.Port, TestContext.Current.CancellationToken);
        var stream = client.GetStream();
        var head = $"POST / HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Length: {HttpRequestReader.MaxBodyBytes + 1}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), TestContext.Current.CancellationToken);

        Assert.StartsWith("HTTP/1.1 413", await ReadResponseAsync(stream), StringComparison.Ordinal);
        Assert.Null(_store.Current);
    }

    [Fact]
    public async Task Oversized_headers_are_rejected_with_431()
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _listener.LocalEndpoint!.Port, TestContext.Current.CancellationToken);
        var stream = client.GetStream();
        var head = "POST / HTTP/1.1\r\nX-Junk: " + new string('a', HttpRequestReader.MaxHeaderBytes + 10) + "\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), TestContext.Current.CancellationToken);

        Assert.StartsWith("HTTP/1.1 431", await ReadResponseAsync(stream), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Keep_alive_serves_several_requests_on_one_connection_and_chunked_bodies_work()
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _listener.LocalEndpoint!.Port, TestContext.Current.CancellationToken);
        var stream = client.GetStream();
        var body = Encoding.UTF8.GetBytes(Payloads.PlayerInGame);

        var first = Encoding.ASCII.GetBytes($"POST / HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n");
        await stream.WriteAsync(first.Concat(body).ToArray(), TestContext.Current.CancellationToken);
        Assert.StartsWith("HTTP/1.1 200", await ReadResponseAsync(stream), StringComparison.Ordinal);

        var chunked = new StringBuilder("POST / HTTP/1.1\r\nHost: 127.0.0.1\r\nTransfer-Encoding: chunked\r\n\r\n");
        foreach (var piece in Payloads.PlayerInGame.Chunk(100))
        {
            var text = new string(piece);
            chunked.Append($"{Encoding.UTF8.GetByteCount(text):x}\r\n{text}\r\n");
        }

        chunked.Append("0\r\n\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(chunked.ToString()), TestContext.Current.CancellationToken);
        Assert.StartsWith("HTTP/1.1 200", await ReadResponseAsync(stream), StringComparison.Ordinal);
        Assert.Equal(2, _store.PayloadCount);
    }

    [Fact]
    public async Task Synthetic_match_flows_through_end_to_end()
    {
        var phases = new List<GameRulesState>();
        _store.StateUpdated += (_, e) =>
        {
            var phase = e.Current.Map?.GameState ?? GameRulesState.Unknown;
            if (phases.Count == 0 || phases[^1] != phase)
            {
                phases.Add(phase);
            }
        };

        foreach (var (_, payload) in SyntheticMatch.Generate(new SyntheticMatchOptions { GameMinutes = 1, PreGameSeconds = 5 }))
        {
            payload["auth"] = new JsonObject { ["token"] = Payloads.Token };
            using var response = await PostAsync(payload.ToJsonString());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(
            new[]
            {
                GameRulesState.Unknown, GameRulesState.HeroSelection, GameRulesState.StrategyTime, GameRulesState.WaitForMapToLoad,
                GameRulesState.PreGame, GameRulesState.GameInProgress, GameRulesState.PostGame,
            },
            phases);
        Assert.Equal(60, _store.Current!.Map!.ClockTime);
    }

    private async Task<HttpResponseMessage> PostAsync(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        return await _http.PostAsync(string.Empty, content, TestContext.Current.CancellationToken);
    }

    private static async Task<string> ReadResponseAsync(NetworkStream stream)
    {
        var buffer = new byte[1024];
        var total = 0;
        while (!Encoding.ASCII.GetString(buffer, 0, total).Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), TestContext.Current.CancellationToken);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return Encoding.ASCII.GetString(buffer, 0, total);
    }
}

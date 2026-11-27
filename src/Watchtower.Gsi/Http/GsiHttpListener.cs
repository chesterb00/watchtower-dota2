using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Watchtower.Gsi.Http;

public enum GsiProcessResult
{
    Accepted,
    Unauthorized,
    Malformed,
}

/// <summary>Receives the raw body of each GSI POST.</summary>
public interface IGsiPayloadSink
{
    GsiProcessResult Process(ReadOnlyMemory<byte> body);
}

/// <summary>
/// Tiny HTTP server for Dota's GSI POSTs. Binds to 127.0.0.1 only (never reachable from the network),
/// claims the port exclusively, needs no admin rights or URL ACLs, and caps connections, header and body sizes.
/// </summary>
public sealed class GsiHttpListener : IAsyncDisposable
{
    private const int MaxConnections = 8;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);

    private readonly int _port;
    private readonly IGsiPayloadSink _sink;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _slots = new(MaxConnections, MaxConnections);
    private TcpListener? _listener;
    private Task? _acceptLoop;
    private long _rejectedRequests;

    public GsiHttpListener(int port, IGsiPayloadSink sink, ILogger? logger = null)
    {
        _port = port;
        _sink = sink;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>The bound endpoint once started (useful with port 0 in tests).</summary>
    public IPEndPoint? LocalEndpoint { get; private set; }

    /// <summary>Binds and starts accepting. Throws <see cref="SocketException"/> if the port is taken.</summary>
    public void Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, _port) { ExclusiveAddressUse = true };
        listener.Start(backlog: 16);
        _listener = listener;
        LocalEndpoint = (IPEndPoint)listener.LocalEndpoint;
        _acceptLoop = AcceptLoopAsync(_shutdown.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _shutdown.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                _logger.LogWarning(ex, "GSI listener accept failed");
                continue;
            }

            if (!_slots.Wait(0, CancellationToken.None))
            {
                client.Dispose();
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var reader = new HttpRequestReader(stream);
                while (!cancellationToken.IsCancellationRequested)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    idle.CancelAfter(IdleTimeout);

                    HttpRequestData? request;
                    try
                    {
                        request = await reader.ReadAsync(idle.Token).ConfigureAwait(false);
                    }
                    catch (HttpProtocolException ex)
                    {
                        CountRejection(ex.StatusCode, ex.Message);
                        await WriteResponseAsync(stream, ex.StatusCode, keepAlive: false, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    if (request is null)
                    {
                        return;
                    }

                    var status = Handle(request);
                    var keepAlive = status == 200 && request.KeepAlive;
                    await WriteResponseAsync(stream, status, keepAlive, cancellationToken).ConfigureAwait(false);
                    if (!keepAlive)
                    {
                        return;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // Client went away, idle timeout, or shutdown.
        }
        finally
        {
            _slots.Release();
        }
    }

    private int Handle(HttpRequestData request)
    {
        if (!string.Equals(request.Method, "POST", StringComparison.Ordinal))
        {
            CountRejection(405, request.Method);
            return 405;
        }

        var status = _sink.Process(request.Body) switch
        {
            GsiProcessResult.Accepted => 200,
            GsiProcessResult.Unauthorized => 401,
            _ => 400,
        };
        if (status != 200)
        {
            CountRejection(status, status == 401 ? "missing or wrong auth token" : "malformed payload");
        }

        return status;
    }

    private void CountRejection(int status, string reason)
    {
        var count = Interlocked.Increment(ref _rejectedRequests);
        if (count == 1 || count % 100 == 0)
        {
            _logger.LogWarning("GSI listener rejected a request with {Status} ({Reason}); {Count} rejected so far", status, reason, count);
        }
    }

    private static async Task WriteResponseAsync(Stream stream, int status, bool keepAlive, CancellationToken cancellationToken)
    {
        var reason = status switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            405 => "Method Not Allowed",
            413 => "Content Too Large",
            431 => "Request Header Fields Too Large",
            _ => "Error",
        };
        var response = $"HTTP/1.1 {status} {reason}\r\nContent-Length: 0\r\nConnection: {(keepAlive ? "keep-alive" : "close")}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

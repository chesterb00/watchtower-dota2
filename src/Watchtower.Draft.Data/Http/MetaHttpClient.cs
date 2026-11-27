using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Watchtower.Draft.Data.Http;

/// <summary>
/// The single HTTP client Watchtower uses. Every request goes through <see cref="FairPlayHttpHandler"/>
/// (network gate + allowlist), is paced per host (request starts are at least the host's interval apart,
/// even when callers overlap requests to hide server latency), and is retried on rate limits, server
/// errors and timeouts. Redirects and cookies are disabled so a response can never lead elsewhere.
/// </summary>
public sealed class MetaHttpClient : IDisposable
{
    private readonly HttpClient _client;
    private readonly MetaHttpOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly Lock _slots = new();
    private readonly Dictionary<string, DateTimeOffset> _nextSlot = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _holdUntil = new(StringComparer.OrdinalIgnoreCase);
    private int _requestCount;
    private int _openDotaRemainingToday = -1;

    public MetaHttpClient(
        Func<bool> canUseNetwork,
        MetaHttpOptions? options = null,
        HttpMessageHandler? transport = null,
        TimeProvider? time = null,
        ILogger? logger = null)
    {
        _options = options ?? new MetaHttpOptions();
        _time = time ?? TimeProvider.System;
        _log = logger ?? NullLogger.Instance;
        var handler = new FairPlayHttpHandler(canUseNetwork) { InnerHandler = transport ?? CreateTransport() };
        _client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = _options.RequestTimeout,
            MaxResponseContentBufferSize = _options.MaxResponseBytes,
        };
    }

    /// <summary>OpenDota's remaining daily allowance, from its last response.</summary>
    public int? OpenDotaRemainingToday => Volatile.Read(ref _openDotaRemainingToday) is var left and >= 0 ? left : null;

    public int RequestCount => Volatile.Read(ref _requestCount);

    public Task<string> GetStringAsync(Uri uri, CancellationToken cancellationToken) =>
        SendAsync(() => NewRequest(HttpMethod.Get, uri), static (content, ct) => content.ReadAsStringAsync(ct), cancellationToken);

    public Task<byte[]> GetBytesAsync(Uri uri, CancellationToken cancellationToken) =>
        SendAsync(() => NewRequest(HttpMethod.Get, uri), static (content, ct) => content.ReadAsByteArrayAsync(ct), cancellationToken);

    /// <summary>Posts a GraphQL query with a bearer token and returns the raw JSON response.</summary>
    public Task<string> PostGraphQlAsync(Uri uri, string query, string bearerToken, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new GraphQlRequest(query), GraphQlJsonContext.Default.GraphQlRequest);
        return SendAsync(
            () =>
            {
                var request = NewRequest(HttpMethod.Post, uri);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                return request;
            },
            static (content, ct) => content.ReadAsStringAsync(ct),
            cancellationToken);
    }

    public void Dispose()
    {
        _client.Dispose();
    }

    internal static SocketsHttpHandler CreateTransport() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
    };

    private static HttpRequestMessage NewRequest(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private async Task<T> SendAsync<T>(Func<HttpRequestMessage> create, Func<HttpContent, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = create();
            var uri = request.RequestUri!;
            var host = uri.IdnHost;
            // After waiting out a rate-limit hold, take a fresh slot so held requests restart spaced out.
            do
            {
                await PaceAsync(host, cancellationToken).ConfigureAwait(false);
            }
            while (await WaitOutHoldAsync(host, cancellationToken).ConfigureAwait(false));

            var watch = Stopwatch.StartNew();
            HttpResponseMessage response;
            try
            {
                Interlocked.Increment(ref _requestCount);
                response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (attempt < _options.MaxAttempts)
            {
                _log.LogInformation("{Host}{Path}: {Error}; retrying", host, uri.AbsolutePath, ex.Message);
                await DelayAsync(RetryDelay(attempt, null), cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (HttpRequestException ex)
            {
                throw new MetaHttpException($"Could not reach {host}: {ex.Message}", ex.StatusCode, ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                if (attempt < _options.MaxAttempts)
                {
                    _log.LogInformation("{Host}{Path} timed out; retrying", host, uri.AbsolutePath);
                    continue;
                }

                throw new MetaHttpException($"{host} did not answer in time.", null, ex);
            }

            using (response)
            {
                RecordRateLimits(host, response);
                if (response.StatusCode == HttpStatusCode.TooManyRequests && IsOpenDota(host))
                {
                    HoldForAMinute(host, "refused a request (rate limit)");
                }

                _log.LogDebug("{Method} {Host}{Path}{Query} -> {Status} in {Ms} ms", request.Method, host, uri.AbsolutePath, uri.Query, (int)response.StatusCode, watch.ElapsedMilliseconds);
                if (response.IsSuccessStatusCode)
                {
                    return await read(response.Content, cancellationToken).ConfigureAwait(false);
                }

                if (IsTransient(response.StatusCode) && attempt < _options.MaxAttempts)
                {
                    var delay = RetryDelay(attempt, response.Headers.RetryAfter);
                    _log.LogInformation("{Host}{Path} answered {Status}; retrying in {Delay:0.#} s", host, uri.AbsolutePath, (int)response.StatusCode, delay.TotalSeconds);
                    await DelayAsync(delay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                throw new MetaHttpException(await DescribeFailureAsync(host, response, cancellationToken).ConfigureAwait(false), response.StatusCode);
            }
        }
    }

    /// <summary>Reserves the next start time for <paramref name="host"/> and waits for it.</summary>
    private Task PaceAsync(string host, CancellationToken cancellationToken)
    {
        TimeSpan wait;
        lock (_slots)
        {
            var now = _time.GetUtcNow();
            var start = _nextSlot.TryGetValue(host, out var next) && next > now ? next : now;
            _nextSlot[host] = start + _options.IntervalFor(host);
            wait = start - now;
        }

        return DelayAsync(wait, cancellationToken);
    }

    /// <summary>A slot booked before a rate-limit hold began waits for the hold to end; returns true if it waited.</summary>
    private async Task<bool> WaitOutHoldAsync(string host, CancellationToken cancellationToken)
    {
        var waited = false;
        while (true)
        {
            TimeSpan wait;
            lock (_slots)
            {
                wait = _holdUntil.TryGetValue(host, out var until) ? until - _time.GetUtcNow() : TimeSpan.Zero;
            }

            if (wait <= TimeSpan.Zero)
            {
                return waited;
            }

            await DelayAsync(wait, cancellationToken).ConfigureAwait(false);
            waited = true;
        }
    }

    private Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(delay, _time, cancellationToken);

    private TimeSpan RetryDelay(int attempt, RetryConditionHeaderValue? retryAfter)
    {
        var server = retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - _time.GetUtcNow() : null);
        var delay = server ?? _options.RetryBaseDelay * Math.Pow(2, attempt - 1);
        return delay > _options.MaxRetryDelay ? _options.MaxRetryDelay : delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    private void RecordRateLimits(string host, HttpResponseMessage response)
    {
        if (!IsOpenDota(host))
        {
            return;
        }

        if (Header(response, "X-Rate-Limit-Remaining-Day") is { } day)
        {
            Volatile.Write(ref _openDotaRemainingToday, Math.Max(0, day));
        }

        // Other programs on this PC (or this network) may share the allowance: stop before running out.
        if (Header(response, "X-Rate-Limit-Remaining-Minute") is { } minute && minute <= _options.OpenDotaMinuteReserve)
        {
            HoldForAMinute(host, $"has {minute} requests left this minute");
        }
    }

    /// <summary>When the next request to <paramref name="host"/> may start (for tests).</summary>
    internal DateTimeOffset? NextStart(string host)
    {
        lock (_slots)
        {
            return _nextSlot.TryGetValue(host, out var next) ? next : null;
        }
    }

    private static bool IsOpenDota(string host) => string.Equals(host, MetaHosts.OpenDota, StringComparison.OrdinalIgnoreCase);

    /// <summary>Makes every later request to <paramref name="host"/> wait a full minute (a fresh rate-limit window).</summary>
    private void HoldForAMinute(string host, string why)
    {
        if (_options.OpenDotaMinuteMargin is not { } margin)
        {
            return;
        }

        var now = _time.GetUtcNow();
        var resume = now + TimeSpan.FromMinutes(1) + margin;
        lock (_slots)
        {
            if (_holdUntil.TryGetValue(host, out var held) && held >= resume - TimeSpan.FromSeconds(5))
            {
                return; // already holding (a request that was in flight reported it too)
            }

            _holdUntil[host] = resume;
            if (!_nextSlot.TryGetValue(host, out var next) || next < resume)
            {
                _nextSlot[host] = resume;
            }
        }

        _log.LogInformation("{Host} {Why}; pausing {Seconds:0} s", host, why, (resume - now).TotalSeconds);
    }

    private static int? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values)
        && int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout or HttpStatusCode.InternalServerError
            or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    private static async Task<string> DescribeFailureAsync(string host, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        if (status is >= 300 and < 400)
        {
            return $"{host} answered with a redirect ({status}), which Watchtower does not follow.";
        }

        string detail;
        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            detail = text.Length == 0 ? string.Empty : ": " + OneLine(text, 200);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            detail = string.Empty;
        }

        return $"{host} answered {status} {response.ReasonPhrase}{detail}";
    }

    private static string OneLine(string text, int max)
    {
        var flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= max ? flat : flat[..max] + "...";
    }
}

internal sealed record GraphQlRequest(string Query);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(GraphQlRequest))]
internal sealed partial class GraphQlJsonContext : System.Text.Json.Serialization.JsonSerializerContext;

using System.Net.Http;
using Microsoft.Extensions.Logging;
using Watchtower.Core.Configuration;
using Watchtower.Draft.Data;
using Watchtower.Draft.Data.Http;
using Watchtower.Draft.Data.Sources;
using Watchtower.Draft.Data.Storage;
using Watchtower.Draft.Data.Sync;

namespace Watchtower.App.Draft;

/// <summary>
/// Owns the meta cache and the update ("Update patch &amp; meta data" in the tray and Settings). Updates
/// run in the background, only outside matches (the network gate is checked before every request), and
/// report progress through <see cref="Changed"/> (raised on a background thread).
/// </summary>
internal sealed class MetaDataController : IDisposable
{
    private readonly AppSettings _settings;
    private readonly StratzTokenStore _tokens;
    private readonly MetaHttpClient _http;
    private readonly MetaSyncService _sync;
    private readonly ILogger _log;
    private readonly Lock _gate = new();
    private CancellationTokenSource? _cts;
    private Task<MetaSyncResult>? _running;
    private bool _syncing;

    public MetaDataController(
        string metaDirectory,
        AppSettings settings,
        StratzTokenStore tokens,
        Func<bool> canUseNetwork,
        ILoggerFactory loggers,
        HttpMessageHandler? transport = null,
        MetaHttpOptions? httpOptions = null,
        int minimumHeroes = MetaStore.DefaultMinimumHeroes)
    {
        _settings = settings;
        _tokens = tokens;
        CanUseNetwork = canUseNetwork;
        _log = loggers.CreateLogger("Watchtower.MetaData");
        Store = new MetaStore(metaDirectory, loggers.CreateLogger<MetaStore>(), minimumHeroes);
        _http = new MetaHttpClient(canUseNetwork, httpOptions, transport, logger: loggers.CreateLogger<MetaHttpClient>());
        _sync = new MetaSyncService(Store, _http, loggers);
    }

    /// <summary>Raised on any thread when progress or the running state changes.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised on a background thread when an update ends.</summary>
    public event EventHandler<MetaSyncResult>? Finished;

    public MetaStore Store { get; }

    public Func<bool> CanUseNetwork { get; }

    public bool IsSyncing
    {
        get
        {
            lock (_gate)
            {
                return _syncing;
            }
        }
    }

    public MetaSyncProgress? Progress { get; private set; }

    public MetaSyncResult? LastResult { get; private set; }

    public Bracket SelectedBracket => Brackets.ParseOrDefault(_settings.Draft.Bracket);

    public bool HasToken => _tokens.HasToken;

    public StratzTokenStore Tokens => _tokens;

    /// <summary>Starts an update, or returns the one already running.</summary>
    public Task<MetaSyncResult> StartSync()
    {
        Task<MetaSyncResult> started;
        lock (_gate)
        {
            if (_syncing && _running is { } running)
            {
                return running;
            }

            _syncing = true;

            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var token = _tokens.Load();
            if (_tokens.HasToken && token is null)
            {
                _log.LogWarning("The saved STRATZ token cannot be decrypted (another Windows user or PC?); using OpenDota");
            }

            var request = new MetaSyncRequest { StratzToken = token };
            var ct = _cts.Token;
            Progress = new MetaSyncProgress("Starting...", 0);
            started = Task.Run(() => RunAsync(request, ct));
            _running = started;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return started;
    }

    public void Cancel()
    {
        lock (_gate)
        {
            _cts?.Cancel();
        }
    }

    /// <summary>Checks a token with one tiny STRATZ query. Returns a message for the user.</summary>
    public async Task<(bool Ok, string Message)> TestTokenAsync(string token, CancellationToken cancellationToken)
    {
        try
        {
            var version = await new StratzSource(_http, token).TestTokenAsync(cancellationToken).ConfigureAwait(false);
            return (true, $"The token works (STRATZ knows patch {version}).");
        }
        catch (NetworkBlockedException ex)
        {
            return (false, ex.Message);
        }
        catch (Exception ex) when (ex is StratzException or MetaHttpException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (false, ex.Message);
        }
    }

    /// <summary>Loads the selected bracket's dataset (to check it and time it).</summary>
    public MetaLoadResult LoadSelected() => Store.Load(SelectedBracket);

    public void Dispose()
    {
        Task? running;
        lock (_gate)
        {
            _cts?.Cancel();
            running = _running;
        }

        try
        {
            running?.Wait(TimeSpan.FromSeconds(3));
        }
        catch (AggregateException)
        {
        }

        _cts?.Dispose();
        _http.Dispose();
    }

    private async Task<MetaSyncResult> RunAsync(MetaSyncRequest request, CancellationToken cancellationToken)
    {
        var progress = new RelayProgress(p =>
        {
            Progress = p;
            Changed?.Invoke(this, EventArgs.Empty);
        });

        MetaSyncResult result;
        try
        {
            result = await _sync.SyncAsync(request, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.LogError(ex, "Meta update crashed");
            result = new MetaSyncResult { Outcome = MetaSyncOutcome.Failed, Error = "An unexpected error occurred (see the log)." };
        }

        LastResult = result;
        Progress = null;
        lock (_gate)
        {
            _syncing = false;
        }

        Finished?.Invoke(this, result);
        Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }

    private sealed class RelayProgress(Action<MetaSyncProgress> report) : IProgress<MetaSyncProgress>
    {
        public void Report(MetaSyncProgress value) => report(value);
    }
}

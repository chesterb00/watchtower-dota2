using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Watchtower.Core.Logging;
using Watchtower.Gsi.Config;
using Watchtower.Gsi.Http;
using Watchtower.Gsi.Modes;
using Watchtower.Gsi.Recording;
using Watchtower.Gsi.State;
using Watchtower.Gsi.Steam;

namespace Watchtower.Gsi;

public sealed record GsiServiceOptions(int Port, string AuthToken, string? DotaPathOverride, string RecordingsDirectory)
{
    public bool AutoInstallConfig { get; init; } = true;

    /// <summary>How long the Dota window may be open without any GSI data before we suggest the launch option.</summary>
    public TimeSpan LaunchOptionGrace { get; init; } = TimeSpan.FromSeconds(20);
}

/// <summary>
/// Owns everything GSI: finds Dota, installs the config, runs the loopback listener, tracks connection
/// health, records (when asked) and turns problems into user-facing notices.
/// </summary>
public sealed class GsiService : IAsyncDisposable
{
    private readonly GsiServiceOptions _options;
    private readonly SteamLocator _locator;
    private readonly Func<bool>? _isDotaWindowOpen;
    private readonly ILogger _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly TimeProvider _time;
    private readonly GsiSessionRecorder _recorder;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _eventTypes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _gameStates = [];

    private GsiHttpListener? _listener;
    private ITimer? _timer;
    private DotaInstallation? _installation;
    private GsiConfigInstaller? _installer;
    private GsiConfigState _configState = GsiConfigState.Missing;
    private bool _autoInstall;
    private string? _configError;
    private bool _restartRequired;
    private string? _listenerError;
    private DisplayModeInfo _displayMode = new(DotaDisplayMode.Unknown, "Dota 2 not found");
    private bool _dotaWindowOpen;
    private DateTimeOffset? _dotaWindowSince;
    private int _ticks;
    private IReadOnlyList<GsiNotice> _notices = [];
    private GameRulesState _lastGameState = GameRulesState.Unknown;
    private bool _sawDraftBlock;
    private bool _sawDraftContentInHeroSelection;
    private bool _sawOwnHeroInHeroSelection;
    private bool _sawRoshanState;

    public GsiService(
        GsiServiceOptions options,
        SteamLocator locator,
        Func<bool>? isDotaWindowOpen,
        ILoggerFactory loggerFactory,
        TimeProvider? time = null)
    {
        _options = options;
        _locator = locator;
        _isDotaWindowOpen = isDotaWindowOpen;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<GsiService>();
        _time = time ?? TimeProvider.System;
        _autoInstall = options.AutoInstallConfig;
        _recorder = new GsiSessionRecorder(options.RecordingsDirectory, _time);
        Store = new GameStateStore(_time);
        Store.StateUpdated += OnStateUpdated;
        Store.StatusChanged += OnConnectionStatusChanged;
        Modes = new ModeController(Store, _time);
        Modes.ModeChanged += (_, mode) => _logger.LogInformation("Overlay mode: {Mode}", mode);
    }

    public GameStateStore Store { get; }

    /// <summary>Overlay mode (Hidden / Draft / HUD) and the only source of draft capture leases.</summary>
    public ModeController Modes { get; }

    /// <summary>Raised (on a worker thread) when notices, connection status or game phase change.</summary>
    public event EventHandler? StatusChanged;

    public void Start()
    {
        DetectInstallation();
        StartListener();
        _timer = _time.CreateTimer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        RefreshNotices(force: true);
    }

    public GsiStatusSnapshot GetSnapshot()
    {
        var last = Store.LastPayloadAt;
        lock (_gate)
        {
            return new GsiStatusSnapshot(
                _installation?.RootDirectory,
                _installer?.TargetPath,
                _configState,
                _autoInstall,
                _configError,
                _listener?.LocalEndpoint?.ToString(),
                _listenerError,
                Store.Status,
                Modes.Mode,
                last is { } at ? _time.GetUtcNow() - at : null,
                Store.PayloadCount,
                Store.Current,
                _displayMode,
                _recorder.IsRecording,
                _recorder.CurrentFile,
                _recorder.Directory,
                new GsiObservations(
                    _sawDraftBlock,
                    _sawDraftContentInHeroSelection,
                    _sawOwnHeroInHeroSelection,
                    _sawRoshanState,
                    _eventTypes.Order(StringComparer.Ordinal).ToList(),
                    [.. _gameStates]),
                _notices);
        }
    }

    /// <summary>Writes (or refreshes) the GSI config and re-enables auto-install.</summary>
    public GsiInstallOutcome? InstallConfig()
    {
        GsiInstallOutcome? outcome;
        lock (_gate)
        {
            _autoInstall = true;
            outcome = InstallConfigCore();
        }

        RefreshNotices(force: true);
        return outcome;
    }

    /// <summary>Deletes Watchtower's GSI config and disables auto-install.</summary>
    public bool RemoveConfig()
    {
        bool removed;
        lock (_gate)
        {
            _autoInstall = false;
            if (_installer is null)
            {
                return false;
            }

            try
            {
                removed = _installer.Remove();
                _configState = GsiConfigState.Missing;
                _configError = null;
                _restartRequired = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _configError = ex.Message;
                return false;
            }
        }

        _logger.LogInformation("GSI config removed by user (removed: {Removed})", removed);
        RefreshNotices(force: true);
        return removed;
    }

    public string StartRecording()
    {
        var path = _recorder.Start();
        _logger.LogInformation("GSI recording started: {File}", Path.GetFileName(path));
        RaiseStatusChanged();
        return path;
    }

    public void StopRecording()
    {
        _recorder.Stop();
        _logger.LogInformation("GSI recording stopped");
        RaiseStatusChanged();
    }

    public async ValueTask DisposeAsync()
    {
        if (_timer is not null)
        {
            await _timer.DisposeAsync().ConfigureAwait(false);
        }

        if (_listener is not null)
        {
            await _listener.DisposeAsync().ConfigureAwait(false);
        }

        _recorder.Dispose();
    }

    private void DetectInstallation()
    {
        var installation = _locator.FindDota(_options.DotaPathOverride);
        lock (_gate)
        {
            _installation = installation;
            if (installation is null)
            {
                _logger.LogWarning("Dota 2 install not found (set gsi.dotaPathOverride in settings.json if it is installed)");
                return;
            }

            _logger.LogInformation("Dota 2 found at {Path}", PathRedactor.Redact(installation.RootDirectory));
            _installer = new GsiConfigInstaller(installation);
            if (_autoInstall)
            {
                InstallConfigCore();
            }
            else
            {
                _configState = SafeInspect();
                _logger.LogInformation("Auto-install of the GSI config is off; config is {State}", _configState);
            }

            _displayMode = DisplayModeReader.Read(installation, _locator.ExistingSteamRoots());
            _logger.LogInformation("Dota 2 display mode: {Mode} ({Detail})", _displayMode.Mode, _displayMode.Detail);
        }
    }

    private GsiInstallOutcome? InstallConfigCore()
    {
        if (_installer is null)
        {
            return null;
        }

        try
        {
            var outcome = _installer.Install(_options.Port, _options.AuthToken);
            _configState = GsiConfigState.UpToDate;
            _configError = null;
            if (outcome != GsiInstallOutcome.Unchanged)
            {
                _restartRequired = true;
                _logger.LogInformation("GSI config {Outcome}: {Path}. Restart Dota 2 if it is running.", outcome, PathRedactor.Redact(_installer.TargetPath));
            }

            return outcome;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _configError = ex.Message;
            _configState = SafeInspect();
            _logger.LogError(ex, "Could not write the GSI config");
            return null;
        }
    }

    private GsiConfigState SafeInspect()
    {
        try
        {
            return _installer?.Inspect(_options.Port, _options.AuthToken) ?? GsiConfigState.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return GsiConfigState.Missing;
        }
    }

    private void StartListener()
    {
        var processor = new GsiPayloadProcessor(_options.AuthToken, Store, _recorder, _time);
        var listener = new GsiHttpListener(_options.Port, processor, _loggerFactory.CreateLogger<GsiHttpListener>());
        try
        {
            listener.Start();
            _listener = listener;
            _logger.LogInformation("GSI listener on {Endpoint}", listener.LocalEndpoint);
        }
        catch (SocketException ex)
        {
            lock (_gate)
            {
                _listenerError = $"Port {_options.Port} is unavailable ({ex.SocketErrorCode}).";
            }

            _logger.LogError(ex, "GSI listener could not bind 127.0.0.1:{Port}", _options.Port);
        }
    }

    /// <summary>Runs once per second on the service timer (internal so tests can drive it deterministically).</summary>
    internal void Tick()
    {
        try
        {
            Store.CheckStaleness();
            if (_isDotaWindowOpen is not null && Store.Status != GsiConnectionStatus.Connected && ++_ticks % 5 == 0)
            {
                var open = _isDotaWindowOpen();
                lock (_gate)
                {
                    _dotaWindowOpen = open;
                    _dotaWindowSince = open ? _dotaWindowSince ?? _time.GetUtcNow() : null;
                }
            }

            RefreshNotices(force: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GSI status tick failed");
        }
    }

    private void OnStateUpdated(object? sender, GameStateUpdatedEventArgs e)
    {
        var state = e.Current;
        var gameState = state.Map?.GameState ?? GameRulesState.Unknown;
        var notable = new List<string>();
        bool phaseChanged;
        lock (_gate)
        {
            if (e.Previous is null && Store.PayloadCount == 1)
            {
                _logger.LogInformation(
                    "First GSI payload: provider version {Version}, team {Team}, blocks: map={Map} player={Player} hero={Hero} draft={Draft}",
                    state.Provider?.Version,
                    state.Player?.Team,
                    state.Map is not null,
                    state.Player is not null,
                    state.Hero is not null,
                    state.Draft is not null);
            }

            if (state.Draft is not null && !_sawDraftBlock)
            {
                _sawDraftBlock = true;
                notable.Add($"draft block present ({state.Draft.PropertyCount} keys: {string.Join(",", state.Draft.Keys.Take(12))})");
            }

            if (gameState == GameRulesState.HeroSelection)
            {
                if (state.Draft is { PropertyCount: > 0 } && !_sawDraftContentInHeroSelection)
                {
                    _sawDraftContentInHeroSelection = true;
                    notable.Add("draft content during hero selection");
                }

                if (state.Hero?.Name is { Length: > 0 } && !_sawOwnHeroInHeroSelection)
                {
                    _sawOwnHeroInHeroSelection = true;
                    notable.Add($"own hero during hero selection ({state.Hero.Name})");
                }
            }

            if (state.Map?.RoshanState is { } roshan && !_sawRoshanState)
            {
                _sawRoshanState = true;
                notable.Add($"map.roshan_state ({roshan})");
            }

            foreach (var gsiEvent in state.Events)
            {
                if (_eventTypes.Add(gsiEvent.Type))
                {
                    notable.Add($"event '{gsiEvent.Type}'");
                }
            }

            phaseChanged = gameState != _lastGameState;
            if (phaseChanged)
            {
                _logger.LogInformation(
                    "Game phase {From} -> {To} (clock {Clock}, team {Team})",
                    _lastGameState,
                    gameState,
                    state.Map?.ClockTime,
                    state.Player?.Team);
                _lastGameState = gameState;
                if (gameState != GameRulesState.Unknown && !_gameStates.Contains(gameState.ToString()))
                {
                    _gameStates.Add(gameState.ToString());
                }
            }

            _restartRequired = false;
        }

        foreach (var item in notable)
        {
            _logger.LogInformation("GSI observation: {Observation}", item);
        }

        if (phaseChanged)
        {
            RaiseStatusChanged();
        }
    }

    private void OnConnectionStatusChanged(object? sender, GsiConnectionStatus status)
    {
        _logger.LogInformation("GSI connection: {Status}", status);
        RefreshNotices(force: true);
    }

    private void RefreshNotices(bool force)
    {
        var notices = new List<GsiNotice>();
        lock (_gate)
        {
            var connected = Store.Status == GsiConnectionStatus.Connected;
            if (_installation is null)
            {
                notices.Add(new GsiNotice("dota-not-found", NoticeSeverity.Error, "Dota 2 not found",
                    "Watchtower could not find Dota 2 in your Steam libraries. Set \"dotaPathOverride\" under \"gsi\" in settings.json to your \"dota 2 beta\" folder, then restart Watchtower."));
            }

            if (_configError is not null)
            {
                notices.Add(new GsiNotice("config-error", NoticeSeverity.Error, "Could not write the GSI config", _configError));
            }

            if (_listenerError is not null)
            {
                notices.Add(new GsiNotice("listener-failed", NoticeSeverity.Error, "Game data port unavailable",
                    _listenerError + " Another program is using it. Change \"port\" under \"gsi\" in settings.json and restart Watchtower; it will update its Dota config, then restart Dota 2."));
            }

            if (!connected && _installation is not null && _configError is null && _listenerError is null)
            {
                if (_configState != GsiConfigState.UpToDate)
                {
                    // Not installed (or installed for another port/token): that, not the launch option, is the cause.
                    notices.Add(new GsiNotice("config-removed", NoticeSeverity.Info, "GSI config not active",
                        "Watchtower's Dota config is missing or out of date, so it receives no game data. Use \"Install / refresh config\" in Settings, then restart Dota 2."));
                }
                else if (_restartRequired && _dotaWindowOpen)
                {
                    notices.Add(new GsiNotice("restart-dota", NoticeSeverity.Warning, "Restart Dota 2",
                        "Watchtower just installed its game-data config. Dota 2 reads it at startup, so restart Dota 2 once."));
                }
                else if (Store.LastPayloadAt is null && _dotaWindowSince is { } since && _time.GetUtcNow() - since >= _options.LaunchOptionGrace)
                {
                    notices.Add(new GsiNotice("launch-option", NoticeSeverity.Warning, "Dota 2 sends no game data",
                        "Add -gamestateintegration to Dota 2's launch options (Steam > Library > right-click Dota 2 > Properties > Launch Options), then restart Dota 2."));
                }
            }

            if (_displayMode.Mode == DotaDisplayMode.ExclusiveFullscreen)
            {
                notices.Add(new GsiNotice("exclusive-fullscreen", NoticeSeverity.Warning, "Switch Dota 2 to Borderless Window",
                    "Overlays cannot appear above exclusive fullscreen. In Dota 2: Settings > Video > Display Mode > Borderless Window (\"Desktop-friendly fullscreen\")."));
            }

            var changed = force || !notices.Select(n => n.Id).SequenceEqual(_notices.Select(n => n.Id));
            _notices = notices;
            if (!changed)
            {
                return;
            }
        }

        RaiseStatusChanged();
    }

    private void RaiseStatusChanged() => StatusChanged?.Invoke(this, EventArgs.Empty);
}

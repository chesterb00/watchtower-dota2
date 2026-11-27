using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Watchtower.Core.Hotkeys;
using Watchtower.Gsi;
using Watchtower.Gsi.State;
using Watchtower.Timers;
using Watchtower.Timers.Config;

namespace Watchtower.App.Overlays;

/// <summary>
/// Feeds the timer HUD: smooths the GSI clock, evaluates timers.jsonc four times a second while the HUD is
/// visible, tracks Roshan/Tormentor kills (hotkeys and, when Dota reports it, game data), and owns the
/// per-match Turbo toggle. Everything per-match resets when a new match starts.
/// </summary>
internal sealed class HudController : IDisposable
{
    /// <summary>Before the clock starts (strategy time etc.) timers are previewed as at the pre-game horn.</summary>
    public const int PreGameStartClock = -90;

    /// <summary>
    /// The HUD changes once per game second, so it is redrawn right after each clock tick (and on every GSI
    /// update) instead of polling: ~1 wake-up a second. Issue 13 (CPU).
    /// </summary>
    private static readonly TimeSpan IdleRenderInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan FeedbackDuration = TimeSpan.FromSeconds(4);

    private readonly TimerConfigStore _timers;
    private readonly HudOverlayWindow _hud;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly GameClock _clock;
    private readonly DispatcherTimer _renderTimer;
    private readonly HashSet<(string Type, int? GameTime)> _seenEvents = [];
    private GameState? _state;
    private string? _matchId;
    private GameRulesState _lastPhase = GameRulesState.Unknown;
    private double? _lastClock;
    private bool _turbo;
    private bool _muted;
    private string? _feedback;
    private DateTimeOffset _feedbackUntil;

    public HudController(GsiService gsi, TimerConfigStore timers, HudOverlayWindow hud, ILogger log, TimeProvider? time = null)
    {
        _timers = timers;
        _hud = hud;
        _log = log;
        _time = time ?? TimeProvider.System;
        _clock = new GameClock(_time);
        var dispatcher = Dispatcher.CurrentDispatcher;

        gsi.Store.StateUpdated += (_, e) => dispatcher.BeginInvoke(() => OnState(e.Current));
        timers.Changed += (_, _) => dispatcher.BeginInvoke(Render);
        _hud.IsVisibleChanged += (_, _) => Render();
        _renderTimer = new DispatcherTimer(IdleRenderInterval, DispatcherPriority.Background, (_, _) => Render(), dispatcher);
        _renderTimer.Start();
    }

    /// <summary>Raised when Turbo changes (including automatic resets), so the tray can update its checkmark.</summary>
    public event EventHandler<bool>? TurboChanged;

    /// <summary>Raised when a new match starts (kills cleared); alert bookkeeping resets too.</summary>
    public event EventHandler? MatchReset;

    public ObjectiveTracker Objectives { get; } = new();

    public bool Turbo
    {
        get => _turbo;
        set
        {
            if (_turbo == value)
            {
                return;
            }

            _turbo = value;
            _log.LogInformation("Turbo timers {State}", value ? "on for this match" : "off");
            TurboChanged?.Invoke(this, value);
            Render();
        }
    }

    public bool Muted
    {
        get => _muted;
        set
        {
            _muted = value;
            Render();
        }
    }

    /// <summary>Latest on-HUD confirmation (tests and diagnostics).</summary>
    internal string? LastFeedback { get; private set; }

    public void Dispose() => _renderTimer.Stop();

    /// <summary>Handles the objective hotkeys. Returns the confirmation shown on the HUD.</summary>
    public string HandleHotkey(HotkeyAction action)
    {
        var message = action switch
        {
            HotkeyAction.RoshanKilled => RecordKill(ObjectiveKind.Roshan),
            HotkeyAction.TormentorKilled => RecordKill(ObjectiveKind.Tormentor),
            HotkeyAction.Undo => UndoLast(),
            _ => $"{action} is not available yet.",
        };
        ShowFeedback(message);
        return message;
    }

    /// <summary>Shows a short confirmation in the HUD's status line.</summary>
    public void ShowFeedback(string message)
    {
        LastFeedback = message;
        _feedback = message;
        _feedbackUntil = _time.GetUtcNow() + FeedbackDuration;
        _log.LogInformation("HUD: {Message}", message);
        Render();
    }

    /// <summary>Applies one GSI update (internal so tests can drive it directly).</summary>
    internal void OnState(GameState state)
    {
        var map = state.Map;
        var phase = map?.GameState ?? GameRulesState.Unknown;
        var clockRunning = phase is GameRulesState.PreGame or GameRulesState.GameInProgress;
        var matchId = map?.MatchId is { Length: > 0 } id && id != "0" ? id : null;

        if (NewMatchReason(phase, matchId, clockRunning ? map!.ClockTime : null) is { } reason)
        {
            // Turbo is kept when a draft starts (it may have been switched on in the menus for this match).
            ResetMatch(resetTurbo: reason != NewMatch.DraftStarted);
        }

        _state = state;
        _lastPhase = phase;
        _matchId = matchId ?? _matchId;
        _clock.Observe(clockRunning ? map!.ClockTime : null, map?.IsPaused == true);
        if (clockRunning && map!.ClockTime is { } clock)
        {
            _lastClock = clock;
        }

        if (phase == GameRulesState.PostGame)
        {
            Turbo = false;
        }

        ApplyGameEvents(state);
        Render();
    }

    internal void Render()
    {
        ScheduleNextRender();
        if (!_hud.IsVisible)
        {
            return;
        }

        var snapshot = _timers.Current;
        var map = _state?.Map;
        string clockText;
        string? status = null;
        double clock;
        if (_clock.Now is { } now)
        {
            clock = now;
            clockText = GameTime.FormatClock(now);
            if (_clock.IsPaused)
            {
                status = "Paused";
            }
        }
        else
        {
            clock = PreGameStartClock;
            clockText = "--:--";
            if (map is not null)
            {
                status = $"{map.GameState.ToDisplayName()}: timers start with the pre-game clock";
            }
        }

        if (snapshot.Errors.Count > 0)
        {
            status = $"timers.jsonc has an error; using {(snapshot.Source == TimerConfigSource.LastValid ? "the last valid version" : "defaults")}. See Settings.";
        }

        if (_feedback is not null && _time.GetUtcNow() < _feedbackUntil)
        {
            status = _feedback;
        }

        var context = new TimerContext(clock, _turbo, map?.IsDaytime, map?.IsNightstalkerNight, Objectives.Snapshot());
        _hud.ShowHud(clockText, _turbo, _muted, status, TimerEngine.Evaluate(snapshot.Config, context));
    }

    /// <summary>Next redraw: just after the interpolated game clock reaches its next whole second.</summary>
    private void ScheduleNextRender()
    {
        var next = IdleRenderInterval;
        if (_hud.IsVisible && _clock.Now is { } now && !_clock.IsPaused)
        {
            var untilTick = Math.Ceiling(now + 0.001) - now;
            next = TimeSpan.FromSeconds(Math.Clamp(untilTick, 0.05, 1.0)) + TimeSpan.FromMilliseconds(15);
        }

        if (_renderTimer is not null && _renderTimer.Interval != next)
        {
            _renderTimer.Interval = next;
        }
    }

    private string RecordKill(ObjectiveKind kind)
    {
        if (_clock.Now is not { } clock)
        {
            return "No game clock yet: kills can only be recorded during a match.";
        }

        var timer = _timers.Current.Config.Timers.FirstOrDefault(t => t.Kind == (kind == ObjectiveKind.Roshan ? TimerKind.Roshan : TimerKind.Tormentor));
        var timings = timer?.ObjectiveFor(_turbo);
        if (timer is null || timings is null)
        {
            return $"{kind} is not configured in timers.jsonc.";
        }

        var state = Objectives.Snapshot();
        if (kind == ObjectiveKind.Roshan)
        {
            var window = RoshanMath.Latest(timings, state.RoshanKills, clock);
            if (RoshanMath.Phase(window, clock) == RoshanPhase.Dead)
            {
                return $"Roshan is already down (back {Format(window!.MinRespawn)}–{Format(window.MaxRespawn)}). Wrong? Use the Undo hotkey.";
            }

            Objectives.RecordKill(ObjectiveKind.Roshan, clock, ObjectiveSource.Hotkey);
            var next = RoshanMath.Latest(timings, Objectives.Snapshot().RoshanKills, clock)!;
            return $"Roshan kill #{next.KillNumber} at {Format(clock)} · back {Format(next.MinRespawn)}–{Format(next.MaxRespawn)} · Aegis until {Format(next.AegisExpires)}";
        }

        var phase = TormentorMath.Phase(timings, state.TormentorKills, clock);
        if (phase != TormentorPhase.Up)
        {
            var due = TormentorMath.NextSpawn(timings, state.TormentorKills, clock);
            return phase == TormentorPhase.NotSpawned
                ? $"Tormentor isn't up yet (first spawn {Format(due)})."
                : $"Tormentor is already down (back at {Format(due)}). Wrong? Use the Undo hotkey.";
        }

        Objectives.RecordKill(ObjectiveKind.Tormentor, clock, ObjectiveSource.Hotkey);
        return $"Tormentor killed at {Format(clock)} · back at {Format(clock + (timings.Respawn ?? 0))}";
    }

    private string UndoLast()
    {
        var undone = Objectives.Undo();
        return undone is null ? "Nothing to undo." : $"Undid {undone.Kind} kill at {Format(undone.Clock)}.";
    }

    /// <summary>Uses Roshan events if Valve sends them to players (exact times; merged with hotkey presses).</summary>
    private void ApplyGameEvents(GameState state)
    {
        var map = state.Map;
        if (map?.GameTime is not { } gameTime || map.ClockTime is not { } clockTime)
        {
            return;
        }

        var offset = gameTime - clockTime;
        foreach (var gsiEvent in state.Events)
        {
            if (!_seenEvents.Add((gsiEvent.Type, gsiEvent.GameTime)))
            {
                continue;
            }

            switch (gsiEvent.Type)
            {
                case "roshan_killed" when gsiEvent.GameTime is { } at:
                    var killClock = at - offset;
                    if (Objectives.RecordKill(ObjectiveKind.Roshan, killClock, ObjectiveSource.GameData))
                    {
                        ShowFeedback($"Roshan kill detected from game data at {Format(killClock)}.");
                    }
                    else
                    {
                        _log.LogInformation("Roshan kill from game data at {Clock} merged with an existing report", Format(killClock));
                    }

                    break;
                case "aegis_denied":
                    Objectives.MarkAegisDenied();
                    ShowFeedback("Aegis denied: no Aegis timer.");
                    break;
            }
        }
    }

    private enum NewMatch
    {
        DifferentMatchId,
        DraftStarted,
        ClockJumpedBack,
    }

    private NewMatch? NewMatchReason(GameRulesState phase, string? matchId, int? clock)
    {
        if (matchId is not null && _matchId is not null && matchId != _matchId)
        {
            return NewMatch.DifferentMatchId;
        }

        // A fresh draft always means a new match.
        if (phase == GameRulesState.HeroSelection && _lastPhase != GameRulesState.HeroSelection)
        {
            return NewMatch.DraftStarted;
        }

        // The clock jumping back by more than a minute means a different match (or a replay restart).
        return clock is { } c && _lastClock is { } last && c < last - 60 ? NewMatch.ClockJumpedBack : null;
    }

    private void ResetMatch(bool resetTurbo)
    {
        if (Objectives.Kills.Count > 0)
        {
            _log.LogInformation("New match: clearing {Count} recorded kill(s)", Objectives.Kills.Count);
        }

        Objectives.Reset();
        _seenEvents.Clear();
        _lastClock = null;
        _matchId = null;
        if (resetTurbo)
        {
            Turbo = false;
        }

        MatchReset?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The moment sound alerts should be computed for, or false when no game clock is running.</summary>
    internal bool TryGetAlertContext(out TimerContext context, out bool paused)
    {
        paused = _clock.IsPaused;
        if (_clock.Now is not { } now)
        {
            context = null!;
            return false;
        }

        var map = _state?.Map;
        context = new TimerContext(now, _turbo, map?.IsDaytime, map?.IsNightstalkerNight, Objectives.Snapshot());
        return true;
    }

    private static string Format(double clock) => GameTime.Format((int)Math.Round(clock));
}

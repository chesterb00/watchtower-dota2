using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Watchtower.Core.Configuration;
using Watchtower.Core.Overlay;
using Watchtower.Gsi;
using Watchtower.Gsi.Modes;
using Watchtower.Gsi.State;
using Watchtower.Interop;
using WinForms = System.Windows.Forms;

namespace Watchtower.App.Overlays;

/// <summary>
/// Decides which overlay is visible (from the GSI mode, Dota's window state and the unlock toggle) and keeps
/// it placed, scaled and topmost over Dota's game area. Runs on the UI thread; all Dota queries are
/// read-only window-manager calls.
/// </summary>
/// <summary>Where the manager looks for Dota and the primary screen (replaceable in tests).</summary>
internal sealed record OverlayEnvironment(Func<nint> FindDotaWindow, Func<PixelRect> PrimaryScreen)
{
    public static OverlayEnvironment Default { get; } = new(
        GameWindow.FindDotaWindow,
        () => WinForms.Screen.PrimaryScreen?.Bounds is { } p ? new PixelRect(p.X, p.Y, p.Width, p.Height) : new PixelRect(0, 0, 1920, 1080));
}

internal sealed class OverlayManager : IDisposable
{
    /// <summary>How often visible overlays follow Dota's window (it rarely moves). 500 ms since Issue 13 (CPU).</summary>
    private static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DotaLookupInterval = TimeSpan.FromSeconds(2);

    private readonly GsiService _gsi;
    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly ILogger _log;
    private readonly Dispatcher _dispatcher;
    private readonly OverlayEnvironment _environment;
    private readonly HudOverlayWindow _hud = new();
    private readonly DraftOverlayWindow _draft = new();
    private readonly DispatcherTimer _timer;

    private OverlayMode _mode;
    private bool _unlocked;
    private nint _dotaWindow;
    private DateTime _nextDotaLookup;
    private bool _lastGameContextVisible = true;
    private PixelRect _target;
    private int _ticks;
    private bool _inTick;
    private bool _tickQueued;

    public OverlayManager(GsiService gsi, AppSettings settings, Action saveSettings, ILogger log, OverlayEnvironment? environment = null)
    {
        _gsi = gsi;
        _settings = settings;
        _saveSettings = saveSettings;
        _log = log;
        _environment = environment ?? OverlayEnvironment.Default;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _mode = gsi.Modes.Mode;

        // The timer must exist before the first Tick (ApplySettings ticks).
        _timer = new DispatcherTimer(IdleInterval, DispatcherPriority.Background, (_, _) => Tick(), _dispatcher);
        ApplySettings();
        _hud.DragCompleted += (_, _) => SavePosition(OverlayKind.Hud, _hud);
        _draft.DragCompleted += (_, _) => SavePosition(OverlayKind.Draft, _draft);
        // DPI changes arrive in the middle of Show/Move; queue a re-layout instead of nesting one.
        _hud.DpiChanged += (_, _) => RequestTick();
        _draft.DpiChanged += (_, _) => RequestTick();

        gsi.Modes.ModeChanged += (_, mode) => _dispatcher.BeginInvoke(() =>
        {
            _mode = mode;
            Tick();
        });
        gsi.Store.StateUpdated += (_, e) => _dispatcher.BeginInvoke(() => UpdateContent(e.Current));

        _timer.Start();
        Tick();
    }

    public bool IsUnlocked => _unlocked;

    internal HudOverlayWindow Hud => _hud;

    internal DraftOverlayWindow Draft => _draft;

    /// <summary>Re-applies overlay options from settings (opacity, capture exclusion).</summary>
    public void ApplySettings()
    {
        _hud.Opacity = _settings.Overlay.HudOpacity;
        _draft.Opacity = _settings.Overlay.HudOpacity;
        _hud.SetHideFromCapture(_settings.Overlay.HideFromScreenCapture);
        _draft.SetHideFromCapture(_settings.Overlay.HideFromScreenCapture);
        Tick();
    }

    public void SetUnlocked(bool unlocked)
    {
        _unlocked = unlocked;
        _hud.SetUnlocked(unlocked);
        _draft.SetUnlocked(unlocked);
        _log.LogInformation("Overlays {State}", unlocked ? "unlocked for repositioning" : "locked (click-through)");
        if (!unlocked)
        {
            _saveSettings();
        }

        UpdateContent(_gsi.Store.Current);
        Tick();
    }

    public void ResetPositions()
    {
        _settings.Overlay.Positions.Clear();
        _saveSettings();
        _log.LogInformation("Overlay positions reset to defaults");
        Tick();
    }

    public void Dispose()
    {
        _timer.Stop();
        _hud.Close();
        _draft.Close();
    }

    private void RequestTick()
    {
        if (!_tickQueued)
        {
            _tickQueued = true;
            _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                _tickQueued = false;
                Tick();
            });
        }
    }

    private void Tick()
    {
        if (_inTick)
        {
            RequestTick();
            return;
        }

        _inTick = true;
        try
        {
            RefreshDotaWindow();
            _target = ComputeTarget();
            var gameVisible = IsGameContextVisible();
            var showHud = _unlocked || (_mode == OverlayMode.Hud && gameVisible);
            var showDraft = _unlocked || (_mode == OverlayMode.Draft && gameVisible);
            var reassertTopmost = ++_ticks % 4 == 0;

            Place(_hud, OverlayKind.Hud, showHud, _settings.Overlay.HudScale, reassertTopmost);
            Place(_draft, OverlayKind.Draft, showDraft, _settings.Overlay.DraftScale, reassertTopmost);

            var interval = showHud || showDraft || _mode != OverlayMode.Hidden ? ActiveInterval : IdleInterval;
            if (_timer.Interval != interval)
            {
                _timer.Interval = interval;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _log.LogError(ex, "Overlay update failed");
        }
        finally
        {
            _inTick = false;
        }
    }

    private void Place(OverlayWindowBase window, OverlayKind kind, bool show, double userScale, bool reassertTopmost)
    {
        if (!show)
        {
            if (window.IsVisible)
            {
                window.Hide();
            }

            return;
        }

        if (!window.IsVisible)
        {
            window.Show(); // ShowActivated = false: never takes focus.
            reassertTopmost = true;
        }

        if (window.IsDragging)
        {
            return;
        }

        window.SetContentScale(OverlayLayout.ContentScale(_target, window.DpiScale, userScale));
        window.UpdateLayout();
        if (window.PhysicalBounds is not { } bounds)
        {
            return;
        }

        var saved = _settings.Overlay.Positions.TryGetValue(OverlayLayout.PositionKey(kind, _target), out var position)
            ? new OverlayFraction(position.X, position.Y)
            : (OverlayFraction?)null;
        var (x, y) = OverlayLayout.Resolve(kind, _target, new PixelSize(bounds.Width, bounds.Height), saved);
        if (bounds.X != x || bounds.Y != y)
        {
            window.MoveTo(x, y);
        }

        if (reassertTopmost)
        {
            window.KeepTopmost();
        }
    }

    private void RefreshDotaWindow()
    {
        if (_dotaWindow != 0 && GameWindow.IsAlive(_dotaWindow))
        {
            return;
        }

        _dotaWindow = 0;
        if (DateTime.UtcNow < _nextDotaLookup)
        {
            return;
        }

        _nextDotaLookup = DateTime.UtcNow + DotaLookupInterval;
        _dotaWindow = _environment.FindDotaWindow();
    }

    /// <summary>Dota's game area if its window is up, otherwise the primary screen.</summary>
    private PixelRect ComputeTarget()
    {
        if (_dotaWindow != 0 && !GameWindow.IsMinimized(_dotaWindow) && GameWindow.GetClientBounds(_dotaWindow) is { } client)
        {
            return client;
        }

        return _environment.PrimaryScreen();
    }

    /// <summary>
    /// Overlays show only over the game: hidden while Dota is minimised and (by default) while another
    /// program is in front. Without a Dota window (e.g. GsiReplay), they show on the primary screen.
    /// </summary>
    private bool IsGameContextVisible()
    {
        if (_dotaWindow == 0)
        {
            return true;
        }

        if (GameWindow.IsMinimized(_dotaWindow))
        {
            return false;
        }

        if (!_settings.Overlay.OnlyWhenDotaFocused)
        {
            return true;
        }

        var foreground = GameWindow.GetForegroundWindow();
        if (foreground == 0)
        {
            return _lastGameContextVisible; // Transient (Alt+Tab switcher, lock screen): keep the last decision.
        }

        _lastGameContextVisible = foreground == _dotaWindow || OverlayWindowInterop.IsOwnedByCurrentProcess(foreground);
        return _lastGameContextVisible;
    }

    private void SavePosition(OverlayKind kind, OverlayWindowBase window)
    {
        if (window.PhysicalBounds is not { } bounds || _target.IsEmpty)
        {
            return;
        }

        var fraction = OverlayLayout.ToFraction(bounds.X, bounds.Y, _target);
        _settings.Overlay.Positions[OverlayLayout.PositionKey(kind, _target)] = new OverlayPositionSetting { X = fraction.X, Y = fraction.Y };
        _saveSettings();
        _log.LogInformation("Saved {Overlay} position for {Resolution}: {X:0.000}, {Y:0.000}", kind, _target.ResolutionKey, fraction.X, fraction.Y);
    }

    /// <summary>Draft placeholder text and the unlock hint. HUD rows are owned by <see cref="HudController"/>.</summary>
    private void UpdateContent(GameState? state)
    {
        var map = state?.Map;
        var team = state?.Player?.Team is Team.Radiant or Team.Dire ? state.Player.Team.ToString() : null;
        _draft.ShowState((map?.GameState ?? GameRulesState.Unknown).ToDisplayName(), team is null ? "Team unknown" : $"Your team: {team}");

        var preview = _unlocked
            ? $"Unlocked: drag to move. Lock again from the tray. Mode now: {_mode}, GSI {_gsi.Store.Status}."
            : null;
        _hud.ShowPreview(preview);
        _draft.ShowPreview(preview);
    }
}

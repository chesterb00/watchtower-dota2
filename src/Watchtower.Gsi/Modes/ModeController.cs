using Watchtower.Gsi.State;

namespace Watchtower.Gsi.Modes;

public enum OverlayMode
{
    /// <summary>Menus, post-game, spectating the draft, or Dota closed: nothing is shown.</summary>
    Hidden,

    /// <summary>Hero selection: draft assistant (and, from Issue 10, read-only draft screen capture).</summary>
    Draft,

    /// <summary>Strategy time through the end of the match: timer HUD.</summary>
    Hud,
}

/// <summary>
/// Turns GSI state into the overlay mode, and is the only issuer of draft capture leases. A lease is valid
/// only while GSI keeps reporting <c>DOTA_GAMERULES_STATE_HERO_SELECTION</c>: it dies on any mode change and
/// expires on its own if no hero-selection payload arrived recently (docs/FAIR_PLAY.md, rule 7).
/// </summary>
public sealed class ModeController
{
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private OverlayMode _mode = OverlayMode.Hidden;
    private long _generation;
    private DateTimeOffset? _lastHeroSelectionAt;

    public ModeController(GameStateStore store, TimeProvider? time = null, TimeSpan? leaseTimeout = null)
    {
        _time = time ?? TimeProvider.System;
        LeaseTimeout = leaseTimeout ?? TimeSpan.FromSeconds(5);
        store.StateUpdated += (_, e) => Apply(Map(GsiConnectionStatus.Connected, e.Current), e.Current);
        store.StatusChanged += (_, status) =>
        {
            if (status != GsiConnectionStatus.Connected)
            {
                Apply(OverlayMode.Hidden, state: null);
            }
        };
    }

    public TimeSpan LeaseTimeout { get; }

    public event EventHandler<OverlayMode>? ModeChanged;

    public OverlayMode Mode
    {
        get
        {
            lock (_gate)
            {
                return _mode;
            }
        }
    }

    public static OverlayMode Map(GsiConnectionStatus status, GameState? state)
    {
        if (status != GsiConnectionStatus.Connected || state?.Map is not { } map)
        {
            return OverlayMode.Hidden;
        }

        return map.GameState switch
        {
            // The draft assistant is for players only; never while spectating.
            GameRulesState.HeroSelection => state.Player?.Team is Team.Radiant or Team.Dire ? OverlayMode.Draft : OverlayMode.Hidden,
            GameRulesState.StrategyTime
                or GameRulesState.TeamShowcase
                or GameRulesState.WaitForMapToLoad
                or GameRulesState.PreGame
                or GameRulesState.GameInProgress => OverlayMode.Hud,
            _ => OverlayMode.Hidden,
        };
    }

    /// <summary>Returns a capture lease if (and only if) the draft is on right now.</summary>
    public CaptureLease? TryAcquireCaptureLease()
    {
        lock (_gate)
        {
            return IsDraftFresh() ? new CaptureLease(this, _generation) : null;
        }
    }

    internal bool IsValid(CaptureLease lease)
    {
        lock (_gate)
        {
            return lease.Generation == _generation && IsDraftFresh();
        }
    }

    private bool IsDraftFresh() =>
        _mode == OverlayMode.Draft
        && _lastHeroSelectionAt is { } last
        && _time.GetUtcNow() - last <= LeaseTimeout;

    private void Apply(OverlayMode mode, GameState? state)
    {
        bool changed;
        lock (_gate)
        {
            if (mode == OverlayMode.Draft && state is not null)
            {
                _lastHeroSelectionAt = _time.GetUtcNow();
            }

            changed = mode != _mode;
            if (changed)
            {
                _mode = mode;
                _generation++;
                if (mode != OverlayMode.Draft)
                {
                    _lastHeroSelectionAt = null;
                }
            }
        }

        if (changed)
        {
            ModeChanged?.Invoke(this, mode);
        }
    }
}

/// <summary>
/// Permission to capture the draft screen. Check <see cref="IsValid"/> immediately before every capture;
/// once it turns false it never becomes valid again.
/// </summary>
public sealed class CaptureLease
{
    private readonly ModeController _owner;

    internal CaptureLease(ModeController owner, long generation)
    {
        _owner = owner;
        Generation = generation;
    }

    internal long Generation { get; }

    public bool IsValid => _owner.IsValid(this);
}

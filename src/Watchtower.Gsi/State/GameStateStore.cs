namespace Watchtower.Gsi.State;

public enum GsiConnectionStatus
{
    /// <summary>No payload received yet this session.</summary>
    WaitingForData,

    /// <summary>Payloads are arriving (heartbeat at least every 5 s).</summary>
    Connected,

    /// <summary>Payloads stopped (Dota closed, crashed, or GSI disabled).</summary>
    Lost,
}

public sealed class GameStateUpdatedEventArgs(GameState? previous, GameState current) : EventArgs
{
    public GameState? Previous { get; } = previous;

    public GameState Current { get; } = current;
}

/// <summary>Latest GSI state plus connection health. Thread-safe; events are raised outside the lock.</summary>
public sealed class GameStateStore(TimeProvider? time = null, TimeSpan? staleAfter = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private GameState? _current;
    private GsiConnectionStatus _status = GsiConnectionStatus.WaitingForData;
    private DateTimeOffset? _lastPayloadAt;
    private long _payloadCount;

    /// <summary>Two missed 5 s heartbeats plus a margin.</summary>
    public TimeSpan StaleAfter { get; } = staleAfter ?? TimeSpan.FromSeconds(11);

    public event EventHandler<GameStateUpdatedEventArgs>? StateUpdated;

    public event EventHandler<GsiConnectionStatus>? StatusChanged;

    public GameState? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public GsiConnectionStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public DateTimeOffset? LastPayloadAt
    {
        get
        {
            lock (_gate)
            {
                return _lastPayloadAt;
            }
        }
    }

    public long PayloadCount => Interlocked.Read(ref _payloadCount);

    public void Update(GameState state)
    {
        GameState? previous;
        bool statusChanged;
        lock (_gate)
        {
            previous = _current;
            _current = state;
            _lastPayloadAt = _time.GetUtcNow();
            statusChanged = _status != GsiConnectionStatus.Connected;
            _status = GsiConnectionStatus.Connected;
        }

        Interlocked.Increment(ref _payloadCount);
        StateUpdated?.Invoke(this, new GameStateUpdatedEventArgs(previous, state));
        if (statusChanged)
        {
            StatusChanged?.Invoke(this, GsiConnectionStatus.Connected);
        }
    }

    /// <summary>Marks the connection lost when no payload arrived within <see cref="StaleAfter"/>.</summary>
    public void CheckStaleness()
    {
        bool lost;
        lock (_gate)
        {
            lost = _status == GsiConnectionStatus.Connected
                && _lastPayloadAt is { } last
                && _time.GetUtcNow() - last > StaleAfter;
            if (lost)
            {
                _status = GsiConnectionStatus.Lost;
            }
        }

        if (lost)
        {
            StatusChanged?.Invoke(this, GsiConnectionStatus.Lost);
        }
    }
}

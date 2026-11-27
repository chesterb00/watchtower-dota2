using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.Core.Overlay;
using Watchtower.Gsi.Modes;

namespace Watchtower.Draft.Vision;

/// <summary>Copies a region of the desktop (Watchtower.Interop.ScreenCapture in the app).</summary>
public interface IScreenCapture
{
    /// <summary>Top-down BGRA bytes of the region, or null if the copy failed.</summary>
    byte[]? CaptureBgra(PixelRect region);
}

/// <summary>Where Dota's game area is, but only when it may be captured.</summary>
public interface IGameWindowProbe
{
    /// <summary>The game area when Dota is the active, non-minimised window; otherwise null and the reason.</summary>
    (PixelRect? Client, string? Unavailable) Probe();
}

/// <summary>One slot as captured: its place on screen, the pixels, and a hash to spot changes.</summary>
public sealed record SlotCapture(DraftSlot Slot, PixelRect ScreenRect, BgraImage Image, ulong Hash, double MeanLuma);

/// <summary>One scan of the top bar. <paramref name="Session"/> changes with every new hero selection.</summary>
public sealed record DraftFrame(
    int Session,
    DateTimeOffset CapturedAt,
    PixelRect Client,
    PixelRect Region,
    BgraImage Strip,
    SlotLayout Layout,
    string LayoutSource,
    IReadOnlyList<SlotCapture> Slots,
    TimeSpan CaptureTime);

public enum CaptureState
{
    /// <summary>Not in hero selection: nothing is captured.</summary>
    Idle,

    /// <summary>In hero selection and scanning.</summary>
    Capturing,

    /// <summary>In hero selection, but Dota is not the active window (or similar): not capturing.</summary>
    Paused,
}

public sealed record CaptureStatus(CaptureState State, string Detail, int Frames, int Skipped, TimeSpan? LastCaptureTime, DateTimeOffset? LastFrameAt);

/// <summary>
/// Scans the draft top bar about every second, only while GSI reports hero selection. It holds a
/// <see cref="CaptureLease"/> from the mode controller, checks it immediately before every copy, and stops
/// the moment the mode changes (strategy time, the match, the menu, Dota closing) or the lease expires.
/// It also captures only while Dota is the active window, so nothing else on screen is ever read.
/// Frames stay in memory; nothing is written to disk.
/// </summary>
public sealed class DraftCaptureService : IDisposable
{
    /// <summary>
    /// One scan a second; a first match triggers a confirmation scan 0.25 s later (see the app), so a pick
    /// is locked within about 1.25 s of appearing.
    /// </summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(1.0);

    /// <summary>A strip this dark means a black copy: Dota is probably in exclusive fullscreen.</summary>
    public const double BlackFrameLuma = 3;

    private readonly ModeController _modes;
    private readonly IScreenCapture _screen;
    private readonly IGameWindowProbe _window;
    private readonly SlotLayoutStore _layouts;
    private readonly ILogger _log;
    private readonly TimeProvider _time;
    private readonly TimeSpan _interval;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _rescan = new(0, 1);
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private CaptureStatus _status = new(CaptureState.Idle, "Waiting for hero selection.", 0, 0, null, null);
    private DraftFrame? _lastFrame;
    private bool _disposed;
    private int _session;

    public DraftCaptureService(
        ModeController modes,
        IScreenCapture screen,
        IGameWindowProbe window,
        SlotLayoutStore layouts,
        ILogger? logger = null,
        TimeSpan? interval = null,
        TimeProvider? time = null)
    {
        _modes = modes;
        _screen = screen;
        _window = window;
        _layouts = layouts;
        _log = logger ?? NullLogger.Instance;
        _interval = interval ?? DefaultInterval;
        _time = time ?? TimeProvider.System;
        _modes.ModeChanged += OnModeChanged;
        if (_modes.Mode == OverlayMode.Draft)
        {
            Start();
        }
    }

    /// <summary>Raised on the capture thread after each successful scan.</summary>
    public event EventHandler<DraftFrame>? FrameCaptured;

    /// <summary>Raised on any thread when <see cref="Status"/> changes.</summary>
    public event EventHandler? StatusChanged;

    public CaptureStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    /// <summary>The most recent scan (kept in memory for the calibration preview), or null.</summary>
    public DraftFrame? LastFrame
    {
        get
        {
            lock (_gate)
            {
                return _lastFrame;
            }
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _loop is { IsCompleted: false };
            }
        }
    }

    /// <summary>Scan now instead of waiting for the next tick (the Draft rescan hotkey). Ignored outside hero selection.</summary>
    public void RequestRescan()
    {
        lock (_gate)
        {
            if (_loop is { IsCompleted: false } && _rescan.CurrentCount == 0)
            {
                _rescan.Release();
            }
        }
    }

    public void Dispose()
    {
        Task? loop;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _modes.ModeChanged -= OnModeChanged;
            _cts?.Cancel();
            loop = _loop;
        }

        try
        {
            loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _cts?.Dispose();
        _rescan.Dispose();
    }

    private void OnModeChanged(object? sender, OverlayMode mode)
    {
        if (mode == OverlayMode.Draft)
        {
            Start();
        }
        else
        {
            Stop();
        }
    }

    private void Start()
    {
        lock (_gate)
        {
            if (_disposed || _loop is { IsCompleted: false })
            {
                return;
            }

            var lease = _modes.TryAcquireCaptureLease();
            if (lease is null)
            {
                return;
            }

            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _session++;
            var token = _cts.Token;
            _status = _status with { State = CaptureState.Capturing, Detail = "Hero selection: scanning the top bar.", Frames = 0, Skipped = 0 };
            _loop = Task.Run(() => LoopAsync(lease, token));
        }

        _log.LogInformation("Draft capture started");
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Stop()
    {
        lock (_gate)
        {
            _cts?.Cancel();
        }
    }

    private async Task LoopAsync(CaptureLease lease, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && lease.IsValid)
            {
                CaptureOnce(lease);
                await _rescan.WaitAsync(_interval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.LogError(ex, "Draft capture failed");
        }

        int frames;
        lock (_gate)
        {
            frames = _status.Frames;
            _status = _status with { State = CaptureState.Idle, Detail = "Waiting for hero selection." };
        }

        _log.LogInformation("Draft capture stopped after {Frames} scans", frames);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CaptureOnce(CaptureLease lease)
    {
        var (client, unavailable) = _window.Probe();
        if (client is not { } area)
        {
            Skip(unavailable ?? "Dota 2 is not available.");
            return;
        }

        var (layout, source) = _layouts.For(area.Width, area.Height);
        var region = layout.CaptureRegion(area);

        // The lease is checked again immediately before the copy: never capture after the draft ends.
        if (!lease.IsValid)
        {
            return;
        }

        var watch = Stopwatch.StartNew();
        var bytes = _screen.CaptureBgra(region);
        watch.Stop();
        if (bytes is null || bytes.Length != region.Width * region.Height * 4)
        {
            Skip("The screen could not be read (is the desktop locked?).");
            return;
        }

        var strip = new BgraImage(region.Width, region.Height, bytes);
        if (strip.MeanLuma(step: 17) < BlackFrameLuma)
        {
            Skip("The copy is black: set Dota 2 to Borderless Window (exclusive fullscreen cannot be read).");
            return;
        }

        var slots = new List<SlotCapture>(DraftSlot.All.Count);
        foreach (var slot in DraftSlot.All)
        {
            var screenRect = layout.SlotRect(area, slot);
            var local = new PixelRect(screenRect.X - region.X, screenRect.Y - region.Y, screenRect.Width, screenRect.Height);
            if (strip.Crop(local) is { } image)
            {
                slots.Add(new SlotCapture(slot, screenRect, image, image.DifferenceHash(), image.MeanLuma()));
            }
        }

        int session;
        lock (_gate)
        {
            session = _session;
        }

        var frame = new DraftFrame(session, _time.GetUtcNow(), area, region, strip, layout, source, slots, watch.Elapsed);
        lock (_gate)
        {
            _lastFrame = frame;
            _status = new CaptureStatus(CaptureState.Capturing, $"Scanning the top bar ({source}).", _status.Frames + 1, _status.Skipped, watch.Elapsed, frame.CapturedAt);
        }

        _log.LogDebug("Draft scan: {Width}x{Height} at {X},{Y} in {Ms:0.0} ms", region.Width, region.Height, region.X, region.Y, watch.Elapsed.TotalMilliseconds);
        FrameCaptured?.Invoke(this, frame);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Skip(string why)
    {
        bool changed;
        lock (_gate)
        {
            changed = _status.State != CaptureState.Paused || _status.Detail != why;
            _status = _status with { State = CaptureState.Paused, Detail = why, Skipped = _status.Skipped + 1 };
        }

        if (changed)
        {
            _log.LogInformation("Draft capture paused: {Why}", why);
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

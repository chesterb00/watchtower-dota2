using System.Collections.Concurrent;
using System.Diagnostics;
using Watchtower.Core.Overlay;
using Watchtower.Gsi.Modes;
using Watchtower.Gsi.State;

namespace Watchtower.Draft.Vision.Tests;

public sealed class CaptureServiceTests : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(40);
    private readonly string _dir = Directory.CreateTempSubdirectory("watchtower-capture-").FullName;
    private readonly GameStateStore _store = new();
    private readonly ModeController _modes;
    private readonly FakeScreen _screen = new();
    private readonly FakeWindow _window = new();

    public CaptureServiceTests() => _modes = new ModeController(_store, leaseTimeout: TimeSpan.FromSeconds(5));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private DraftCaptureService Service() => new(_modes, _screen, _window, new SlotLayoutStore(_dir), interval: Interval);

    private void Gsi(GameRulesState state, Team team = Team.Radiant) => _store.Update(new GameState(
        DateTimeOffset.UtcNow,
        null,
        new MapState("start", "0", 0, 0, true, false, 0, 0, state, null, false, null, null, null, null),
        new PlayerInfo(team, "playing"),
        null,
        null,
        []));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nothing_is_captured_outside_hero_selection()
    {
        using var service = Service();

        Gsi(GameRulesState.Init);
        await Task.Delay(Interval * 5, Ct);
        Gsi(GameRulesState.GameInProgress);
        await Task.Delay(Interval * 5, Ct);

        Assert.Equal(0, _screen.Calls);
        Assert.Equal(CaptureState.Idle, service.Status.State);
        Assert.False(service.IsRunning);
    }

    [Fact]
    public async Task Spectators_are_never_captured()
    {
        using var service = Service();

        Gsi(GameRulesState.HeroSelection, Team.Spectator);
        await Task.Delay(Interval * 5, Ct);

        Assert.Equal(0, _screen.Calls);
    }

    [Fact]
    public async Task Hero_selection_is_scanned_into_ten_slots()
    {
        using var service = Service();
        var frames = new ConcurrentQueue<DraftFrame>();
        service.FrameCaptured += (_, frame) => frames.Enqueue(frame);

        Gsi(GameRulesState.HeroSelection);
        await WaitUntil(() => frames.Count >= 3);

        Assert.True(service.IsRunning);
        Assert.Equal(CaptureState.Capturing, service.Status.State);
        Assert.True(frames.TryPeek(out var frame));
        Assert.Equal(10, frame!.Slots.Count);
        Assert.Equal(SlotLayout.Default.CaptureRegion(_window.Client), frame.Region);
        Assert.All(frame.Slots, s => Assert.Equal(s.ScreenRect.Width * s.ScreenRect.Height * 4, s.Image.Pixels.Length));
        Assert.All(_screen.Regions, r => Assert.Equal(frame.Region, r));
        Assert.Same(frames.Last(), service.LastFrame);
    }

    [Fact]
    public async Task Capture_stops_within_a_second_of_hero_selection_ending()
    {
        using var service = Service();
        Gsi(GameRulesState.HeroSelection);
        await WaitUntil(() => _screen.Calls >= 2);

        var ended = Stopwatch.StartNew();
        Gsi(GameRulesState.StrategyTime);
        var callsAtEnd = _screen.Calls;
        await WaitUntil(() => !service.IsRunning, TimeSpan.FromSeconds(1));
        var stoppedAfter = ended.Elapsed;
        await Task.Delay(Interval * 5, Ct);

        Assert.True(stoppedAfter < TimeSpan.FromSeconds(1), $"stopped after {stoppedAfter.TotalMilliseconds:0} ms");
        Assert.InRange(_screen.Calls, callsAtEnd, callsAtEnd + 1); // at most one copy already in progress
        Assert.Equal(CaptureState.Idle, service.Status.State);
    }

    [Fact]
    public async Task A_copy_is_never_made_after_the_lease_ends()
    {
        // The window probe is slow, so the draft ends between the probe and the copy.
        using var service = Service();
        _window.BeforeAnswer = () => Gsi(GameRulesState.StrategyTime);

        Gsi(GameRulesState.HeroSelection);
        await WaitUntil(() => _window.Calls >= 1);
        await Task.Delay(Interval * 3, Ct);

        Assert.Equal(0, _screen.Calls);
    }

    [Fact]
    public async Task Capture_stops_when_game_data_stops_arriving()
    {
        var modes = new ModeController(_store, leaseTimeout: TimeSpan.FromMilliseconds(300));
        using var service = new DraftCaptureService(modes, _screen, _window, new SlotLayoutStore(_dir), interval: Interval);

        Gsi(GameRulesState.HeroSelection);
        await WaitUntil(() => _screen.Calls >= 1);
        await WaitUntil(() => !service.IsRunning, TimeSpan.FromSeconds(2));
        var calls = _screen.Calls;
        await Task.Delay(Interval * 4, Ct);

        Assert.Equal(calls, _screen.Calls);
    }

    [Fact]
    public async Task Nothing_is_captured_while_another_window_is_active()
    {
        using var service = Service();
        _window.Unavailable = "Paused while another window is active.";

        Gsi(GameRulesState.HeroSelection);
        await WaitUntil(() => _window.Calls >= 3);

        Assert.Equal(0, _screen.Calls);
        Assert.Equal(CaptureState.Paused, service.Status.State);
        Assert.Equal("Paused while another window is active.", service.Status.Detail);

        _window.Unavailable = null;
        await WaitUntil(() => _screen.Calls >= 1);
        Assert.Equal(CaptureState.Capturing, service.Status.State);
    }

    [Fact]
    public async Task A_black_copy_points_to_borderless_mode()
    {
        _screen.Brightness = 0;
        using var service = Service();

        Gsi(GameRulesState.HeroSelection);
        await WaitUntil(() => _screen.Calls >= 2);

        Assert.Equal(CaptureState.Paused, service.Status.State);
        Assert.Contains("Borderless Window", service.Status.Detail, StringComparison.Ordinal);
        Assert.Null(service.LastFrame);
    }

    [Fact]
    public async Task Rescan_captures_at_once()
    {
        using var service = new DraftCaptureService(_modes, _screen, _window, new SlotLayoutStore(_dir), interval: TimeSpan.FromSeconds(30));
        Gsi(GameRulesState.HeroSelection);
        await WaitUntil(() => _screen.Calls >= 1);

        service.RequestRescan();
        await WaitUntil(() => _screen.Calls >= 2, TimeSpan.FromSeconds(2));

        Assert.Equal(2, _screen.Calls);
    }

    [Fact]
    public async Task Capture_starts_again_for_the_next_draft()
    {
        using var service = Service();
        Gsi(GameRulesState.HeroSelection);
        await WaitUntil(() => _screen.Calls >= 1);
        Gsi(GameRulesState.GameInProgress);
        await WaitUntil(() => !service.IsRunning);
        var calls = _screen.Calls;

        Gsi(GameRulesState.HeroSelection);
        await WaitUntil(() => _screen.Calls > calls);

        Assert.True(service.IsRunning);
    }

    [Fact]
    public void Disposing_stops_everything()
    {
        var service = Service();
        Gsi(GameRulesState.HeroSelection);

        service.Dispose();
        var calls = _screen.Calls;
        Thread.Sleep(Interval * 4);

        Assert.False(service.IsRunning);
        Assert.Equal(calls, _screen.Calls);
    }

    private static async Task WaitUntil(Func<bool> condition, TimeSpan? timeout = null)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            if (limit.Elapsed > (timeout ?? TimeSpan.FromSeconds(5)))
            {
                throw new TimeoutException("Condition not met in time.");
            }

            await Task.Delay(5, Ct);
        }
    }

    private sealed class FakeScreen : IScreenCapture
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public byte Brightness { get; set; } = 120;

        public ConcurrentQueue<PixelRect> Regions { get; } = new();

        public ConcurrentQueue<DateTimeOffset> CallTimes { get; } = new();

        public byte[]? CaptureBgra(PixelRect region)
        {
            Interlocked.Increment(ref _calls);
            Regions.Enqueue(region);
            CallTimes.Enqueue(DateTimeOffset.UtcNow);
            return BgraImage.Filled(region.Width, region.Height, Brightness, Brightness, Brightness).Pixels;
        }
    }

    private sealed class FakeWindow : IGameWindowProbe
    {
        private int _calls;

        public PixelRect Client { get; } = new(0, 0, 3840, 2160);

        public int Calls => Volatile.Read(ref _calls);

        public string? Unavailable { get; set; }

        public Action? BeforeAnswer { get; set; }

        public (PixelRect? Client, string? Unavailable) Probe()
        {
            Interlocked.Increment(ref _calls);
            BeforeAnswer?.Invoke();
            return Unavailable is null ? (Client, null) : (null, Unavailable);
        }
    }
}

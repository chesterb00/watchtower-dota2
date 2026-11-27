using System.Collections.Concurrent;
using System.Diagnostics;
using Watchtower.App.Draft;
using Watchtower.Core.Overlay;
using Watchtower.Draft.Vision;
using Watchtower.Draft.Vision.Matching;
using Watchtower.Draft.Vision.Simulation;
using Watchtower.Gsi.Modes;
using Watchtower.Gsi.State;

namespace Watchtower.App.Tests;

/// <summary>
/// The whole draft path with the real 1 s scan interval: GSI hero selection → capture lease → screen
/// copies (a fake screen showing picks appear) → portrait recognition → scoring → panel content. Each pick
/// must reach the panel within 1.5 s of appearing on screen.
/// </summary>
public sealed class DraftEndToEndTests : IDisposable
{
    private readonly DraftTestWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task Picks_reach_the_panel_within_one_and_a_half_seconds()
    {
        var store = new GameStateStore();
        var modes = new ModeController(store);
        var screen = new FakeDraftScreen(_world);
        var layouts = new SlotLayoutStore(_world.Directory);
        using var capture = new DraftCaptureService(modes, screen, screen, layouts);
        var recognizer = new DraftRecognizer(() => DraftSide.Radiant, () => null)
        {
            Matcher = PortraitMatcher.FromIcons(_world.Portraits),
        };
        var assistant = _world.Assistant();
        using var pipeline = new DraftPipeline(capture, recognizer, assistant);
        var views = new ConcurrentQueue<(TimeSpan At, DraftView View)>();
        var clock = Stopwatch.StartNew();
        assistant.Updated += (_, view) => views.Enqueue((clock.Elapsed, view));

        store.Update(Gsi(GameRulesState.HeroSelection));
        var heartbeat = Heartbeat(store);
        await Until(() => views.Any(v => v.View.Positions.Count == 5), TimeSpan.FromSeconds(5));

        // Four picks at awkward moments between scans: Radiant (us) 1 and 3, Dire 2 and 4.
        (DraftSlot Slot, int Hero)[] picks =
        [
            (new DraftSlot(DraftSide.Radiant, 0), 1),
            (new DraftSlot(DraftSide.Dire, 1), 7),
            (new DraftSlot(DraftSide.Radiant, 2), 13),
            (new DraftSlot(DraftSide.Dire, 3), 19),
        ];
        var random = new Random(3);
        var latencies = new List<TimeSpan>();
        foreach (var (slot, hero) in picks)
        {
            await Task.Delay(random.Next(50, 900), TestContext.Current.CancellationToken);
            var shownAt = clock.Elapsed;
            screen.Show(slot, hero);
            await Until(() => views.Any(v => v.At > shownAt && v.View.Allies.Concat(v.View.Enemies).Any(c => c.Id == hero)), TimeSpan.FromSeconds(4));
            latencies.Add(views.First(v => v.At > shownAt && v.View.Allies.Concat(v.View.Enemies).Any(c => c.Id == hero)).At - shownAt);
        }

        var final = views.Last().View;
        TestContext.Current.TestOutputHelper?.WriteLine($"Pick → panel: {string.Join(", ", latencies.Select(l => $"{l.TotalMilliseconds:0} ms"))}");
        Assert.All(latencies, l => Assert.True(l <= TimeSpan.FromSeconds(1.5), $"{l.TotalMilliseconds:0} ms"));
        Assert.Equal([1, 13], final.Allies.Select(c => c.Id));
        Assert.Equal([7, 19], final.Enemies.Select(c => c.Id));
        Assert.DoesNotContain(final.Positions.SelectMany(p => p.Rows), r => r.HeroId is 1 or 7 or 13 or 19);
        Assert.False(final.IsBlind);

        // Hero selection ends: capture stops at once.
        heartbeat.Cancel();
        store.Update(Gsi(GameRulesState.StrategyTime));
        await Until(() => !capture.IsRunning, TimeSpan.FromSeconds(1));
        var copies = screen.Copies;
        await Task.Delay(1200, TestContext.Current.CancellationToken);
        Assert.Equal(copies, screen.Copies);
    }

    /// <summary>GSI sends a payload at least every few seconds; keep the capture lease fresh like Dota does.</summary>
    private static CancellationTokenSource Heartbeat(GameStateStore store)
    {
        var cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                await Task.Delay(500);
                if (!cts.IsCancellationRequested)
                {
                    store.Update(Gsi(GameRulesState.HeroSelection));
                }
            }
        });
        return cts;
    }

    private static GameState Gsi(GameRulesState state) => new(
        DateTimeOffset.UtcNow,
        null,
        new MapState("start", "0", 0, 0, true, false, 0, 0, state, null, false, null, null, null, null),
        new PlayerInfo(Team.Radiant, "playing"),
        null,
        null,
        []);

    private static async Task Until(Func<bool> condition, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > timeout)
            {
                throw new TimeoutException("Condition not met in time.");
            }

            await Task.Delay(5);
        }
    }

    /// <summary>A 1920×1080 "Dota" whose top bar shows the picks made so far.</summary>
    private sealed class FakeDraftScreen(DraftTestWorld world) : IScreenCapture, IGameWindowProbe
    {
        private static readonly PixelRect Client = new(0, 0, 1920, 1080);
        private readonly ConcurrentDictionary<DraftSlot, int> _picks = new();
        private int _copies;

        public int Copies => Volatile.Read(ref _copies);

        public void Show(DraftSlot slot, int hero) => _picks[slot] = hero;

        public (PixelRect? Client, string? Unavailable) Probe() => (Client, null);

        public byte[]? CaptureBgra(PixelRect region)
        {
            var copy = Interlocked.Increment(ref _copies);
            var strip = SyntheticSlots.Empty(region.Width, region.Height, copy);
            foreach (var (slot, hero) in _picks)
            {
                var rect = SlotLayout.Default.SlotRect(Client, slot);
                var icon = world.Portraits.Single(p => p.Id == hero).Icon;
                var portrait = SyntheticSlots.Portrait(icon, new SlotRender { Width = rect.Width, Height = rect.Height, Noise = 2 }, copy);
                for (var y = 0; y < rect.Height; y++)
                {
                    Buffer.BlockCopy(portrait.Pixels, y * rect.Width * 4, strip.Pixels, ((((rect.Y - region.Y) + y) * region.Width) + (rect.X - region.X)) * 4, rect.Width * 4);
                }
            }

            return strip.Pixels;
        }
    }
}

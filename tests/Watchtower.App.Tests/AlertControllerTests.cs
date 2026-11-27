using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.App.Overlays;
using Watchtower.Core.Configuration;
using Watchtower.Core.Hotkeys;
using Watchtower.Core.Overlay;
using Watchtower.Gsi;
using Watchtower.Gsi.State;
using Watchtower.Gsi.Steam;
using Watchtower.Timers;
using Watchtower.Timers.Config;

namespace Watchtower.App.Tests;

/// <summary>GSI clock → scheduler → sink, with a recording sink instead of speakers.</summary>
public sealed class AlertControllerTests : IDisposable
{
    private static readonly PixelRect OffScreen = new(-30_000, -30_000, 1920, 1080);
    private readonly string _configDir = Directory.CreateTempSubdirectory("watchtower-alerts-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_configDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Default_phrases_are_prerendered_for_speaking_timers_only()
    {
        var phrases = AlertController.PhrasesFor(TimerConfigLoader.Defaults).ToList();

        Assert.Contains("Power in 30 seconds.", phrases);
        Assert.Contains("Wisdom in 1 minute.", phrases);
        Assert.Contains("Tormentor in 10 seconds.", phrases);
        Assert.Contains("Roshan is up.", phrases);
        Assert.DoesNotContain(phrases, p => p.StartsWith("Bounty", StringComparison.Ordinal) || p.StartsWith("Stack", StringComparison.Ordinal));
    }

    [Fact]
    public void Game_clock_crossing_a_lead_time_sends_alerts() => RunSta(async () =>
    {
        using var harness = Create();
        harness.Gsi.Store.Update(State(329));
        await Flush();
        harness.Alerts.Tick();

        harness.Gsi.Store.Update(State(331));
        await Flush();
        harness.Alerts.Tick();

        var batch = Assert.Single(harness.Sink.Batches);
        Assert.Equal(new[] { "power", "lotus" }, batch.Select(a => a.TimerId));
        Assert.Contains("Power in 30 seconds.", harness.Sink.Prewarmed);
    });

    [Fact]
    public void Roshan_kill_hotkey_schedules_respawn_alerts() => RunSta(async () =>
    {
        using var harness = Create();
        harness.Gsi.Store.Update(State(1200));
        await Flush();
        harness.Hud.HandleHotkey(HotkeyAction.RoshanKilled);

        harness.Gsi.Store.Update(State(1619));
        await Flush();
        harness.Alerts.Tick();
        harness.Gsi.Store.Update(State(1621));
        await Flush();
        harness.Alerts.Tick();

        Assert.Contains(harness.Sink.Batches.SelectMany(b => b), a => a.TimerId == "roshan" && a.LeadSeconds == 60);
    });

    private Harness Create()
    {
        var timers = new TimerConfigStore(_configDir);
        timers.Start(watch: false);
        var gsi = new GsiService(
            new GsiServiceOptions(47997, new string('c', 32), null, Path.GetTempPath()),
            new SteamLocator(new NoRoots()),
            isDotaWindowOpen: null,
            NullLoggerFactory.Instance);
        var overlays = new OverlayManager(gsi, new AppSettings(), () => { }, NullLogger.Instance, new OverlayEnvironment(() => 0, () => OffScreen));
        var hud = new HudController(gsi, timers, overlays.Hud, NullLogger.Instance);
        var sink = new RecordingSink();
        var alerts = new AlertController(hud, timers, sink, NullLogger.Instance);
        return new Harness(gsi, overlays, hud, alerts, sink, timers);
    }

    private static GameState State(int clock) => new(
        DateTimeOffset.UtcNow,
        null,
        new MapState("start", "8000000002", clock + 90, clock, true, false, 0, 0, GameRulesState.GameInProgress, null, false, null, null, null, null),
        new PlayerInfo(Team.Dire, "playing"),
        null,
        null,
        []);

    private static async Task Flush()
    {
        for (var i = 0; i < 3; i++)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
    }

    private static void RunSta(Func<Task> test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(async () =>
            {
                try
                {
                    await test();
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    frame.Continue = false;
                }
            });
            Dispatcher.PushFrame(frame);
            Dispatcher.CurrentDispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private sealed class RecordingSink : IAlertSink
    {
        public List<IReadOnlyList<AlertEvent>> Batches { get; } = [];

        public List<string> Prewarmed { get; } = [];

        public void Enqueue(IReadOnlyList<AlertEvent> alerts) => Batches.Add(alerts);

        public void Prewarm(IEnumerable<string> phrases) => Prewarmed.AddRange(phrases);
    }

    private sealed record Harness(GsiService Gsi, OverlayManager Overlays, HudController Hud, AlertController Alerts, RecordingSink Sink, TimerConfigStore Timers) : IDisposable
    {
        public void Dispose()
        {
            Alerts.Dispose();
            Hud.Dispose();
            Overlays.Dispose();
            Timers.Dispose();
        }
    }

    private sealed class NoRoots : ISteamRootProvider
    {
        public IEnumerable<string> GetSteamRoots() => [];
    }
}

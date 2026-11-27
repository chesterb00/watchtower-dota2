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
using Watchtower.Timers.Config;

namespace Watchtower.App.Tests;

/// <summary>End-to-end: GSI states in, HUD rows out (real windows, positioned off-screen).</summary>
public sealed class HudControllerTests : IDisposable
{
    private static readonly PixelRect OffScreen = new(-30_000, -30_000, 1920, 1080);
    private readonly string _configDir = Directory.CreateTempSubdirectory("watchtower-hud-").FullName;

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
    public void In_game_hud_shows_the_clock_and_soonest_timers() => RunSta(async () =>
    {
        using var harness = Create();
        harness.Gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 359, daytime: true));
        await Flush();

        Assert.True(harness.Overlays.Hud.IsVisible);
        Assert.Equal("5:59", harness.Overlays.Hud.ClockDisplay);
        var rows = harness.Overlays.Hud.Rows;
        Assert.Equal(new[] { "Lotus", "Power" }, rows.Take(2).Select(r => r.Label));
        Assert.Equal("0:01", rows[0].Value);
        Assert.Equal("Tormentor", rows[^2].Label);
        Assert.Equal("Radiant", rows[^2].Detail);
        Assert.Equal("Top pit", rows[^1].Detail);
    });

    [Fact]
    public void Strategy_time_previews_timers_from_the_pre_game_horn() => RunSta(async () =>
    {
        using var harness = Create();
        harness.Gsi.Store.Update(State(GameRulesState.StrategyTime, clock: 0, daytime: true));
        await Flush();

        Assert.Equal("--:--", harness.Overlays.Hud.ClockDisplay);
        Assert.Contains("Strategy time", harness.Overlays.Hud.StatusDisplay, StringComparison.Ordinal);
        Assert.Equal("1:30", harness.Overlays.Hud.Rows.Single(r => r.Label == "Bounty").Value);
    });

    [Fact]
    public void Turbo_switches_timer_values_and_resets_when_the_match_ends() => RunSta(async () =>
    {
        using var harness = Create();
        var turboEvents = new List<bool>();
        harness.Hud.TurboChanged += (_, on) => turboEvents.Add(on);
        harness.Gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 50, daytime: true));
        await Flush();
        Assert.Equal("2:10", harness.Overlays.Hud.Rows.Single(r => r.Label == "Lotus").Value);

        harness.Hud.Turbo = true;
        await Flush();
        Assert.Equal("0:40", harness.Overlays.Hud.Rows.Single(r => r.Label == "Lotus").Value);

        harness.Gsi.Store.Update(State(GameRulesState.PostGame, clock: 1800, daytime: true));
        await Flush();
        Assert.False(harness.Hud.Turbo);
        Assert.Equal(new[] { true, false }, turboEvents);
    });

    [Fact]
    public void Paused_games_show_paused_and_a_frozen_clock() => RunSta(async () =>
    {
        using var harness = Create();
        harness.Gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 180, daytime: true, paused: true));
        await Flush();

        Assert.Equal("3:00", harness.Overlays.Hud.ClockDisplay);
        Assert.Equal("Paused", harness.Overlays.Hud.StatusDisplay);
    });

    [Fact]
    public void Roshan_hotkey_records_a_kill_with_window_and_aegis_and_undo_reverts_it() => RunSta(async () =>
    {
        using var harness = Create();
        harness.Gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 1200, daytime: true));
        await Flush();

        var message = harness.Hud.HandleHotkey(HotkeyAction.RoshanKilled);
        await Flush();
        Assert.Equal("Roshan kill #1 at 20:00 · back 28:00–31:00 · Aegis until 25:00", message);
        var rows = harness.Overlays.Hud.Rows;
        Assert.Equal("8:00", rows.Single(r => r.Label == "Roshan").Value);
        Assert.Equal("5:00", rows.Single(r => r.Label == "Aegis").Value);
        Assert.Equal(message, harness.Overlays.Hud.StatusDisplay);

        Assert.StartsWith("Roshan is already down", harness.Hud.HandleHotkey(HotkeyAction.RoshanKilled), StringComparison.Ordinal);
        Assert.Single(harness.Hud.Objectives.Kills);

        Assert.Equal("Undid Roshan kill at 20:00.", harness.Hud.HandleHotkey(HotkeyAction.Undo));
        await Flush();
        Assert.Equal("alive", harness.Overlays.Hud.Rows.Single(r => r.Label == "Roshan").Value);
        Assert.Equal("Nothing to undo.", harness.Hud.HandleHotkey(HotkeyAction.Undo));
    });

    [Fact]
    public void Tormentor_hotkey_is_refused_before_the_first_spawn() => RunSta(async () =>
    {
        using var harness = Create();
        harness.Gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 600, daytime: true));
        await Flush();

        Assert.Equal("Tormentor isn't up yet (first spawn 15:00).", harness.Hud.HandleHotkey(HotkeyAction.TormentorKilled));

        harness.Gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 1000, daytime: true));
        await Flush();
        Assert.Equal("Tormentor killed at 16:40 · back at 26:40", harness.Hud.HandleHotkey(HotkeyAction.TormentorKilled));
    });

    [Fact]
    public void Kills_need_a_running_clock() => RunSta(async () =>
    {
        using var harness = Create();
        harness.Gsi.Store.Update(State(GameRulesState.StrategyTime, clock: 0, daytime: true));
        await Flush();

        Assert.StartsWith("No game clock yet", harness.Hud.HandleHotkey(HotkeyAction.RoshanKilled), StringComparison.Ordinal);
    });

    [Fact]
    public void Roshan_kill_events_from_game_data_are_used_and_merged_with_hotkey_presses() => RunSta(async () =>
    {
        using var harness = Create();
        // Pre-game lasted 90 s, so game_time = clock + 90.
        harness.Gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 1205, daytime: true, gameTime: 1295));
        await Flush();
        harness.Hud.HandleHotkey(HotkeyAction.RoshanKilled); // pressed at 20:05

        harness.Gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 1206, daytime: true, gameTime: 1296,
            events: [new GsiEvent("roshan_killed", 1290, "radiant")]));
        await Flush();

        var kill = Assert.Single(harness.Hud.Objectives.Kills);
        Assert.Equal(1200, kill.Clock); // exact time from game data
        Assert.Equal(Watchtower.Timers.ObjectiveSource.GameData, kill.Source);
    });

    [Fact]
    public void A_new_draft_clears_kills_from_the_previous_match() => RunSta(async () =>
    {
        using var harness = Create();
        harness.Gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 1200, daytime: true));
        await Flush();
        harness.Hud.HandleHotkey(HotkeyAction.RoshanKilled);

        harness.Gsi.Store.Update(State(GameRulesState.HeroSelection, clock: 0, daytime: true));
        await Flush();

        Assert.Empty(harness.Hud.Objectives.Kills);
    });

    private Harness Create()
    {
        var timers = new TimerConfigStore(_configDir);
        timers.Start(watch: false);
        var gsi = new GsiService(
            new GsiServiceOptions(47998, new string('b', 32), null, Path.GetTempPath()),
            new SteamLocator(new NoRoots()),
            isDotaWindowOpen: null,
            NullLoggerFactory.Instance);
        var overlays = new OverlayManager(gsi, new AppSettings(), () => { }, NullLogger.Instance, new OverlayEnvironment(() => 0, () => OffScreen));
        var hud = new HudController(gsi, timers, overlays.Hud, NullLogger.Instance);
        return new Harness(gsi, overlays, hud, timers);
    }

    private static GameState State(
        GameRulesState state,
        int clock,
        bool daytime,
        bool paused = false,
        int? gameTime = null,
        IReadOnlyList<GsiEvent>? events = null) => new(
        DateTimeOffset.UtcNow,
        null,
        new MapState("start", "8000000001", gameTime ?? clock + 90, clock, daytime, false, 0, 0, state, null, paused, null, null, null, null),
        new PlayerInfo(Team.Radiant, "playing"),
        null,
        null,
        events ?? []);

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

    private sealed record Harness(GsiService Gsi, OverlayManager Overlays, HudController Hud, TimerConfigStore Timers) : IDisposable
    {
        public void Dispose()
        {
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

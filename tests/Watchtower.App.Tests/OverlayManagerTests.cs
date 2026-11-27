using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using Watchtower.App.Overlays;
using Watchtower.Core.Configuration;
using Watchtower.Core.Overlay;
using Watchtower.Gsi;
using Watchtower.Gsi.State;
using Watchtower.Gsi.Steam;

namespace Watchtower.App.Tests;

/// <summary>
/// Drives the real OverlayManager with GSI states. The "screen" is an off-screen rectangle and no Dota
/// window exists, so nothing appears on the user's display.
/// </summary>
public sealed class OverlayManagerTests
{
    private static readonly PixelRect OffScreen = new(-30_000, -30_000, 1920, 1080);

    [Fact]
    public void Shows_the_draft_panel_then_the_hud_then_nothing_as_the_match_progresses() => RunSta(async () =>
    {
        var (manager, gsi) = Create(new AppSettings());
        using (manager)
        {
            Assert.False(manager.Hud.IsVisible);
            Assert.False(manager.Draft.IsVisible);

            gsi.Store.Update(State(GameRulesState.HeroSelection));
            await Flush();
            Assert.True(manager.Draft.IsVisible);
            Assert.False(manager.Hud.IsVisible);

            gsi.Store.Update(State(GameRulesState.PreGame, clock: -75));
            await Flush();
            Assert.False(manager.Draft.IsVisible);
            Assert.True(manager.Hud.IsVisible);

            gsi.Store.Update(State(GameRulesState.PostGame));
            await Flush();
            Assert.False(manager.Hud.IsVisible);
            Assert.False(manager.Draft.IsVisible);
        }
    });

    [Fact]
    public void Hud_is_placed_top_right_of_the_game_area() => RunSta(async () =>
    {
        var (manager, gsi) = Create(new AppSettings());
        using (manager)
        {
            gsi.Store.Update(State(GameRulesState.GameInProgress, clock: 600));
            await Flush();

            var bounds = manager.Hud.PhysicalBounds!.Value;
            var expected = OverlayLayout.DefaultPosition(OverlayKind.Hud, OffScreen, new PixelSize(bounds.Width, bounds.Height));
            Assert.Equal(expected, (bounds.X, bounds.Y));
        }
    });

    [Fact]
    public void Unlocking_shows_both_previews_even_without_a_match_and_relocking_hides_them() => RunSta(async () =>
    {
        var saves = 0;
        var (manager, _) = Create(new AppSettings(), () => saves++);
        using (manager)
        {
            manager.SetUnlocked(true);
            await Flush();
            Assert.True(manager.Hud.IsVisible);
            Assert.True(manager.Draft.IsVisible);
            Assert.True(manager.Hud.IsUnlocked);

            manager.SetUnlocked(false);
            await Flush();
            Assert.False(manager.Hud.IsVisible);
            Assert.False(manager.Draft.IsVisible);
            Assert.Equal(1, saves);
        }
    });

    [Fact]
    public void Saved_position_is_used_for_the_matching_resolution() => RunSta(async () =>
    {
        var settings = new AppSettings();
        settings.Overlay.Positions[OverlayLayout.PositionKey(OverlayKind.Hud, OffScreen)] = new OverlayPositionSetting { X = 0.25, Y = 0.5 };
        var (manager, gsi) = Create(settings);
        using (manager)
        {
            gsi.Store.Update(State(GameRulesState.GameInProgress));
            await Flush();

            var bounds = manager.Hud.PhysicalBounds!.Value;
            Assert.Equal(OffScreen.X + 480, bounds.X);
            Assert.Equal(OffScreen.Y + 540, bounds.Y);
        }
    });

    private static (OverlayManager Manager, GsiService Gsi) Create(AppSettings settings, Action? save = null)
    {
        var gsi = new GsiService(
            new GsiServiceOptions(47999, new string('a', 32), null, System.IO.Path.GetTempPath()),
            new SteamLocator(new NoRoots()),
            isDotaWindowOpen: null,
            NullLoggerFactory.Instance);
        var manager = new OverlayManager(gsi, settings, save ?? (() => { }), NullLogger.Instance, new OverlayEnvironment(() => 0, () => OffScreen));
        return (manager, gsi);
    }

    private static GameState State(GameRulesState state, int clock = 0) => new(
        DateTimeOffset.UtcNow,
        null,
        new MapState("start", "0", 0, clock, true, false, 0, 0, state, null, false, null, null, null, null),
        new PlayerInfo(Team.Radiant, "playing"),
        null,
        null,
        []);

    /// <summary>Lets queued dispatcher work (mode changes, layout) run.</summary>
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

    private sealed class NoRoots : ISteamRootProvider
    {
        public IEnumerable<string> GetSteamRoots() => [];
    }
}

using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Threading;
using Watchtower.App.Overlays;
using Watchtower.Interop;

namespace Watchtower.App.Tests;

/// <summary>
/// Creates real overlay windows (off-screen) and checks the properties that keep them out of the way:
/// click-through, never activated, not in Alt+Tab, topmost, and showing one never moves keyboard focus.
/// </summary>
public sealed class OverlayWindowTests
{
    [Fact]
    public void Locked_overlay_is_click_through_non_activating_topmost_tool_window() => RunSta(() =>
    {
        var window = new HudOverlayWindow();
        window.Show();
        try
        {
            var style = OverlayWindowInterop.GetStyleInfo(window.Handle);

            Assert.True(style.ClickThrough, "WS_EX_TRANSPARENT");
            Assert.True(style.NoActivate, "WS_EX_NOACTIVATE");
            Assert.True(style.ToolWindow, "WS_EX_TOOLWINDOW (no Alt+Tab)");
            Assert.True(style.Layered, "WS_EX_LAYERED");
            Assert.True(style.Topmost, "WS_EX_TOPMOST");
            Assert.True(OverlayWindowInterop.IsOwnedByCurrentProcess(window.Handle));
            Assert.False(window.ShowInTaskbar);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Showing_and_moving_overlays_never_changes_the_foreground_window() => RunSta(() =>
    {
        var before = GameWindow.GetForegroundWindow();
        var hud = new HudOverlayWindow();
        var draft = new DraftOverlayWindow();
        hud.Show();
        draft.Show();
        try
        {
            hud.MoveTo(-9000, -9000);
            hud.KeepTopmost();
            draft.SetContentScale(2);
            draft.UpdateLayout();

            Assert.False(hud.IsActive);
            Assert.False(draft.IsActive);
            Assert.Equal(before, GameWindow.GetForegroundWindow());
        }
        finally
        {
            hud.Close();
            draft.Close();
        }
    });

    [Fact]
    public void Unlocking_accepts_the_mouse_but_still_never_activates_and_relocking_restores_click_through() => RunSta(() =>
    {
        var window = new DraftOverlayWindow();
        window.Show();
        try
        {
            window.SetUnlocked(true);
            var unlocked = OverlayWindowInterop.GetStyleInfo(window.Handle);
            Assert.False(unlocked.ClickThrough);
            Assert.True(unlocked.NoActivate);

            window.SetUnlocked(false);
            Assert.True(OverlayWindowInterop.GetStyleInfo(window.Handle).ClickThrough);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Overlays_are_hidden_from_screen_capture_by_default_and_can_be_made_visible() => RunSta(() =>
    {
        var window = new HudOverlayWindow();
        window.Show();
        try
        {
            Assert.True(OverlayWindowInterop.IsExcludedFromCapture(window.Handle));

            window.SetHideFromCapture(false);
            Assert.False(OverlayWindowInterop.IsExcludedFromCapture(window.Handle));

            window.SetHideFromCapture(true);
            Assert.True(OverlayWindowInterop.IsExcludedFromCapture(window.Handle));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Overlay_previews_render_to_images() => RunSta(() =>
    {
        // Renders the overlays' own visuals (no screen capture) for visual review in TestResults.
        var output = Path.Combine(AppContext.BaseDirectory, "overlay-previews");
        Directory.CreateDirectory(output);

        var hud = new HudOverlayWindow();
        var clock = (14 * 60) + 51.4; // 14:51, night: Tormentor about to spawn on the Dire side
        var rows = Watchtower.Timers.TimerEngine.Evaluate(
            Watchtower.Timers.Config.TimerConfigLoader.Defaults,
            new Watchtower.Timers.TimerContext(clock, Turbo: false, GsiDaytime: false, NightstalkerNight: false));
        hud.ShowHud(Watchtower.Timers.GameTime.FormatClock(clock), turbo: false, muted: false, status: null, rows);
        var draft = new DraftOverlayWindow();
        draft.ShowState("Hero selection", "Your team: Dire");
        draft.ShowPreview("Unlocked: drag to move. Lock again from the tray.");
        draft.SetUnlocked(true);
        foreach (var (window, name) in new (OverlayWindowBase, string)[] { (hud, "hud"), (draft, "draft-unlocked") })
        {
            window.Show();
            window.SetContentScale(1); // the bitmap below is rendered at 2x (192 dpi)
            window.UpdateLayout();
            var root = (System.Windows.FrameworkElement)window.Content;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth * 2), (int)Math.Ceiling(root.ActualHeight * 2), 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(output, $"{name}.png")))
            {
                encoder.Save(file);
            }

            Assert.True(new FileInfo(Path.Combine(output, $"{name}.png")).Length > 1000);
            window.Close();
        }
    });

    [Fact]
    public void Content_scale_changes_the_physical_size() => RunSta(() =>
    {
        var window = new HudOverlayWindow();
        window.Show();
        try
        {
            window.SetContentScale(1);
            window.UpdateLayout();
            var small = window.PhysicalBounds!.Value;

            window.SetContentScale(2);
            window.UpdateLayout();
            var large = window.PhysicalBounds!.Value;

            Assert.InRange(large.Width, small.Width * 1.8, small.Width * 2.2);
            Assert.InRange(large.Height, small.Height * 1.8, small.Height * 2.2);
        }
        finally
        {
            window.Close();
        }
    });

    private static void RunSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}

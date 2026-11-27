using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Watchtower.App.Draft;
using Watchtower.App.Overlays;
using Watchtower.Core.Overlay;
using Watchtower.Draft.Vision;
using Watchtower.Draft.Vision.Simulation;
using Watchtower.Gsi.Modes;
using Watchtower.Gsi.State;
using Watchtower.Interop;

namespace Watchtower.App.Tests;

/// <summary>
/// The draft panel as the overlay draws it: content, interactive mode (clickable, never focused) and where
/// it sits on the screen. Set WATCHTOWER_SNAPSHOT_DIR to also write PNGs of the panel and the placement.
/// </summary>
public sealed class DraftOverlayTests : IDisposable
{
    private readonly DraftTestWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public void The_panel_shows_picks_positions_and_suggestions() => RunSta(() =>
    {
        var assistant = _world.Assistant();
        assistant.Preview();
        var window = OffScreen(new DraftOverlayWindow());
        try
        {
            var view = assistant.Build([1, 12], [7, 23], null);
            window.ShowView(view, [2]);
            window.ShowState("Hero selection", "Your team: Radiant");
            window.ShowCapture("Reading the top bar · 12 scans · 3 ms");
            window.UpdateLayout();

            var texts = Texts(window).ToList();
            Assert.Contains(texts, t => t.StartsWith("1 · Safe lane", StringComparison.Ordinal) && t.Contains("Hero 1", StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("vs Hero 7", StringComparison.Ordinal) || t.Contains("vs Hero 23", StringComparison.Ordinal) || t.StartsWith("Even matchups", StringComparison.Ordinal));
            Assert.Equal(view, window.View);
            Assert.Equal(3 * 3, CountRows(window)); // 3 open positions × 3 suggestions
            Snapshot(window, "draft-panel.png");
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Interactive_mode_is_clickable_but_never_takes_focus() => RunSta(() =>
    {
        var before = GameWindow.GetForegroundWindow();
        var window = OffScreen(new DraftOverlayWindow());
        try
        {
            Assert.True(OverlayWindowInterop.GetStyleInfo(window.Handle).ClickThrough);

            window.SetInteractive(true);
            var interactive = OverlayWindowInterop.GetStyleInfo(window.Handle);
            window.SetInteractive(false);
            var locked = OverlayWindowInterop.GetStyleInfo(window.Handle);

            Assert.False(interactive.ClickThrough);
            Assert.True(interactive.NoActivate);
            Assert.True(interactive.Topmost);
            Assert.True(locked.ClickThrough);
            Assert.False(window.IsActive);
            Assert.Equal(before, GameWindow.GetForegroundWindow());
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Interactive_buttons_raise_view_changes() => RunSta(() =>
    {
        var window = OffScreen(new DraftOverlayWindow());
        try
        {
            var compact = 0;
            var pins = new List<int>();
            window.CompactToggled += (_, _) => compact++;
            window.PinToggled += (_, p) => pins.Add(p);
            window.SetInteractive(true);
            window.UpdateLayout();

            var buttons = Descendants<System.Windows.Controls.Primitives.ToggleButton>(window).ToList();
            buttons.First(b => (string)b.Content == "Compact").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            buttons.First(b => (string)b.Content == "3").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

            Assert.Equal(1, compact);
            Assert.Equal([3], pins);
            Assert.All(buttons, b => Assert.False(b.Focusable));
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void The_panel_stays_clear_of_the_top_bar_at_common_resolutions() => RunSta(() =>
    {
        foreach (var (width, height) in new[] { (1920, 1080), (2560, 1440), (3840, 2160), (3440, 1440) })
        {
            var store = new SlotLayoutStore(_world.Directory);
            using var capture = new DraftCaptureService(new ModeController(new GameStateStore()), new NoScreen(), new NoWindow(), store);
            var window = new CalibrationWindow(store, capture, _world.Assistant(), _world.Settings)
            {
                Left = -20000,
                Top = -20000,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowActivated = false,
            };
            window.Show();
            try
            {
                var client = new PixelRect(0, 0, width, height);
                window.ShowImage(Screenshot(client), client, "synthetic", isScreenshot: true);
                window.SetPanelPreview(true);

                var panel = window.PanelBounds!.Value;
                var topBar = SlotLayout.Default.CaptureRegion(client);
                Assert.True(panel.Y >= topBar.Bottom, $"{width}x{height}: panel top {panel.Y} overlaps the top bar (ends {topBar.Bottom})");
                Assert.True(panel.X >= width * 0.7, $"{width}x{height}: panel starts at x {panel.X}, into the middle of the screen");
                Assert.True(panel.Bottom <= height * 0.75, $"{width}x{height}: panel reaches {panel.Bottom} of {height}");
                if (width == 3840)
                {
                    Snapshot(window, "draft-placement-4k.png");
                }
            }
            finally
            {
                window.Close();
            }
        }
    });

    private static BgraImage Screenshot(PixelRect client)
    {
        var image = SyntheticSlots.Empty(client.Width, client.Height, 1);
        var portraits = SyntheticPortraits.Make(10);
        var i = 0;
        foreach (var slot in DraftSlot.All)
        {
            var rect = SlotLayout.Default.SlotRect(client, slot);
            var portrait = SyntheticSlots.Portrait(portraits[i++].Icon, new SlotRender { Width = rect.Width, Height = rect.Height, Noise = 1 }, i);
            for (var y = 0; y < rect.Height; y++)
            {
                Buffer.BlockCopy(portrait.Pixels, y * rect.Width * 4, image.Pixels, (((rect.Y + y) * client.Width) + rect.X) * 4, rect.Width * 4);
            }
        }

        return image;
    }

    private static T OffScreen<T>(T window)
        where T : OverlayWindowBase
    {
        window.Show();
        window.MoveTo(-20000, -20000);
        return window;
    }

    private static int CountRows(DependencyObject root) =>
        Descendants<Grid>(root).Count(g => g.ColumnDefinitions.Count == 3);

    private static IEnumerable<string> Texts(DependencyObject root) =>
        Descendants<TextBlock>(root).Select(t => string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)) is { Length: > 0 } runs ? runs : t.Text);

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var nested in Descendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static void Snapshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("WATCHTOWER_SNAPSHOT_DIR") is not { Length: > 0 } dir)
        {
            return;
        }

        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(dir);
        using var file = File.Create(Path.Combine(dir, name));
        encoder.Save(file);
    }

    private static void RunSta(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(() =>
            {
                try
                {
                    test();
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

    private sealed class NoScreen : IScreenCapture
    {
        public byte[]? CaptureBgra(PixelRect region) => throw new InvalidOperationException("must not capture");
    }

    private sealed class NoWindow : IGameWindowProbe
    {
        public (PixelRect? Client, string? Unavailable) Probe() => (null, "test");
    }
}

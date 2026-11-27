using System.IO;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Watchtower.Core.Overlay;
using Watchtower.Draft.Vision;
using Watchtower.Interop;

namespace Watchtower.App.Tests;

/// <summary>
/// The real desktop copy: it sees what is on screen, never Watchtower's own overlays (they are excluded
/// from capture), and copying the 4K top-bar strip is cheap enough for the 3 % CPU budget. A small test
/// window flashes in the bottom-right corner for under a second.
/// </summary>
public sealed class ScreenCaptureTests
{
    private static readonly Color Magenta = Color.FromRgb(255, 0, 255);
    private static readonly Color Green = Color.FromRgb(0, 200, 0);

    [Fact]
    public void Copies_what_is_on_screen() => RunSta(async () =>
    {
        var target = ShowSquare(Magenta, excluded: false);
        try
        {
            await Task.Delay(400);
            var rect = Centre(OverlayWindowInterop.GetBounds(new WindowInteropHelper(target).Handle)!.Value, 40);

            var pixels = ScreenCapture.CaptureBgra(rect);

            Assert.NotNull(pixels);
            AssertMostly(pixels!, Magenta);
        }
        finally
        {
            target.Close();
        }
    });

    [Fact]
    public void Overlays_hidden_from_capture_never_appear_in_a_copy() => RunSta(async () =>
    {
        var target = ShowSquare(Magenta, excluded: false);
        var overlay = ShowSquare(Green, excluded: true);
        try
        {
            await Task.Delay(400);
            var overlayHandle = new WindowInteropHelper(overlay).Handle;
            Assert.True(OverlayWindowInterop.IsExcludedFromCapture(overlayHandle));
            var rect = Centre(OverlayWindowInterop.GetBounds(overlayHandle)!.Value, 40);

            var pixels = ScreenCapture.CaptureBgra(rect);

            AssertMostly(pixels!, Magenta); // the window underneath, not the green overlay on top
        }
        finally
        {
            overlay.Close();
            target.Close();
        }
    });

    [Fact]
    public void Copying_the_4K_top_bar_fits_the_CPU_budget()
    {
        var region = SlotLayout.Default.CaptureRegion(new PixelRect(0, 0, 3840, 2160));
        ScreenCapture.CaptureBgra(region); // warm up
        var process = Process.GetCurrentProcess();
        var cpuBefore = process.TotalProcessorTime;
        var watch = Stopwatch.StartNew();
        const int Copies = 20;
        for (var i = 0; i < Copies; i++)
        {
            Assert.NotNull(ScreenCapture.CaptureBgra(region));
        }

        watch.Stop();
        process.Refresh();
        var cpuPerCopy = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds / Copies;
        var wallPerCopy = watch.Elapsed.TotalMilliseconds / Copies;
        var cpuPercent = cpuPerCopy / DraftCaptureService.DefaultInterval.TotalMilliseconds * 100;

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{region.Width}x{region.Height}: {wallPerCopy:0.0} ms wall, {cpuPerCopy:0.0} ms CPU per copy = {cpuPercent:0.00} % of one core at one copy per {DraftCaptureService.DefaultInterval.TotalSeconds} s");
        Assert.True(cpuPercent < 1.5, $"{cpuPercent:0.00} % CPU ({cpuPerCopy:0.0} ms per copy)");
        Assert.True(wallPerCopy < 100, $"{wallPerCopy:0.0} ms per copy");
    }

    [Fact]
    public async Task A_full_4K_scan_through_the_service_fits_the_CPU_budget()
    {
        // The real desktop copy plus slicing and hashing, driven by real GSI hero-selection states.
        var store = new Watchtower.Gsi.State.GameStateStore();
        var modes = new Watchtower.Gsi.Modes.ModeController(store);
        var dir = Directory.CreateTempSubdirectory("watchtower-scan-").FullName;
        try
        {
            using var service = new DraftCaptureService(modes, new Draft.DesktopCapture(), new FullScreen4K(), new SlotLayoutStore(dir), interval: TimeSpan.FromMilliseconds(10));
            var scans = 0;
            service.FrameCaptured += (_, _) => Interlocked.Increment(ref scans);
            var process = Process.GetCurrentProcess();
            var cpuBefore = process.TotalProcessorTime;

            store.Update(HeroSelection());
            await Task.Delay(1500, TestContext.Current.CancellationToken);
            store.Update(HeroSelection() with { Map = HeroSelection().Map! with { GameState = Watchtower.Gsi.State.GameRulesState.StrategyTime } });
            await Task.Delay(100, TestContext.Current.CancellationToken);

            process.Refresh();
            var cpuPerScan = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds / Math.Max(1, scans);
            var percent = cpuPerScan / DraftCaptureService.DefaultInterval.TotalMilliseconds * 100;
            TestContext.Current.TestOutputHelper?.WriteLine($"{scans} scans, {cpuPerScan:0.0} ms CPU each = {percent:0.00} % of one core at one scan per 1.2 s");
            Assert.True(scans > 10, $"only {scans} scans");
            Assert.True(percent < 3, $"{percent:0.00} % CPU");
            Assert.False(service.IsRunning);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Empty_and_huge_regions_are_refused()
    {
        Assert.Null(ScreenCapture.CaptureBgra(new PixelRect(0, 0, 0, 10)));
        Assert.Null(ScreenCapture.CaptureBgra(new PixelRect(0, 0, 20_000, 20_000)));
    }

    private static Window ShowSquare(Color color, bool excluded)
    {
        var area = SystemParameters.WorkArea;
        var window = new Window
        {
            Width = 160,
            Height = 120,
            Left = area.Right - 200,
            Top = area.Bottom - 160,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Background = new SolidColorBrush(color),
        };
        window.Show();
        if (excluded)
        {
            Assert.True(OverlayWindowInterop.SetExcludedFromCapture(new WindowInteropHelper(window).Handle, true));
        }

        return window;
    }

    private static Watchtower.Gsi.State.GameState HeroSelection() => new(
        DateTimeOffset.UtcNow,
        null,
        new Watchtower.Gsi.State.MapState("start", "0", 0, 0, true, false, 0, 0, Watchtower.Gsi.State.GameRulesState.HeroSelection, null, false, null, null, null, null),
        new Watchtower.Gsi.State.PlayerInfo(Watchtower.Gsi.State.Team.Radiant, "playing"),
        null,
        null,
        []);

    /// <summary>Pretends Dota fills the top-left 3840Ã—2160 of the desktop (whatever is shown there is copied).</summary>
    private sealed class FullScreen4K : IGameWindowProbe
    {
        public (PixelRect? Client, string? Unavailable) Probe() => (new PixelRect(0, 0, 3840, 2160), null);
    }

    private static PixelRect Centre(PixelRect bounds, int size) =>
        new(bounds.X + ((bounds.Width - size) / 2), bounds.Y + ((bounds.Height - size) / 2), size, size);

    private static void AssertMostly(byte[] bgra, Color expected)
    {
        var matching = 0;
        var total = bgra.Length / 4;
        for (var i = 0; i < bgra.Length; i += 4)
        {
            if (Math.Abs(bgra[i] - expected.B) < 12 && Math.Abs(bgra[i + 1] - expected.G) < 12 && Math.Abs(bgra[i + 2] - expected.R) < 12)
            {
                matching++;
            }
        }

        Assert.True(matching > total * 0.9, $"{matching} of {total} pixels are {expected}; first pixel B{bgra[0]} G{bgra[1]} R{bgra[2]}");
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
}

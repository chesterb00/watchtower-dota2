using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Watchtower.App.Draft;
using Watchtower.Core.Overlay;
using Watchtower.Draft.Vision;
using Watchtower.Gsi.Modes;
using Watchtower.Gsi.State;

namespace Watchtower.App.Tests;

/// <summary>
/// The calibration window on a synthetic 4K draft screenshot whose portraits sit where the default layout
/// does not expect them: the boxes start at the defaults, follow the numbers, and the result is saved.
/// Set WATCHTOWER_SNAPSHOT_DIR to also write a PNG of the window.
/// </summary>
public sealed class CalibrationWindowTests : IDisposable
{
    private static readonly SlotLayout Truth = SlotLayout.Default with { Top = 6, InnerGap = 80, Pitch = 67 };
    private readonly string _dir = Directory.CreateTempSubdirectory("watchtower-calibration-").FullName;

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

    [Fact]
    public void Boxes_follow_the_numbers_and_the_calibration_is_saved() => RunSta(() =>
    {
        var store = new SlotLayoutStore(_dir);
        using var capture = new DraftCaptureService(new ModeController(new GameStateStore()), new NoScreen(), new NoWindow(), store);
        var window = new CalibrationWindow(store, capture) { Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
        window.Show();
        try
        {
            var client = new PixelRect(0, 0, 3840, 2160);
            window.ShowImage(Screenshot(client, Truth), client, "synthetic");

            Assert.Equal(SlotLayout.Default.SlotRect(client, DraftSlot.All[3]), window.BoxInImage(3));

            window.SetParameter("Top", 6);
            window.SetParameter("InnerGap", 80);
            window.SetParameter("Pitch", 67.2); // rounds to 0.5 steps
            Assert.Equal(67, window.Layout.Pitch);
            for (var i = 0; i < 10; i++)
            {
                Assert.Equal(Truth.SlotRect(client, DraftSlot.All[i]), window.BoxInImage(i));
                Assert.True(window.HasPreview(i));
            }

            window.SaveCurrent();
            Assert.Contains("Saved for 3840×2160", window.Message, StringComparison.Ordinal);
            Assert.Equal(Truth, new SlotLayoutStore(_dir).For(3840, 2160).Layout);
            Snapshot(window, "calibration.png");
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Nonsense_numbers_cannot_be_saved() => RunSta(() =>
    {
        var store = new SlotLayoutStore(_dir);
        using var capture = new DraftCaptureService(new ModeController(new GameStateStore()), new NoScreen(), new NoWindow(), store);
        var window = new CalibrationWindow(store, capture) { Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
        window.Show();
        try
        {
            var client = new PixelRect(0, 0, 1920, 1080);
            window.ShowImage(Screenshot(client, Truth), client, "synthetic");

            window.SetParameter("Pitch", 20);

            Assert.Contains("do not make sense", window.Message, StringComparison.Ordinal);
            Assert.Empty(store.Profiles);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void Screenshots_load_as_images()
    {
        var path = Path.Combine(_dir, "shot.png");
        var image = Screenshot(new PixelRect(0, 0, 640, 360), Truth);
        var bitmap = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Pixels, image.Width * 4);
        using (var file = File.Create(path))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(file);
        }

        var loaded = CalibrationWindow.LoadImage(path);

        Assert.Equal((640, 360), (loaded.Width, loaded.Height));
        Assert.Equal(image.PixelAt(100, 10), loaded.PixelAt(100, 10));
    }

    /// <summary>A dark screen with ten bright portraits laid out by <paramref name="layout"/>.</summary>
    private static BgraImage Screenshot(PixelRect client, SlotLayout layout)
    {
        var image = BgraImage.Filled(client.Width, client.Height, 30, 24, 20);
        for (var i = 0; i < 10; i++)
        {
            var rect = layout.SlotRect(client, DraftSlot.All[i]);
            for (var y = rect.Y; y < rect.Bottom; y++)
            {
                for (var x = rect.X; x < rect.Right; x++)
                {
                    var p = ((y * client.Width) + x) * 4;
                    image.Pixels[p] = (byte)(60 + (i * 18));
                    image.Pixels[p + 1] = (byte)(200 - (i * 12));
                    image.Pixels[p + 2] = (byte)(90 + ((x - rect.X) * 120 / rect.Width));
                }
            }
        }

        return image;
    }

    private static void Snapshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("WATCHTOWER_SNAPSHOT_DIR") is not { Length: > 0 } dir)
        {
            return;
        }

        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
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
        public byte[]? CaptureBgra(PixelRect region) => throw new InvalidOperationException("The calibration window must never capture the screen.");
    }

    private sealed class NoWindow : IGameWindowProbe
    {
        public (PixelRect? Client, string? Unavailable) Probe() => (null, "test");
    }
}

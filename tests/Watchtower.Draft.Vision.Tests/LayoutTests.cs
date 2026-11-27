using Watchtower.Core.Overlay;

namespace Watchtower.Draft.Vision.Tests;

public sealed class SlotLayoutTests
{
    private static readonly SlotLayout Layout = SlotLayout.Default;

    [Fact]
    public void At_1080p_slots_are_the_reference_numbers()
    {
        var client = new PixelRect(0, 0, 1920, 1080);

        var radiantInner = Layout.SlotRect(client, new DraftSlot(DraftSide.Radiant, 4));
        var direInner = Layout.SlotRect(client, new DraftSlot(DraftSide.Dire, 0));
        var radiantOuter = Layout.SlotRect(client, new DraftSlot(DraftSide.Radiant, 0));

        Assert.Equal(new PixelRect(960 - 74 - 62, 4, 62, 36), radiantInner);
        Assert.Equal(new PixelRect(960 + 74, 4, 62, 36), direInner);
        Assert.Equal(radiantInner.X - (4 * 66), radiantOuter.X);
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1440)]
    [InlineData(3840, 2160)]
    [InlineData(3440, 1440)] // 21:9
    [InlineData(2560, 1080)] // 21:9
    [InlineData(5120, 1440)] // 32:9
    public void Slots_are_mirror_images_around_the_centre_and_scale_with_height(int width, int height)
    {
        var client = new PixelRect(0, 0, width, height);
        var scale = height / 1080.0;
        var centre = width / 2.0;

        for (var i = 0; i < 5; i++)
        {
            var radiant = Layout.SlotRect(client, new DraftSlot(DraftSide.Radiant, i));
            var dire = Layout.SlotRect(client, new DraftSlot(DraftSide.Dire, 4 - i));
            Assert.Equal(centre - radiant.Right, dire.X - centre, 1.0);
            Assert.Equal(62 * scale, radiant.Width, 1.0);
            Assert.Equal(36 * scale, radiant.Height, 1.0);
            Assert.Equal(Math.Round(4 * scale), radiant.Y, 1.0);
        }
    }

    [Fact]
    public void Narrow_screens_scale_by_width()
    {
        var client = new PixelRect(0, 0, 1920, 1200); // 16:10

        var slot = Layout.SlotRect(client, new DraftSlot(DraftSide.Dire, 0));

        Assert.Equal(62, slot.Width);
        Assert.Equal(960 + 74, slot.X);
    }

    [Fact]
    public void A_window_away_from_the_screen_corner_moves_the_slots_with_it()
    {
        var atOrigin = Layout.SlotRects(new PixelRect(0, 0, 3840, 2160));
        var onSecondMonitor = Layout.SlotRects(new PixelRect(-3840, 120, 3840, 2160));

        Assert.All(atOrigin.Zip(onSecondMonitor), pair =>
        {
            Assert.Equal(pair.First.X - 3840, pair.Second.X);
            Assert.Equal(pair.First.Y + 120, pair.Second.Y);
        });
    }

    [Theory]
    [InlineData(1920, 1080)]
    [InlineData(3840, 2160)]
    [InlineData(3440, 1440)]
    public void The_capture_region_holds_every_slot_and_stays_inside_the_game(int width, int height)
    {
        var client = new PixelRect(100, 50, width, height);

        var region = Layout.CaptureRegion(client);

        Assert.All(Layout.SlotRects(client), slot =>
        {
            Assert.InRange(slot.X, region.X, region.Right - slot.Width);
            Assert.InRange(slot.Y, region.Y, region.Bottom - slot.Height);
        });
        Assert.InRange(region.X, client.X, client.Right);
        Assert.InRange(region.Right, client.X, client.Right);
        Assert.InRange(region.Y, client.Y, client.Bottom);
        Assert.True(region.Height < height / 8, "only the top bar is copied, not the screen");
        Assert.True((long)region.Width * region.Height < (long)width * height / 15);
    }

    [Fact]
    public void Shifting_sideways_moves_every_slot()
    {
        var client = new PixelRect(0, 0, 1920, 1080);
        var shifted = Layout with { CenterOffset = 10 };

        Assert.All(Layout.SlotRects(client).Zip(shifted.SlotRects(client)), pair => Assert.Equal(pair.First.X + 10, pair.Second.X));
    }

    [Theory]
    [InlineData(4, 62, 36, 66, 74, 0, true)]
    [InlineData(4, 62, 36, 50, 74, 0, false)] // overlapping
    [InlineData(4, 2, 36, 66, 74, 0, false)] // too small
    [InlineData(4, 62, 36, 66, 900, 0, false)] // off screen
    [InlineData(700, 62, 36, 66, 74, 0, false)] // far down
    [InlineData(4, 62, 36, 66, 74, 500, false)] // shifted off
    public void Nonsense_layouts_are_refused(double top, double width, double height, double pitch, double gap, double offset, bool valid)
    {
        var layout = new SlotLayout { Top = top, SlotWidth = width, SlotHeight = height, Pitch = pitch, InnerGap = gap, CenterOffset = offset };

        Assert.Equal(valid, layout.Validate() is null);
    }
}

public sealed class SlotLayoutStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("watchtower-roi-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Calibrations_are_saved_per_resolution_and_reused_for_the_same_aspect()
    {
        var store = new SlotLayoutStore(_dir);
        var calibrated = SlotLayout.Default with { Top = 7.5, InnerGap = 80 };
        var changes = 0;
        store.Changed += (_, _) => changes++;

        store.Save(3840, 2160, calibrated);
        var reloaded = new SlotLayoutStore(_dir);

        Assert.Equal(calibrated, reloaded.For(3840, 2160).Layout);
        Assert.Contains("calibrated for 3840x2160", reloaded.For(3840, 2160).Source, StringComparison.Ordinal);
        Assert.Equal(calibrated, reloaded.For(1920, 1080).Layout);
        Assert.Contains("same aspect ratio", reloaded.For(1920, 1080).Source, StringComparison.Ordinal);
        Assert.Equal(SlotLayout.Default, reloaded.For(3440, 1440).Layout);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Invalid_entries_are_ignored_and_removal_works()
    {
        File.WriteAllText(Path.Combine(_dir, SlotLayoutStore.FileName), """
            { "formatVersion": 1, "profiles": {
                "2560x1440": { "top": 4, "slotWidth": 62, "slotHeight": 36, "pitch": 10, "innerGap": 74 },
                "garbage": { "top": 4, "slotWidth": 62, "slotHeight": 36, "pitch": 66, "innerGap": 74 },
                "1920x1080": { "top": 6, "slotWidth": 62, "slotHeight": 36, "pitch": 66, "innerGap": 74 } } }
            """);
        var store = new SlotLayoutStore(_dir);

        Assert.Equal(["1920x1080"], store.Profiles.Keys);
        Assert.True(store.Remove(1920, 1080));
        Assert.False(store.Remove(1920, 1080));
        Assert.Empty(new SlotLayoutStore(_dir).Profiles);
    }

    [Fact]
    public void A_damaged_file_falls_back_to_defaults() =>
        Assert.Equal(SlotLayout.Default, WithFile("{ not json").For(1920, 1080).Layout);

    [Fact]
    public void Unusable_layouts_cannot_be_saved()
    {
        var store = new SlotLayoutStore(_dir);

        Assert.Throws<ArgumentException>(() => store.Save(1920, 1080, SlotLayout.Default with { Pitch = 1 }));
        Assert.False(File.Exists(store.Path));
    }

    private SlotLayoutStore WithFile(string text)
    {
        File.WriteAllText(Path.Combine(_dir, SlotLayoutStore.FileName), text);
        return new SlotLayoutStore(_dir);
    }
}

public sealed class BgraImageTests
{
    [Fact]
    public void Crops_are_clipped_to_the_image()
    {
        var image = Gradient(10, 6);

        var inside = image.Crop(new PixelRect(2, 1, 3, 2))!;
        var clipped = image.Crop(new PixelRect(8, 4, 5, 5))!;

        Assert.Equal((3, 2), (inside.Width, inside.Height));
        Assert.Equal(image.PixelAt(2, 1), inside.PixelAt(0, 0));
        Assert.Equal(image.PixelAt(4, 2), inside.PixelAt(2, 1));
        Assert.Equal((2, 2), (clipped.Width, clipped.Height));
        Assert.Null(image.Crop(new PixelRect(20, 20, 5, 5)));
    }

    [Fact]
    public void Hashes_tell_changed_slots_from_unchanged_ones()
    {
        var a = Gradient(62, 36);
        var same = Gradient(62, 36);
        var other = BgraImage.Filled(62, 36, 10, 10, 10);
        var flipped = Flip(a);

        Assert.Equal(0, BgraImage.HashDistance(a.DifferenceHash(), same.DifferenceHash()));
        Assert.True(BgraImage.HashDistance(a.DifferenceHash(), flipped.DifferenceHash()) > 20);
        Assert.NotEqual(a.DifferenceHash(), other.DifferenceHash());
    }

    [Fact]
    public void Brightness_is_measured()
    {
        Assert.Equal(0, BgraImage.Filled(4, 4, 0, 0, 0).MeanLuma());
        Assert.InRange(BgraImage.Filled(4, 4, 255, 255, 255).MeanLuma(), 254, 255);
    }

    internal static BgraImage Gradient(int width, int height)
    {
        var image = BgraImage.Filled(width, height, 0, 0, 0);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = ((y * width) + x) * 4;
                image.Pixels[i] = (byte)(x * 255 / Math.Max(1, width - 1));
                image.Pixels[i + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
                image.Pixels[i + 2] = (byte)((x * 7) % 256);
            }
        }

        return image;
    }

    private static BgraImage Flip(BgraImage image)
    {
        var flipped = BgraImage.Filled(image.Width, image.Height, 0, 0, 0);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                Buffer.BlockCopy(image.Pixels, ((y * image.Width) + x) * 4, flipped.Pixels, ((y * image.Width) + (image.Width - 1 - x)) * 4, 4);
            }
        }

        return flipped;
    }
}

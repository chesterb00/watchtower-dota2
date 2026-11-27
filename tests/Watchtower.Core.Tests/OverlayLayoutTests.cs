using Watchtower.Core.Configuration;
using Watchtower.Core.Overlay;

namespace Watchtower.Core.Tests;

public sealed class OverlayLayoutTests
{
    private static readonly PixelRect FullHd = new(0, 0, 1920, 1080);
    private static readonly PixelRect Uhd = new(0, 0, 3840, 2160);
    private static readonly PixelRect UltraWide = new(0, 0, 3440, 1440);

    [Theory]
    [InlineData(1920, 1080, 1.0, 1.0)]
    [InlineData(3840, 2160, 1.0, 2.0)] // 4K at 100 % Windows scaling: content doubled
    [InlineData(3840, 2160, 1.5, 1.3333)] // 4K at 150 %: WPF already scales 1.5x
    [InlineData(3840, 2160, 2.0, 1.0)]
    [InlineData(2560, 1440, 1.25, 1.0667)]
    public void Content_scale_tracks_game_height_independent_of_windows_scaling(int width, int height, double dpi, double expected)
    {
        var scale = OverlayLayout.ContentScale(new PixelRect(0, 0, width, height), dpi, userScale: 1);

        Assert.Equal(expected, scale, precision: 3);
        Assert.Equal(height / 1080.0, scale * dpi, precision: 3); // physical size proportional to game height
    }

    [Fact]
    public void Hud_defaults_to_top_right_below_the_fps_readout()
    {
        var (x, y) = OverlayLayout.DefaultPosition(OverlayKind.Hud, FullHd, new PixelSize(200, 90));

        Assert.Equal(1920 - 200 - 12, x);
        Assert.Equal(38, y);
    }

    [Fact]
    public void Draft_defaults_to_the_right_edge_below_the_hero_bar()
    {
        var (x, y) = OverlayLayout.DefaultPosition(OverlayKind.Draft, Uhd, new PixelSize(640, 900));

        Assert.Equal(3840 - 640 - 23, x);
        Assert.Equal(389, y);
    }

    [Fact]
    public void Defaults_follow_the_game_window_on_any_monitor_and_aspect_ratio()
    {
        var secondMonitor = UltraWide with { X = -3440, Y = 200 };

        var (x, y) = OverlayLayout.DefaultPosition(OverlayKind.Hud, secondMonitor, new PixelSize(300, 120));

        Assert.Equal(-3440 + 3440 - 300 - 21, x);
        Assert.Equal(200 + 50, y);
    }

    [Fact]
    public void Saved_fraction_round_trips_and_scales_to_other_resolutions()
    {
        var fraction = OverlayLayout.ToFraction(960, 540, FullHd);

        Assert.Equal(new OverlayFraction(0.5, 0.5), fraction);
        Assert.Equal((1920, 1080), OverlayLayout.Resolve(OverlayKind.Hud, Uhd, new PixelSize(100, 100), fraction));
    }

    [Fact]
    public void Positions_are_clamped_inside_the_game_area()
    {
        Assert.Equal((1820, 980), OverlayLayout.Resolve(OverlayKind.Hud, FullHd, new PixelSize(100, 100), new OverlayFraction(1, 1)));
        Assert.Equal((0, 0), OverlayLayout.Clamp(-50, -50, new PixelSize(100, 100), FullHd));
        Assert.Equal((0, 0), OverlayLayout.Clamp(500, 500, new PixelSize(4000, 3000), FullHd));
    }

    [Fact]
    public void Position_keys_are_per_overlay_and_resolution()
    {
        Assert.Equal("hud@3840x2160", OverlayLayout.PositionKey(OverlayKind.Hud, Uhd));
        Assert.Equal("draft@1920x1080", OverlayLayout.PositionKey(OverlayKind.Draft, FullHd));
    }

    [Fact]
    public void Invalid_saved_positions_are_dropped_on_load()
    {
        var settings = new AppSettings();
        settings.Overlay.Positions["hud@1920x1080"] = new OverlayPositionSetting { X = 0.5, Y = 0.1 };
        settings.Overlay.Positions["hud@2560x1440"] = new OverlayPositionSetting { X = 7, Y = 0.1 };
        settings.Overlay.Positions["draft@1920x1080"] = new OverlayPositionSetting { X = double.NaN, Y = 0 };

        settings.Normalize();

        Assert.Equal("hud@1920x1080", Assert.Single(settings.Overlay.Positions).Key);
    }
}

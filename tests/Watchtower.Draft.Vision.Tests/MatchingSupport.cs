using Watchtower.Core.Overlay;
using Watchtower.Draft.Vision.Matching;
using Watchtower.Draft.Vision.Simulation;

namespace Watchtower.Draft.Vision.Tests;

/// <summary>Builds capture frames from slot images, as the capture service would.</summary>
internal static class Frames
{
    public static readonly PixelRect Client = new(0, 0, 1920, 1080);

    /// <summary>A frame whose ten slots show <paramref name="slots"/> (null = empty).</summary>
    public static DraftFrame Make(int session, Func<DraftSlot, BgraImage?> slots, SlotLayout? layout = null, int seed = 1)
    {
        layout ??= SlotLayout.Default;
        var captures = new List<SlotCapture>();
        var i = 0;
        foreach (var slot in DraftSlot.All)
        {
            var rect = layout.SlotRect(Client, slot);
            var image = slots(slot) ?? SyntheticSlots.Empty(rect.Width, rect.Height, seed + i);
            captures.Add(new SlotCapture(slot, rect, image, image.DifferenceHash(), image.MeanLuma()));
            i++;
        }

        var region = layout.CaptureRegion(Client);
        return new DraftFrame(session, DateTimeOffset.UtcNow, Client, region, BgraImage.Filled(region.Width, region.Height, 20, 20, 20), layout, "test", captures, TimeSpan.Zero);
    }
}

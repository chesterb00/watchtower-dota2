using Watchtower.Core.Overlay;

namespace Watchtower.Draft.Vision;

public enum DraftSide
{
    Radiant,
    Dire,
}

/// <summary>One of the ten portrait slots of the draft top bar.</summary>
public readonly record struct DraftSlot(DraftSide Side, int Index)
{
    /// <summary>All ten slots: Radiant 1-5 then Dire 1-5, each left to right as drawn.</summary>
    public static IReadOnlyList<DraftSlot> All { get; } =
        [.. Enumerable.Range(0, 5).Select(i => new DraftSlot(DraftSide.Radiant, i)), .. Enumerable.Range(0, 5).Select(i => new DraftSlot(DraftSide.Dire, i))];

    public override string ToString() => $"{Side} {Index + 1}";
}

/// <summary>
/// Where the ten portraits of the top bar are, in 1920×1080 reference pixels measured from the top centre
/// of the game area. Dota's HUD keeps the top bar centred and scales it with the screen height (also on
/// 21:9), so one layout fits every resolution of the same aspect; calibration stores nudges per
/// resolution. Radiant slots run leftwards from the centre, Dire slots rightwards, mirror images.
/// </summary>
public sealed record SlotLayout
{
    public const double ReferenceWidth = 1920;
    public const double ReferenceHeight = 1080;

    /// <summary>Provisional defaults until calibrated on real screenshots (see the calibration tool).</summary>
    public static SlotLayout Default { get; } = new();

    /// <summary>Distance from the top of the game area to the top of the portraits.</summary>
    public double Top { get; init; } = 4;

    public double SlotWidth { get; init; } = 62;

    public double SlotHeight { get; init; } = 36;

    /// <summary>Distance from one slot's left edge to the next one's.</summary>
    public double Pitch { get; init; } = 66;

    /// <summary>Distance from the centre line to the inner edge of the slots next to the clock.</summary>
    public double InnerGap { get; init; } = 74;

    /// <summary>Moves all slots right (positive) or left, if the bar is not exactly centred.</summary>
    public double CenterOffset { get; init; }

    /// <summary>Checks the numbers are physically sensible; returns the problem or null.</summary>
    public string? Validate()
    {
        if (SlotWidth is < 8 or > 400 || SlotHeight is < 8 or > 400)
        {
            return "slot size out of range";
        }

        if (Pitch < SlotWidth || Pitch > SlotWidth * 3)
        {
            return "slots overlap or are too far apart";
        }

        if (InnerGap is < 0 or > 700 || Top is < -50 or > 600 || Math.Abs(CenterOffset) > 400)
        {
            return "position out of range";
        }

        return InnerGap + (5 * Pitch) > ReferenceWidth * 1.2 ? "slots run off the screen" : null;
    }

    /// <summary>Reference px → physical px for a game area of this size (height-based, limited by width for narrow screens).</summary>
    public static double ScaleFor(int width, int height) => Math.Min(height / ReferenceHeight, width / ReferenceWidth);

    /// <summary>Slot rectangle in screen pixels for a game area at <paramref name="client"/>.</summary>
    public PixelRect SlotRect(PixelRect client, DraftSlot slot)
    {
        var scale = ScaleFor(client.Width, client.Height);
        var centre = client.X + (client.Width / 2.0) + (CenterOffset * scale);
        double left = slot.Side == DraftSide.Radiant
            ? -InnerGap - ((4 - slot.Index) * Pitch) - SlotWidth
            : InnerGap + (slot.Index * Pitch);
        var x0 = centre + (left * scale);
        var y0 = client.Y + (Top * scale);
        return Snap(x0, y0, SlotWidth * scale, SlotHeight * scale);
    }

    public IReadOnlyList<PixelRect> SlotRects(PixelRect client) => DraftSlot.All.Select(s => SlotRect(client, s)).ToList();

    /// <summary>
    /// The region to copy: all ten slots plus a margin of one pitch sideways and one slot height below, so
    /// small calibration errors stay inside and the calibration preview has context. Clipped to the game area.
    /// </summary>
    public PixelRect CaptureRegion(PixelRect client)
    {
        var scale = ScaleFor(client.Width, client.Height);
        var rects = SlotRects(client);
        var x0 = rects.Min(r => r.X) - (Pitch * scale);
        var x1 = rects.Max(r => r.Right) + (Pitch * scale);
        var y0 = Math.Max(client.Y, client.Y + ((Top - (SlotHeight / 2)) * scale));
        var y1 = rects.Max(r => r.Bottom) + (SlotHeight * scale);
        var region = Snap(Math.Max(client.X, x0), y0, Math.Min(client.Right, x1) - Math.Max(client.X, x0), Math.Min(client.Bottom, y1) - y0);
        return region;
    }

    private static PixelRect Snap(double x, double y, double width, double height)
    {
        var left = (int)Math.Round(x);
        var top = (int)Math.Round(y);
        return new PixelRect(left, top, Math.Max(1, (int)Math.Round(x + width) - left), Math.Max(1, (int)Math.Round(y + height) - top));
    }
}

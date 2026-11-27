namespace Watchtower.Core.Overlay;

/// <summary>A rectangle in physical screen pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    /// <summary>Resolution key used to store per-resolution overlay positions, e.g. "3840x2160".</summary>
    public string ResolutionKey => $"{Width}x{Height}";
}

public readonly record struct PixelSize(int Width, int Height);

public enum OverlayKind
{
    Hud,
    Draft,
}

/// <summary>
/// Pure placement math for overlays. Positions are computed relative to a target rectangle (Dota's client
/// area, or the primary screen) in physical pixels, so they work at any resolution, aspect ratio and DPI.
/// </summary>
public static class OverlayLayout
{
    /// <summary>Dota's UI scales with screen height; overlays are designed at this reference height.</summary>
    public const double ReferenceHeight = 1080;

    /// <summary>Horizontal margin from the right edge, as a fraction of the target width.</summary>
    public const double RightMarginFraction = 0.006;

    /// <summary>HUD: top-right, just below Dota's FPS/ping readout.</summary>
    public const double HudTopFraction = 0.035;

    /// <summary>Draft panel: right edge, below the top hero bar, clear of the hero grid and Pick button.</summary>
    public const double DraftTopFraction = 0.18;

    public static string PositionKey(OverlayKind kind, PixelRect target) =>
        $"{kind.ToString().ToLowerInvariant()}@{target.ResolutionKey}";

    /// <summary>
    /// Scale applied to overlay content (in WPF device-independent units) so its physical size tracks the
    /// game's resolution the way Dota's own UI does, independent of the Windows display-scaling setting.
    /// </summary>
    public static double ContentScale(PixelRect target, double dpiScale, double userScale)
    {
        if (target.IsEmpty || !double.IsFinite(dpiScale) || dpiScale <= 0)
        {
            return 1;
        }

        return Math.Clamp(target.Height / ReferenceHeight / dpiScale * userScale, 0.25, 8);
    }

    public static (int X, int Y) DefaultPosition(OverlayKind kind, PixelRect target, PixelSize size)
    {
        var x = target.Right - size.Width - (int)Math.Round(target.Width * RightMarginFraction);
        var topFraction = kind == OverlayKind.Hud ? HudTopFraction : DraftTopFraction;
        var y = target.Y + (int)Math.Round(target.Height * topFraction);
        return Clamp(x, y, size, target);
    }

    /// <summary>The saved position if there is one for this resolution, otherwise the default anchor.</summary>
    public static (int X, int Y) Resolve(OverlayKind kind, PixelRect target, PixelSize size, OverlayFraction? saved)
    {
        if (saved is not { } fraction)
        {
            return DefaultPosition(kind, target, size);
        }

        var x = target.X + (int)Math.Round(fraction.X * target.Width);
        var y = target.Y + (int)Math.Round(fraction.Y * target.Height);
        return Clamp(x, y, size, target);
    }

    /// <summary>Converts a dragged window's top-left corner into fractions of the target.</summary>
    public static OverlayFraction ToFraction(int x, int y, PixelRect target) =>
        target.IsEmpty
            ? new OverlayFraction(0, 0)
            : new OverlayFraction(
                Math.Clamp((x - target.X) / (double)target.Width, 0, 1),
                Math.Clamp((y - target.Y) / (double)target.Height, 0, 1));

    /// <summary>Keeps the whole window inside the target (or pinned to its top-left if it is larger).</summary>
    public static (int X, int Y) Clamp(int x, int y, PixelSize size, PixelRect target)
    {
        var maxX = Math.Max(target.X, target.Right - size.Width);
        var maxY = Math.Max(target.Y, target.Bottom - size.Height);
        return (Math.Clamp(x, target.X, maxX), Math.Clamp(y, target.Y, maxY));
    }
}

/// <summary>An overlay's top-left corner as fractions (0..1) of the target width and height.</summary>
public readonly record struct OverlayFraction(double X, double Y);

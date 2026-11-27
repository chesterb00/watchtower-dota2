using System.Windows.Media;

namespace Watchtower.App.Overlays;

internal static class OverlayBrushes
{
    /// <summary>
    /// Shared brushes must be frozen: an unfrozen brush belongs to the thread that created it and throws when
    /// used from another UI thread. Frozen brushes are also cheaper to render.
    /// </summary>
    public static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

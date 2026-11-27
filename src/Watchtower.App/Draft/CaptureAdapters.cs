using Watchtower.Core.Overlay;
using Watchtower.Draft.Vision;
using Watchtower.Interop;

namespace Watchtower.App.Draft;

/// <summary>Desktop copy through GDI (screen DC only; see <see cref="ScreenCapture"/>).</summary>
internal sealed class DesktopCapture : IScreenCapture
{
    public byte[]? CaptureBgra(PixelRect region) => ScreenCapture.CaptureBgra(region);
}

/// <summary>Dota's game area, but only while Dota is the active, non-minimised window.</summary>
internal sealed class DotaWindowProbe : IGameWindowProbe
{
    public (PixelRect? Client, string? Unavailable) Probe()
    {
        var hwnd = GameWindow.FindDotaWindow();
        if (hwnd == 0)
        {
            return (null, "The Dota 2 window was not found.");
        }

        if (GameWindow.IsMinimized(hwnd))
        {
            return (null, "Dota 2 is minimised.");
        }

        if (GameWindow.GetForegroundWindow() != hwnd)
        {
            return (null, "Paused while another window is active.");
        }

        return GameWindow.GetClientBounds(hwnd) is { } bounds ? (bounds, null) : (null, "The Dota 2 window has no size.");
    }
}

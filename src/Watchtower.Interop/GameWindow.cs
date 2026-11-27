using Watchtower.Core.Overlay;

namespace Watchtower.Interop;

/// <summary>
/// Read-only questions about the Dota 2 window. Watchtower never opens the Dota process and never changes
/// its window; it only asks the window manager where the window is and whether it is active.
/// </summary>
public static class GameWindow
{
    public const string DotaWindowTitle = "Dota 2";

    public static nint FindDotaWindow() => NativeMethods.FindWindow(null, DotaWindowTitle);

    public static bool IsDotaWindowOpen() => FindDotaWindow() != 0;

    public static bool IsAlive(nint hwnd) => hwnd != 0 && NativeMethods.IsWindow(hwnd);

    public static bool IsMinimized(nint hwnd) => hwnd != 0 && NativeMethods.IsIconic(hwnd);

    public static nint GetForegroundWindow() => NativeMethods.GetForegroundWindow();

    /// <summary>Screen rectangle of a window's client area (the game image), in physical pixels.</summary>
    public static PixelRect? GetClientBounds(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.GetClientRect(hwnd, out var client))
        {
            return null;
        }

        var origin = new NativeMethods.Point();
        if (!NativeMethods.ClientToScreen(hwnd, ref origin))
        {
            return null;
        }

        var rect = new PixelRect(origin.X, origin.Y, client.Right - client.Left, client.Bottom - client.Top);
        return rect.IsEmpty ? null : rect;
    }
}

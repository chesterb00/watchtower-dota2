using Watchtower.Core.Overlay;

namespace Watchtower.Interop;

/// <summary>
/// Window-style and z-order changes for Watchtower's overlays. Every method that changes a window first
/// verifies the window belongs to this process and throws otherwise, so these calls can never be pointed
/// at the game (docs/FAIR_PLAY.md: runtime gates).
/// </summary>
public static class OverlayWindowInterop
{
    public static bool IsOwnedByCurrentProcess(nint hwnd)
    {
        if (hwnd == 0)
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
        return processId == (uint)Environment.ProcessId;
    }

    /// <summary>
    /// Makes an overlay non-activating, hidden from Alt+Tab, layered, and (when <paramref name="clickThrough"/>)
    /// transparent to mouse input.
    /// </summary>
    public static void ApplyOverlayStyles(nint hwnd, bool clickThrough)
    {
        EnsureOwned(hwnd);
        var current = (long)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        var updated = current | NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow | NativeMethods.WsExLayered;
        updated = clickThrough ? updated | NativeMethods.WsExTransparent : updated & ~NativeMethods.WsExTransparent;
        if (updated != current)
        {
            NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GwlExStyle, (nint)updated);
        }
    }

    /// <summary>Hides the window from screenshots, recordings and streams (Windows 10 2004+). Returns success.</summary>
    public static bool SetExcludedFromCapture(nint hwnd, bool exclude)
    {
        EnsureOwned(hwnd);
        return NativeMethods.SetWindowDisplayAffinity(hwnd, exclude ? NativeMethods.WdaExcludeFromCapture : NativeMethods.WdaNone);
    }

    /// <summary>Re-asserts always-on-top without activating the window.</summary>
    public static void KeepTopmost(nint hwnd)
    {
        EnsureOwned(hwnd);
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HwndTopmost,
            0,
            0,
            0,
            0,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder);
    }

    /// <summary>Moves the window (physical pixels), keeping it topmost and inactive.</summary>
    public static void MoveTo(nint hwnd, int x, int y)
    {
        EnsureOwned(hwnd);
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HwndTopmost,
            x,
            y,
            0,
            0,
            NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate | NativeMethods.SwpNoOwnerZOrder);
    }

    /// <summary>Window bounds in physical pixels (read-only).</summary>
    public static PixelRect? GetBounds(nint hwnd)
    {
        if (hwnd == 0 || !NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            return null;
        }

        return new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }

    /// <summary>True when the window is hidden from screen capture (read-only).</summary>
    public static bool IsExcludedFromCapture(nint hwnd) =>
        NativeMethods.GetWindowDisplayAffinity(hwnd, out var affinity) && affinity == NativeMethods.WdaExcludeFromCapture;

    /// <summary>Extended window style bits (read-only; used by tests and diagnostics).</summary>
    public static OverlayStyleInfo GetStyleInfo(nint hwnd)
    {
        var style = (long)NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GwlExStyle);
        return new OverlayStyleInfo(
            ClickThrough: (style & NativeMethods.WsExTransparent) != 0,
            NoActivate: (style & NativeMethods.WsExNoActivate) != 0,
            ToolWindow: (style & NativeMethods.WsExToolWindow) != 0,
            Layered: (style & NativeMethods.WsExLayered) != 0,
            Topmost: (style & NativeMethods.WsExTopmost) != 0);
    }

    private static void EnsureOwned(nint hwnd) => OwnedWindow.Ensure(hwnd);
}

public readonly record struct OverlayStyleInfo(bool ClickThrough, bool NoActivate, bool ToolWindow, bool Layered, bool Topmost);

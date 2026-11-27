using System.Runtime.InteropServices;

namespace Watchtower.Interop;

/// <summary>
/// System-wide hotkeys via RegisterHotKey. Windows delivers WM_HOTKEY to Watchtower's own window: no keyboard
/// hook, nothing injected, no input sent. Only the exact registered combination is consumed (so it cannot also
/// trigger something in Dota); every other key goes to the game untouched.
/// </summary>
public static class HotkeyInterop
{
    public const int WmHotkey = 0x0312;
    public const int ErrorHotkeyAlreadyRegistered = 1409;
    private const uint ModNoRepeat = 0x4000;

    /// <summary>Registers a hotkey for one of Watchtower's own windows. Returns the Win32 error on failure.</summary>
    public static (bool Success, int Error) Register(nint hwnd, int id, uint modifiers, uint virtualKey)
    {
        OwnedWindow.Ensure(hwnd);
        var ok = NativeMethods.RegisterHotKey(hwnd, id, modifiers | ModNoRepeat, virtualKey);
        return (ok, ok ? 0 : Marshal.GetLastPInvokeError());
    }

    public static bool Unregister(nint hwnd, int id)
    {
        OwnedWindow.Ensure(hwnd);
        return NativeMethods.UnregisterHotKey(hwnd, id);
    }
}

/// <summary>The runtime gate shared by every call that changes or binds to a window.</summary>
internal static class OwnedWindow
{
    public static void Ensure(nint hwnd)
    {
        if (!Environment.Is64BitProcess)
        {
            throw new PlatformNotSupportedException("Watchtower requires a 64-bit process.");
        }

        if (!OverlayWindowInterop.IsOwnedByCurrentProcess(hwnd))
        {
            throw new InvalidOperationException("Refusing to modify a window that Watchtower does not own.");
        }
    }
}

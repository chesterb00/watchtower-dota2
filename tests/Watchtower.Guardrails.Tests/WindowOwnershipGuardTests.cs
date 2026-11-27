using Watchtower.Interop;

namespace Watchtower.Guardrails.Tests;

/// <summary>
/// Runtime gate: every native call that CHANGES a window must refuse windows Watchtower does not own.
/// Only invalid handles are used here, so a broken guard could never touch a real foreign window.
/// </summary>
public sealed class WindowOwnershipGuardTests
{
    private static readonly nint[] ForeignHandles = [0, 0x1234, -1];

    [Fact]
    public void Style_changes_are_refused_for_windows_watchtower_does_not_own()
    {
        foreach (var hwnd in ForeignHandles)
        {
            Assert.Throws<InvalidOperationException>(() => OverlayWindowInterop.ApplyOverlayStyles(hwnd, clickThrough: true));
            Assert.Throws<InvalidOperationException>(() => OverlayWindowInterop.SetExcludedFromCapture(hwnd, exclude: true));
            Assert.Throws<InvalidOperationException>(() => OverlayWindowInterop.KeepTopmost(hwnd));
            Assert.Throws<InvalidOperationException>(() => OverlayWindowInterop.MoveTo(hwnd, 0, 0));
        }
    }

    [Fact]
    public void Foreign_foreground_window_is_not_considered_owned()
    {
        // Read-only query: whatever is in front while tests run (terminal, IDE) belongs to another process.
        var foreground = GameWindow.GetForegroundWindow();
        if (foreground != 0)
        {
            Assert.False(OverlayWindowInterop.IsOwnedByCurrentProcess(foreground));
        }
    }
}

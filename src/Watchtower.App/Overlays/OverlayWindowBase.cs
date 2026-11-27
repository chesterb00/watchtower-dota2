using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Watchtower.Core.Overlay;
using Watchtower.Interop;

namespace Watchtower.App.Overlays;

/// <summary>
/// Base for every overlay: a borderless, transparent, always-on-top window that never activates, never
/// appears in Alt+Tab or the taskbar, is click-through while locked, and (by default) is invisible to screen
/// capture. Positions are set in physical pixels so DPI and resolution changes are handled exactly.
/// </summary>
public class OverlayWindowBase : Window
{
    private bool _unlocked;
    private bool _hideFromCapture = true;

    public OverlayWindowBase()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10_000;
        Top = -10_000;
        Focusable = false;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            ApplyNativeStyles();
        };
        MouseLeftButtonDown += OnMouseLeftButtonDown;
    }

    /// <summary>Raised after the user drags an unlocked overlay.</summary>
    public event EventHandler? DragCompleted;

    public nint Handle { get; private set; }

    public bool IsUnlocked => _unlocked;

    /// <summary>Interactive overlays accept clicks on their buttons (never focus); locked ones are click-through.</summary>
    public bool IsInteractive { get; private set; }

    public bool IsDragging { get; private set; }

    public double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    public PixelRect? PhysicalBounds => Handle == 0 ? null : OverlayWindowInterop.GetBounds(Handle);

    public void SetHideFromCapture(bool hide)
    {
        _hideFromCapture = hide;
        if (Handle != 0)
        {
            OverlayWindowInterop.SetExcludedFromCapture(Handle, hide);
        }
    }

    /// <summary>Unlocked overlays accept the mouse (to be dragged); locked ones are click-through.</summary>
    public void SetUnlocked(bool unlocked)
    {
        if (_unlocked == unlocked)
        {
            return;
        }

        _unlocked = unlocked;
        ApplyNativeStyles();
        Cursor = unlocked ? Cursors.SizeAll : null;
        OnUnlockedChanged(unlocked);
    }

    /// <summary>Makes the overlay clickable (not draggable) while true. It still never takes focus (WS_EX_NOACTIVATE).</summary>
    public void SetInteractive(bool interactive)
    {
        if (IsInteractive == interactive)
        {
            return;
        }

        IsInteractive = interactive;
        ApplyNativeStyles();
        OnInteractiveChanged(interactive);
    }

    public void SetContentScale(double scale)
    {
        if (Content is not FrameworkElement root)
        {
            return;
        }

        if (root.LayoutTransform is ScaleTransform current && Math.Abs(current.ScaleX - scale) < 0.005)
        {
            return;
        }

        root.LayoutTransform = new ScaleTransform(scale, scale);
    }

    public void MoveTo(int x, int y)
    {
        if (Handle != 0)
        {
            OverlayWindowInterop.MoveTo(Handle, x, y);
        }
    }

    public void KeepTopmost()
    {
        if (Handle != 0 && IsVisible)
        {
            OverlayWindowInterop.KeepTopmost(Handle);
        }
    }

    protected virtual void OnUnlockedChanged(bool unlocked)
    {
    }

    protected virtual void OnInteractiveChanged(bool interactive)
    {
    }

    private void ApplyNativeStyles()
    {
        if (Handle == 0)
        {
            return;
        }

        OverlayWindowInterop.ApplyOverlayStyles(Handle, clickThrough: !_unlocked && !IsInteractive);
        OverlayWindowInterop.SetExcludedFromCapture(Handle, _hideFromCapture);
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_unlocked)
        {
            return;
        }

        IsDragging = true;
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            return;
        }
        finally
        {
            IsDragging = false;
        }

        DragCompleted?.Invoke(this, EventArgs.Empty);
    }
}

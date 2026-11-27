using System.Windows.Media;
using Watchtower.App.Draft;

namespace Watchtower.App.Overlays;

/// <summary>
/// The draft assistant overlay: a click-through, never-activating window hosting a <see cref="DraftPanel"/>.
/// Interactive mode (hotkey) makes its buttons clickable; it still never takes focus.
/// </summary>
public partial class DraftOverlayWindow : OverlayWindowBase
{
    private static readonly Brush NormalBorder = OverlayBrushes.Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly Brush UnlockedBorder = OverlayBrushes.Frozen(Color.FromRgb(0xF0, 0xB4, 0x29));
    private static readonly Brush InteractiveBorder = OverlayBrushes.Frozen(Color.FromRgb(0x3F, 0xD0, 0xC9));

    private string _phase = "Hero selection";
    private string _capture = string.Empty;
    private string? _preview;

    public DraftOverlayWindow()
    {
        InitializeComponent();
        Panel.CompactToggled += (_, _) => CompactToggled?.Invoke(this, EventArgs.Empty);
        Panel.PinToggled += (_, position) => PinToggled?.Invoke(this, position);
        ShowStatusLine();
    }

    /// <summary>Compact view clicked (interactive mode).</summary>
    public event EventHandler? CompactToggled;

    /// <summary>A position's pin clicked (interactive mode).</summary>
    public event EventHandler<int>? PinToggled;

    internal DraftView? View => Panel.View;

    internal void ShowView(DraftView view, IReadOnlyCollection<int> pinned) => Panel.Show(view, pinned);

    /// <summary>Game phase and team (from GSI).</summary>
    public void ShowState(string phase, string detail)
    {
        _phase = $"{phase} · {detail}";
        ShowStatusLine();
    }

    /// <summary>What the draft capture is doing (scanning, or why it is paused).</summary>
    public void ShowCapture(string text)
    {
        _capture = text;
        ShowStatusLine();
    }

    public void ShowPreview(string? text)
    {
        _preview = text;
        ShowStatusLine();
    }

    protected override void OnUnlockedChanged(bool unlocked) => UpdateBorder();

    protected override void OnInteractiveChanged(bool interactive)
    {
        Panel.SetInteractive(interactive);
        UpdateBorder();
        ShowStatusLine();
    }

    private void UpdateBorder() =>
        Panel.SetHighlighted(IsUnlocked || IsInteractive, NormalBorder, IsUnlocked ? UnlockedBorder : InteractiveBorder);

    private void ShowStatusLine()
    {
        var parts = new List<string> { _phase };
        if (_capture.Length > 0)
        {
            parts.Add(_capture);
        }

        if (IsInteractive)
        {
            parts.Add("Interactive: click the buttons; press the hotkey again to make the panel click-through.");
        }

        if (_preview is not null)
        {
            parts.Add(_preview);
        }

        Panel.ShowStatus(string.Join(" · ", parts));
    }
}

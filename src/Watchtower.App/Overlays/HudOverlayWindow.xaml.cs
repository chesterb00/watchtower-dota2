using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Watchtower.Timers;

namespace Watchtower.App.Overlays;

/// <summary>In-game timer HUD: clock header plus one aligned row per timer. Updated in place to avoid churn.</summary>
public partial class HudOverlayWindow : OverlayWindowBase
{
    private static readonly Brush NormalBorder = OverlayBrushes.Frozen(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly Brush UnlockedBorder = OverlayBrushes.Frozen(Color.FromRgb(0xF0, 0xB4, 0x29));

    private readonly ObservableCollection<HudRowView> _rows = [];

    public HudOverlayWindow()
    {
        InitializeComponent();
        RowList.ItemsSource = _rows;
    }

    /// <summary>Current row texts (for tests and diagnostics).</summary>
    internal IReadOnlyList<HudRowView> Rows => _rows;

    internal string ClockDisplay => ClockText.Text;

    internal string? StatusDisplay => StatusText.Visibility == Visibility.Visible ? StatusText.Text : null;

    public void ShowHud(string clock, bool turbo, bool muted, string? status, IReadOnlyList<TimerRow> rows)
    {
        SetText(ClockText, clock);
        TurboBadge.Visibility = turbo ? Visibility.Visible : Visibility.Collapsed;
        MutedBadge.Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
        SetText(StatusText, status ?? string.Empty);
        StatusText.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;

        for (var i = 0; i < rows.Count; i++)
        {
            if (i < _rows.Count)
            {
                _rows[i].Update(rows[i]);
            }
            else
            {
                var view = new HudRowView();
                view.Update(rows[i]);
                _rows.Add(view);
            }
        }

        while (_rows.Count > rows.Count)
        {
            _rows.RemoveAt(_rows.Count - 1);
        }
    }

    /// <summary>Extra status line shown only while overlays are unlocked.</summary>
    public void ShowPreview(string? text)
    {
        SetText(PreviewText, text ?? string.Empty);
        PreviewText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnUnlockedChanged(bool unlocked)
    {
        Panel.BorderBrush = unlocked ? UnlockedBorder : NormalBorder;
        Panel.BorderThickness = new Thickness(unlocked ? 2 : 1);
    }

    private static void SetText(System.Windows.Controls.TextBlock block, string text)
    {
        if (block.Text != text)
        {
            block.Text = text;
        }
    }
}

/// <summary>One HUD row, updated in place so WPF only redraws what changed.</summary>
internal sealed class HudRowView : INotifyPropertyChanged
{
    private static readonly Brush NormalValue = OverlayBrushes.Frozen(Colors.White);
    private static readonly Brush UrgentValue = OverlayBrushes.Frozen(Color.FromRgb(0xF0, 0xB4, 0x29));
    private static readonly Brush NowValue = OverlayBrushes.Frozen(Color.FromRgb(0x3F, 0xD0, 0x7A));
    private static readonly Brush StatusValue = OverlayBrushes.Frozen(Color.FromRgb(0xB8, 0xC2, 0xCC));

    private string _label = string.Empty;
    private string _value = string.Empty;
    private string _detail = string.Empty;
    private Brush _valueBrush = NormalValue;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; private set; } = string.Empty;

    public string Label
    {
        get => _label;
        private set => Set(ref _label, value);
    }

    public string Value
    {
        get => _value;
        private set => Set(ref _value, value);
    }

    public string Detail
    {
        get => _detail;
        private set => Set(ref _detail, value);
    }

    public Brush ValueBrush
    {
        get => _valueBrush;
        private set => Set(ref _valueBrush, value);
    }

    public void Update(TimerRow row)
    {
        Id = row.Id;
        Label = row.Label;
        Value = row.ValueText;
        Detail = row.Detail ?? string.Empty;
        ValueBrush = row.State switch
        {
            TimerRowState.Now => NowValue,
            _ when row.Urgent => UrgentValue,
            TimerRowState.Status => StatusValue,
            _ => NormalValue,
        };
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

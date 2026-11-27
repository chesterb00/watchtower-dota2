using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Watchtower.App.Draft;

namespace Watchtower.App.Overlays;

/// <summary>
/// The draft assistant panel: picks, then each position with its suggestions (portrait, name, reason,
/// estimated win chance). Used by the overlay window and by the calibration preview. The control strip
/// (compact view, pinned positions) only appears in interactive mode.
/// </summary>
internal partial class DraftPanel : UserControl
{
    private static readonly Brush NameBrush = OverlayBrushes.Frozen(Color.FromRgb(0xE6, 0xED, 0xF3));
    private static readonly Brush MutedBrush = OverlayBrushes.Frozen(Color.FromRgb(0x8B, 0x98, 0xA5));
    private static readonly Brush GoodBrush = OverlayBrushes.Frozen(Color.FromRgb(0x7E, 0xE0, 0x81));
    private static readonly Brush WarnBrush = OverlayBrushes.Frozen(Color.FromRgb(0xF0, 0xB4, 0x29));
    private static readonly Brush StarBrush = OverlayBrushes.Frozen(Color.FromRgb(0xFF, 0xD7, 0x00));
    private static readonly Brush HeaderBrush = OverlayBrushes.Frozen(Color.FromRgb(0x3F, 0xD0, 0xC9));
    private static readonly Dictionary<string, BitmapSource?> Icons = new(StringComparer.OrdinalIgnoreCase);

    private readonly ToggleButton[] _pins = new ToggleButton[5];
    private bool _updating;

    public DraftPanel()
    {
        InitializeComponent();
        for (var i = 0; i < 5; i++)
        {
            var position = i + 1;
            _pins[i] = new ToggleButton { Content = position.ToString(CultureInfo.InvariantCulture), Style = (Style)Resources["ControlButton"], MinWidth = 18 };
            _pins[i].Click += (_, _) =>
            {
                if (!_updating)
                {
                    PinToggled?.Invoke(this, position);
                }
            };
            PinButtons.Children.Add(_pins[i]);
        }
    }

    /// <summary>Raised when the compact-view button is clicked (interactive mode).</summary>
    public event EventHandler? CompactToggled;

    /// <summary>Raised with a position (1-5) when its pin is clicked (interactive mode).</summary>
    public event EventHandler<int>? PinToggled;

    public DraftView? View { get; private set; }

    public void Show(DraftView view, IReadOnlyCollection<int> pinned)
    {
        View = view;
        _updating = true;
        try
        {
            CompactButton.IsChecked = view.Compact;
            for (var i = 0; i < 5; i++)
            {
                _pins[i].IsChecked = pinned.Contains(i + 1);
            }
        }
        finally
        {
            _updating = false;
        }

        TitleText.Text = view.Title;
        NoticeText.Text = view.Notice ?? string.Empty;
        NoticeText.Visibility = view.Notice is null ? Visibility.Collapsed : Visibility.Visible;
        Chips(AllyChips, view.Allies, showPosition: true);
        Chips(EnemyChips, view.Enemies, showPosition: false);
        PicksGrid.Visibility = view.Positions.Count == 0 && view.Allies.Count == 0 && view.Enemies.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

        PositionsPanel.Children.Clear();
        foreach (var position in view.Positions)
        {
            PositionsPanel.Children.Add(Header(position));
            foreach (var row in position.Rows)
            {
                PositionsPanel.Children.Add(Row(row));
            }
        }
    }

    public void ShowStatus(string text) => StatusText.Text = text;

    public void SetInteractive(bool interactive) =>
        ControlStrip.Visibility = interactive ? Visibility.Visible : Visibility.Collapsed;

    public void SetHighlighted(bool highlighted, Brush normal, Brush highlight)
    {
        Frame.BorderBrush = highlighted ? highlight : normal;
        Frame.BorderThickness = new Thickness(highlighted ? 2 : 1);
    }

    private void Compact_Click(object sender, RoutedEventArgs e)
    {
        if (!_updating)
        {
            CompactToggled?.Invoke(this, EventArgs.Empty);
        }
    }

    private static void Chips(Panel panel, IReadOnlyList<HeroChip> heroes, bool showPosition)
    {
        panel.Children.Clear();
        if (heroes.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = "—", FontSize = 10, Foreground = MutedBrush });
            return;
        }

        foreach (var hero in heroes)
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 0) };
            if (Icon(hero.IconPath) is { } icon)
            {
                chip.Children.Add(new Image { Source = icon, Width = 34, Height = 19, Stretch = Stretch.UniformToFill });
            }
            else
            {
                chip.Children.Add(new TextBlock { Text = hero.Name, FontSize = 10, Foreground = NameBrush });
            }

            if (showPosition && hero.Position is { } position)
            {
                chip.Children.Add(new TextBlock { Text = position.ToString(CultureInfo.InvariantCulture), FontSize = 9, Foreground = MutedBrush, Margin = new Thickness(1, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom });
            }

            panel.Children.Add(chip);
        }
    }

    private static FrameworkElement Header(PositionView position)
    {
        var header = new TextBlock { FontSize = 10, Margin = new Thickness(0, 6, 0, 1), Foreground = HeaderBrush, FontWeight = FontWeights.SemiBold };
        header.Inlines.Add($"{position.Position} · {position.Name}");
        if (position.Pinned)
        {
            header.Inlines.Add(new System.Windows.Documents.Run(" ●") { Foreground = MutedBrush });
        }

        if (position.TakenBy is { } taken)
        {
            header.Inlines.Add(new System.Windows.Documents.Run($"  {taken}") { Foreground = MutedBrush, FontWeight = FontWeights.Normal });
        }

        return header;
    }

    private static FrameworkElement Row(SuggestionView row)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1), Opacity = row.IsExtraFavorite ? 0.75 : 1 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (Icon(row.IconPath) is { } icon)
        {
            grid.Children.Add(new Image { Source = icon, Width = 32, Height = 18, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Left });
        }

        var name = new TextBlock { FontSize = 11, Foreground = NameBrush, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (row.IsFavorite)
        {
            name.Inlines.Add(new System.Windows.Documents.Run("★ ") { Foreground = StarBrush });
        }

        name.Inlines.Add(row.Name);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var badge = new TextBlock
        {
            Text = row.Badge + (row.LowConfidence ? " ~" : string.Empty),
            FontSize = 10,
            Foreground = row.Tone switch { BadgeTone.Good => GoodBrush, BadgeTone.Bad => WarnBrush, _ => MutedBrush },
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
        };
        Grid.SetColumn(badge, 2);
        grid.Children.Add(badge);
        return grid;
    }

    /// <summary>Hero portraits, decoded small once and frozen (shared across panels and threads).</summary>
    private static BitmapSource? Icon(string? path)
    {
        if (path is null)
        {
            return null;
        }

        lock (Icons)
        {
            if (Icons.TryGetValue(path, out var cached))
            {
                return cached;
            }

            BitmapSource? icon = null;
            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(path);
                bitmap.DecodePixelWidth = 72;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.EndInit();
                bitmap.Freeze();
                icon = bitmap;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
            {
                // A damaged portrait just shows the name instead.
            }

            Icons[path] = icon;
            return icon;
        }
    }
}

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Watchtower.App.Overlays;
using Watchtower.Core.Configuration;
using Watchtower.Core.Overlay;
using Watchtower.Draft.Vision;

namespace Watchtower.App.Draft;

/// <summary>
/// Lines the ten slot boxes up with the portraits on a draft screenshot (or the last live scan) and saves
/// the layout for that resolution. Works on images only; it never captures the screen itself.
/// </summary>
public partial class CalibrationWindow : Window
{
    private const double Step = 0.5;

    private static readonly Brush RadiantBrush = Overlays.OverlayBrushes.Frozen(Color.FromRgb(0x4C, 0xD1, 0x37));
    private static readonly Brush DireBrush = Overlays.OverlayBrushes.Frozen(Color.FromRgb(0xF0, 0x4E, 0x4E));

    private static readonly (string Name, string Label, Func<SlotLayout, double> Get, Func<SlotLayout, double, SlotLayout> Set)[] Parameters =
    [
        ("Top", "Top", l => l.Top, (l, v) => l with { Top = v }),
        ("SlotWidth", "Slot width", l => l.SlotWidth, (l, v) => l with { SlotWidth = v }),
        ("SlotHeight", "Slot height", l => l.SlotHeight, (l, v) => l with { SlotHeight = v }),
        ("Pitch", "Slot spacing", l => l.Pitch, (l, v) => l with { Pitch = v }),
        ("InnerGap", "Gap to the clock", l => l.InnerGap, (l, v) => l with { InnerGap = v }),
        ("CenterOffset", "Shift sideways", l => l.CenterOffset, (l, v) => l with { CenterOffset = v }),
    ];

    private readonly SlotLayoutStore _store;
    private readonly DraftCaptureService _capture;
    private readonly DraftAssistant? _assistant;
    private readonly AppSettings? _settings;
    private DraftPanel? _panelPreview;
    private bool _isScreenshot;
    private string _source = string.Empty;
    private readonly Rectangle[] _boxes = new Rectangle[10];
    private readonly Image[] _previews = new Image[10];
    private readonly Dictionary<string, TextBox> _fields = [];
    private BgraImage? _image;
    private PixelRect _client;
    private PixelRect _view;
    private SlotLayout _layout = SlotLayout.Default;
    private bool _updatingFields;

    internal CalibrationWindow(SlotLayoutStore store, DraftCaptureService capture, DraftAssistant? assistant = null, AppSettings? settings = null)
    {
        _store = store;
        _capture = capture;
        _assistant = assistant;
        _settings = settings;
        InitializeComponent();
        BuildParameterRows();
        for (var i = 0; i < _boxes.Length; i++)
        {
            _boxes[i] = new Rectangle
            {
                Stroke = i < 5 ? RadiantBrush : DireBrush,
                StrokeThickness = 1,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
            };
            ImageCanvas.Children.Add(_boxes[i]);
            _previews[i] = new Image { Height = 34, Margin = new Thickness(2), Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(_previews[i], BitmapScalingMode.NearestNeighbor);
            PreviewGrid.Children.Add(_previews[i]);
        }

        LastCaptureButton.IsEnabled = _capture.LastFrame is not null;
        PanelBox.IsEnabled = false;
        SaveButton.IsEnabled = false;
        RemoveButton.IsEnabled = false;
        ShowFields();
    }

    private void BuildParameterRows()
    {
        for (var row = 0; row < Parameters.Length; row++)
        {
            var (name, label, _, _) = Parameters[row];
            ParameterGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2) };
            var minus = new Button { Content = "−", Width = 26, Margin = new Thickness(0, 2, 4, 2), Padding = new Thickness(0), Tag = (name, -1.0) };
            var box = new TextBox { Margin = new Thickness(0, 2, 4, 2), TextAlignment = TextAlignment.Right, Tag = name };
            var plus = new Button { Content = "+", Width = 26, Margin = new Thickness(0, 2, 0, 2), Padding = new Thickness(0), Tag = (name, 1.0) };
            minus.Click += Nudge_Click;
            plus.Click += Nudge_Click;
            box.LostFocus += Field_Changed;
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    Field_Changed(box, e);
                }
            };
            Grid.SetRow(text, row);
            Grid.SetRow(minus, row);
            Grid.SetRow(box, row);
            Grid.SetRow(plus, row);
            Grid.SetColumn(minus, 1);
            Grid.SetColumn(box, 2);
            Grid.SetColumn(plus, 3);
            ParameterGrid.Children.Add(text);
            ParameterGrid.Children.Add(minus);
            ParameterGrid.Children.Add(box);
            ParameterGrid.Children.Add(plus);
            _fields[name] = box;
        }
    }

    private void LoadScreenshot_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Load a draft screenshot",
            Filter = "Screenshots (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var image = LoadImage(dialog.FileName);
            ShowImage(image, new PixelRect(0, 0, image.Width, image.Height), $"Screenshot: {System.IO.Path.GetFileName(dialog.FileName)}", isScreenshot: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or FileFormatException)
        {
            SetMessage("That file could not be read as an image: " + ex.Message, isError: true);
        }
    }

    private void LastCapture_Click(object sender, RoutedEventArgs e)
    {
        if (_capture.LastFrame is not { } frame)
        {
            SetMessage("No draft has been scanned since Watchtower started.", isError: true);
            return;
        }

        // The scan covers only the area around the slots; place the game area relative to it.
        var client = new PixelRect(frame.Client.X - frame.Region.X, frame.Client.Y - frame.Region.Y, frame.Client.Width, frame.Client.Height);
        ShowImage(frame.Strip, client, $"Last draft scan ({frame.CapturedAt.LocalDateTime:HH:mm:ss})");
    }

    /// <summary>The layout being edited.</summary>
    internal SlotLayout Layout => _layout;

    /// <summary>Where box <paramref name="index"/> is drawn, in image pixels (for tests).</summary>
    internal PixelRect BoxInImage(int index) => new(
        (int)Math.Round(Canvas.GetLeft(_boxes[index]) + _view.X),
        (int)Math.Round(Canvas.GetTop(_boxes[index]) + _view.Y),
        (int)Math.Round(_boxes[index].Width),
        (int)Math.Round(_boxes[index].Height));

    internal bool HasPreview(int index) => _previews[index].Source is not null;

    /// <summary>Sets a parameter by name (Top, SlotWidth, SlotHeight, Pitch, InnerGap, CenterOffset).</summary>
    internal void SetParameter(string name, double value) => Change(name, _ => value);

    internal void SaveCurrent() => Save_Click(this, new RoutedEventArgs());

    internal string Message => MessageText.Text;

    internal void ShowImage(BgraImage image, PixelRect client, string source, bool isScreenshot = false)
    {
        _image = image;
        _client = client;
        _isScreenshot = isScreenshot;
        _source = source;
        var (layout, layoutSource) = _store.For(client.Width, client.Height);
        _layout = layout;
        PanelBox.IsEnabled = isScreenshot && _assistant is not null;
        _view = isScreenshot && PanelBox.IsChecked == true ? new PixelRect(0, 0, image.Width, image.Height) : ViewFor(image, client, layout);
        SourceText.Text = source;
        ResolutionText.Text = $"Resolution {client.Width}×{client.Height}";
        LayoutSourceText.Text = $"Using: {layoutSource}";
        if (client.Width < 640 || client.Height < 360)
        {
            SetMessage("This image is very small; use a full-screen screenshot.", isError: true);
        }
        else
        {
            SetMessage(string.Empty, isError: false);
        }

        ShotImage.Source = ToBitmap(image.Crop(_view) ?? image);
        ShotImage.Width = _view.Width;
        ShotImage.Height = _view.Height;
        ImageCanvas.Width = _view.Width;
        ImageCanvas.Height = _view.Height;
        EmptyText.Visibility = Visibility.Collapsed;

        SaveButton.IsEnabled = true;
        RemoveButton.IsEnabled = _store.Profiles.ContainsKey(SlotLayoutStore.Key(client.Width, client.Height));
        ApplyZoom();
        ShowFields();
        Redraw();
        PlacePanelPreview();
        ImageScroller.Focus();
    }

    private void PanelBox_Click(object sender, RoutedEventArgs e)
    {
        if (_image is not null && _isScreenshot)
        {
            var layout = _layout;
            ShowImage(_image, _client, _source, isScreenshot: true);
            _layout = layout; // keep unsaved edits
            ShowFields();
            Redraw();
        }
    }

    /// <summary>Draws the real draft panel where the overlay will put it (default or saved position, current size setting).</summary>
    private void PlacePanelPreview()
    {
        var show = PanelBox.IsChecked == true && _isScreenshot && _assistant is not null && _settings is not null;
        if (!show)
        {
            if (_panelPreview is not null)
            {
                _panelPreview.Visibility = Visibility.Collapsed;
            }

            return;
        }

        if (_panelPreview is null)
        {
            _panelPreview = new DraftPanel { IsHitTestVisible = false };
            ImageCanvas.Children.Add(_panelPreview);
        }

        _panelPreview.Show(_assistant!.Preview(), _settings!.Draft.PinnedPositions);
        _panelPreview.ShowStatus("Preview with a sample draft. Move the real panel with Unlock / reposition overlays in the tray.");
        var scale = OverlayLayout.ContentScale(_client, 1, _settings.Overlay.DraftScale);
        _panelPreview.LayoutTransform = new ScaleTransform(scale, scale);
        _panelPreview.Visibility = Visibility.Visible;
        _panelPreview.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = new PixelSize((int)Math.Round(_panelPreview.DesiredSize.Width), (int)Math.Round(_panelPreview.DesiredSize.Height));
        var saved = _settings.Overlay.Positions.TryGetValue(OverlayLayout.PositionKey(OverlayKind.Draft, _client), out var position)
            ? new OverlayFraction(position.X, position.Y)
            : (OverlayFraction?)null;
        var (x, y) = OverlayLayout.Resolve(OverlayKind.Draft, _client, size, saved);
        Canvas.SetLeft(_panelPreview, x - _view.X);
        Canvas.SetTop(_panelPreview, y - _view.Y);
        PanelBounds = new PixelRect(x, y, size.Width, size.Height);
    }

    /// <summary>Where the previewed panel sits, in image pixels (for tests).</summary>
    internal PixelRect? PanelBounds { get; private set; }

    internal void SetPanelPreview(bool show)
    {
        PanelBox.IsChecked = show;
        PanelBox_Click(this, new RoutedEventArgs());
    }

    /// <summary>The part of the image shown: the top of the game area around the bar (all of a scan strip).</summary>
    private static PixelRect ViewFor(BgraImage image, PixelRect client, SlotLayout layout)
    {
        if (client.X < 0 || client.Y < 0 || client.Width > image.Width || client.Height > image.Height)
        {
            return new PixelRect(0, 0, image.Width, image.Height); // a scan strip: show all of it
        }

        var scale = SlotLayout.ScaleFor(client.Width, client.Height);
        var halfWidth = (int)Math.Round(Math.Max(700, layout.InnerGap + (6 * layout.Pitch) + 100) * scale);
        var centre = client.X + (client.Width / 2);
        var x0 = Math.Max(0, centre - halfWidth);
        var x1 = Math.Min(image.Width, centre + halfWidth);
        var height = (int)Math.Round(Math.Max(160, layout.Top + (layout.SlotHeight * 3)) * scale);
        return new PixelRect(x0, client.Y, x1 - x0, Math.Min(height, image.Height - client.Y));
    }

    private void Redraw()
    {
        if (_image is null)
        {
            return;
        }

        var problem = _layout.Validate();
        for (var i = 0; i < DraftSlot.All.Count; i++)
        {
            var rect = _layout.SlotRect(_client, DraftSlot.All[i]);
            var box = _boxes[i];
            Canvas.SetLeft(box, rect.X - _view.X);
            Canvas.SetTop(box, rect.Y - _view.Y);
            box.Width = rect.Width;
            box.Height = rect.Height;
            box.StrokeThickness = Math.Max(1, rect.Height / 40.0);
            box.Visibility = Visibility.Visible;
            var crop = _image.Crop(rect);
            _previews[i].Source = crop is null ? null : ToBitmap(crop);
        }

        SaveButton.IsEnabled = problem is null;
        if (problem is not null)
        {
            SetMessage($"These numbers do not make sense ({problem}).", isError: true);
        }
    }

    private void ShowFields()
    {
        _updatingFields = true;
        try
        {
            foreach (var (name, _, get, _) in Parameters)
            {
                _fields[name].Text = get(_layout).ToString("0.0", CultureInfo.InvariantCulture);
            }
        }
        finally
        {
            _updatingFields = false;
        }
    }

    private void Change(string name, Func<double, double> change)
    {
        var parameter = Parameters.First(p => p.Name == name);
        _layout = parameter.Set(_layout, Math.Round(change(parameter.Get(_layout)) * 2, MidpointRounding.AwayFromZero) / 2);
        ShowFields();
        Redraw();
    }

    private void Nudge_Click(object sender, RoutedEventArgs e)
    {
        var (name, direction) = ((string, double))((Button)sender).Tag;
        var factor = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5 : 1;
        Change(name, v => v + (direction * Step * factor));
    }

    private void Field_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingFields || sender is not TextBox { Tag: string name } box)
        {
            return;
        }

        if (double.TryParse(box.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            Change(name, _ => value);
        }
        else
        {
            ShowFields();
        }
    }

    private void Image_KeyDown(object sender, KeyEventArgs e)
    {
        var step = Step * (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 5 : 1);
        switch (e.Key)
        {
            case Key.Left:
                Change("CenterOffset", v => v - step);
                break;
            case Key.Right:
                Change("CenterOffset", v => v + step);
                break;
            case Key.Up:
                Change("Top", v => v - step);
                break;
            case Key.Down:
                Change("Top", v => v + step);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void Image_MouseDown(object sender, MouseButtonEventArgs e) => ImageScroller.Focus();

    private void ZoomBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyZoom();

    private void ImageScroller_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyZoom();

    private void ApplyZoom()
    {
        if (ImageCanvas is null || _image is null || _view.Width <= 0)
        {
            return;
        }

        var zoom = ZoomBox.SelectedIndex switch
        {
            1 => 1.0,
            2 => 2.0,
            _ => Math.Max(0.05, (ImageScroller.ActualWidth - 24) / _view.Width),
        };
        ImageCanvas.LayoutTransform = new ScaleTransform(zoom, zoom);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _store.Save(_client.Width, _client.Height, _layout);
            RemoveButton.IsEnabled = true;
            LayoutSourceText.Text = $"Using: calibrated for {SlotLayoutStore.Key(_client.Width, _client.Height)}";
            SetMessage($"Saved for {_client.Width}×{_client.Height}. The next draft uses it.", isError: false);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            SetMessage("Could not save: " + ex.Message, isError: true);
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _layout = SlotLayout.Default;
        ShowFields();
        Redraw();
        SetMessage("Back to the built-in defaults (not saved yet).", isError: false);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_store.Remove(_client.Width, _client.Height))
        {
            RemoveButton.IsEnabled = false;
            SetMessage($"Removed the saved calibration for {_client.Width}×{_client.Height}.", isError: false);
        }
    }

    private void SetMessage(string text, bool isError)
    {
        MessageText.Text = text;
        MessageText.Foreground = isError ? Brushes.Firebrick : Brushes.DarkGreen;
    }

    internal static BgraImage LoadImage(string path)
    {
        var decoder = BitmapDecoder.Create(new Uri(System.IO.Path.GetFullPath(path)), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return new BgraImage(converted.PixelWidth, converted.PixelHeight, pixels);
    }

    private static BitmapSource ToBitmap(BgraImage image)
    {
        var bitmap = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Pixels, image.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }
}

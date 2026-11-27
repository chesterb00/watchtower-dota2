using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Watchtower.Audio;
using Watchtower.Timers;
using Watchtower.Timers.Config;

namespace Watchtower.App.Settings;

/// <summary>Timers tab: a per-timer editor over timers.jsonc (validated, backed up, applied on Save).</summary>
public partial class SettingsWindow
{
    private readonly List<TimerRowEditor> _timerRows = [];
    private TimerConfigFile? _timerDraft;
    private bool _timerDirty;
    private bool _loadingTimers;

    private void LoadTimerEditor()
    {
        _loadingTimers = true;
        try
        {
            TimerGrid.Children.Clear();
            TimerGrid.RowDefinitions.Clear();
            TimerGrid.ColumnDefinitions.Clear();
            _timerRows.Clear();
            _timerDraft = TimerConfigWriter.Parse(_timers.ReadText());
            if (_timerDraft?.Timers is not { Count: > 0 } entries)
            {
                TimerEditMessage.Text = "timers.jsonc is not valid JSON, so it can't be edited here. Fix it in a text editor or restore the defaults.";
                TimerEditMessage.Foreground = Red;
                SetTimersDirty(false);
                return;
            }

            foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            {
                TimerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            }

            AddTimerRow(0, ["Timer", "On", "HUD", "Speak", "Warn at (s)", "Volume", "Sound", string.Empty], header: true);
            var defaults = AudioFor(null, _timerDraft.AudioDefaults);
            for (var i = 0; i < entries.Count; i++)
            {
                if (entries[i] is { Id: { Length: > 0 } } entry)
                {
                    _timerRows.Add(CreateRow(entry, AudioFor(entry.Audio, _timerDraft.AudioDefaults), defaults, _timerRows.Count + 1));
                }
            }

            var display = _timerDraft.Display;
            MaxRowsBox.Text = (display?.MaxRows ?? DisplayOptions.Default.MaxRows).ToString(CultureInfo.InvariantCulture);
            FlashBox.Text = (display?.FlashUnderSeconds ?? DisplayOptions.Default.FlashUnderSeconds).ToString(CultureInfo.InvariantCulture);
            NowBox.Text = (display?.JustSpawnedSeconds ?? DisplayOptions.Default.JustSpawnedSeconds).ToString(CultureInfo.InvariantCulture);
            TimerEditMessage.Text = string.Empty;
            SetTimersDirty(false);
        }
        finally
        {
            _loadingTimers = false;
        }
    }

    private TimerRowEditor CreateRow(TimerEntry entry, AudioOptions audio, AudioOptions defaults, int row)
    {
        TimerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var editor = new TimerRowEditor(entry, defaults)
        {
            Label = new TextBlock { Text = entry.Label ?? entry.Id, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 14, 3) },
            Enabled = new CheckBox { IsChecked = entry.Enabled ?? true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 14, 3) },
            Visible = new CheckBox { IsChecked = entry.Visible ?? true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 14, 3) },
            Speak = new CheckBox { IsChecked = audio.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 14, 3) },
            Leads = new TextBox { Text = TimerConfigWriter.FormatLeads(audio.Leads), Width = 90, Margin = new Thickness(0, 3, 14, 3) },
            Volume = new Slider { Minimum = 0, Maximum = 100, Value = Math.Round(audio.Volume * 100), Width = 80, VerticalAlignment = VerticalAlignment.Center },
            VolumeText = new TextBlock { Width = 38, Margin = new Thickness(4, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center },
            SoundText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 6, 3) },
            SoundPath = audio.Sound,
        };
        editor.VolumeText.Text = $"{editor.Volume.Value:0}%";
        UpdateSoundText(editor);

        var volumePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
        volumePanel.Children.Add(editor.Volume);
        volumePanel.Children.Add(editor.VolumeText);

        var pick = new Button { Content = "…", ToolTip = "Choose a .wav, .mp3 or .ogg file", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 3, 4, 3) };
        var clear = new Button { Content = "×", ToolTip = "Use the spoken cue instead", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 3, 0, 3) };
        var soundPanel = new DockPanel();
        DockPanel.SetDock(clear, Dock.Right);
        DockPanel.SetDock(pick, Dock.Right);
        soundPanel.Children.Add(clear);
        soundPanel.Children.Add(pick);
        soundPanel.Children.Add(editor.SoundText);
        var preview = new Button { Content = "▶", ToolTip = "Play this timer's alert", Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(8, 3, 0, 3) };

        editor.Enabled.Click += (_, _) => SetTimersDirty(true);
        editor.Visible.Click += (_, _) => SetTimersDirty(true);
        editor.Speak.Click += (_, _) => SetTimersDirty(true);
        editor.Leads.TextChanged += (_, _) => TimerEdit_Changed(this, new RoutedEventArgs());
        editor.Volume.ValueChanged += (_, e) =>
        {
            editor.VolumeText.Text = $"{e.NewValue:0}%";
            SetTimersDirty(true);
        };
        pick.Click += (_, _) => PickSound(editor);
        clear.Click += (_, _) =>
        {
            editor.SoundPath = null;
            UpdateSoundText(editor);
            SetTimersDirty(true);
        };
        preview.Click += (_, _) => PreviewTimer(editor);

        UIElement[] cells = [editor.Label, editor.Enabled, editor.Visible, editor.Speak, editor.Leads, volumePanel, soundPanel, preview];
        for (var column = 0; column < cells.Length; column++)
        {
            Grid.SetRow(cells[column], row);
            Grid.SetColumn(cells[column], column);
            TimerGrid.Children.Add(cells[column]);
        }

        return editor;
    }

    private void AddTimerRow(int row, string[] headers, bool header)
    {
        TimerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var column = 0; column < headers.Length; column++)
        {
            var text = new TextBlock { Text = headers[column], Foreground = Grey, FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 0, 14, 4) };
            Grid.SetRow(text, row);
            Grid.SetColumn(text, column);
            TimerGrid.Children.Add(text);
        }
    }

    private void TimerEdit_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loadingTimers)
        {
            SetTimersDirty(true);
        }
    }

    private void SetTimersDirty(bool dirty)
    {
        if (_loadingTimers && dirty)
        {
            return;
        }

        _timerDirty = dirty;
        SaveTimersButton.IsEnabled = dirty;
        DiscardTimersButton.IsEnabled = dirty;
        if (dirty)
        {
            TimerEditMessage.Text = "Unsaved changes.";
            TimerEditMessage.Foreground = Amber;
        }
    }

    private void SaveTimers_Click(object sender, RoutedEventArgs e)
    {
        if (_timerDraft is null)
        {
            return;
        }

        var problems = new List<string>();
        foreach (var row in _timerRows)
        {
            var leads = TimerConfigWriter.ParseLeads(row.Leads.Text, out var leadError);
            if (leads is null || leads.Count == 0)
            {
                problems.Add($"{row.Label.Text}: {leadError ?? "add at least one warning time."}");
                continue;
            }

            var entry = row.Entry;
            entry.Enabled = row.Enabled.IsChecked == true ? null : false;
            entry.Visible = row.Visible.IsChecked == true ? null : false;
            entry.Audio ??= new AudioEntry();
            entry.Audio.Enabled = row.Speak.IsChecked == true;
            entry.Audio.Leads = leads.SequenceEqual(row.Defaults.Leads) ? null : leads;
            var volume = Math.Round(row.Volume.Value) / 100;
            entry.Audio.Volume = Math.Abs(volume - row.Defaults.Volume) < 0.001 ? null : volume;
            entry.Audio.Sound = row.SoundPath;
        }

        _timerDraft.Display ??= new DisplayEntry();
        _timerDraft.Display.MaxRows = ParseIntOrProblem(MaxRowsBox.Text, "Countdowns shown at once", problems);
        _timerDraft.Display.FlashUnderSeconds = ParseIntOrProblem(FlashBox.Text, "Highlight last (s)", problems);
        _timerDraft.Display.JustSpawnedSeconds = ParseIntOrProblem(NowBox.Text, "Show NOW for (s)", problems);

        if (problems.Count == 0)
        {
            problems.AddRange(_timers.Save(TimerConfigWriter.Write(_timerDraft)));
        }

        if (problems.Count > 0)
        {
            TimerEditMessage.Text = "Not saved:\n" + string.Join("\n", problems.Take(6));
            TimerEditMessage.Foreground = Red;
            return;
        }

        LoadTimerEditor();
        TimerEditMessage.Text = "Saved. The HUD and sound alerts use the new settings now.";
        TimerEditMessage.Foreground = Green;
    }

    private void DiscardTimers_Click(object sender, RoutedEventArgs e)
    {
        LoadTimerEditor();
        TimerEditMessage.Text = "Changes discarded.";
        TimerEditMessage.Foreground = Grey;
    }

    private void OnTimerFileChanged(object? sender, TimerConfigSnapshot snapshot) =>
        Dispatcher.BeginInvoke(() =>
        {
            RefreshTimers();
            if (!_timerDirty)
            {
                LoadTimerEditor(); // edited outside Settings: show the new values
            }
        });

    private void PickSound(TimerRowEditor row)
    {
        var dialog = new OpenFileDialog
        {
            Title = $"Sound for {row.Label.Text}",
            Filter = "Sound files (*.wav;*.mp3;*.ogg)|*.wav;*.mp3;*.ogg",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var samples = SoundFiles.Load(dialog.FileName);
            if (samples.Length == 0)
            {
                throw new InvalidDataException("The file contains no audio.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or FormatException or System.Runtime.InteropServices.COMException)
        {
            TimerEditMessage.Text = $"{Path.GetFileName(dialog.FileName)} can't be played: {ex.Message}";
            TimerEditMessage.Foreground = Red;
            return;
        }

        row.SoundPath = dialog.FileName;
        UpdateSoundText(row);
        SetTimersDirty(true);
    }

    private void PreviewTimer(TimerRowEditor row)
    {
        var leads = TimerConfigWriter.ParseLeads(row.Leads.Text, out _) ?? [30];
        var lead = leads.Count > 0 ? leads[^1] : 30;
        var audio = new AudioOptions(true, leads, Math.Round(row.Volume.Value) / 100, row.SoundPath, new Dictionary<int, string>());
        var kind = string.Equals(row.Entry.Type, "roshan", StringComparison.OrdinalIgnoreCase) ? "roshan" : row.Entry.Id!;
        _audio.Preview(new AlertEvent(kind, row.Label.Text, AlertKind.BeforeSpawn, lead, 0, AlertScheduler.PriorityOf(kind), audio));
    }

    private static void UpdateSoundText(TimerRowEditor row)
    {
        row.SoundText.Text = row.SoundPath is null ? "spoken cue" : Path.GetFileName(row.SoundPath);
        row.SoundText.ToolTip = row.SoundPath;
        row.SoundText.Foreground = row.SoundPath is null ? Grey : Brushes.Black;
    }

    private static AudioOptions AudioFor(AudioEntry? entry, AudioEntry? defaults)
    {
        var baseline = new AudioOptions(
            defaults?.Enabled ?? AudioOptions.Default.Enabled,
            defaults?.Leads ?? [.. AudioOptions.Default.Leads],
            defaults?.Volume ?? AudioOptions.Default.Volume,
            defaults?.Sound,
            new Dictionary<int, string>());
        return entry is null
            ? baseline
            : baseline with
            {
                Enabled = entry.Enabled ?? baseline.Enabled,
                Leads = entry.Leads ?? baseline.Leads,
                Volume = entry.Volume ?? baseline.Volume,
                Sound = entry.Sound ?? baseline.Sound,
            };
    }

    private static int? ParseIntOrProblem(string text, string name, List<string> problems)
    {
        if (int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        problems.Add($"{name}: \"{text}\" is not a whole number.");
        return null;
    }

    private sealed class TimerRowEditor(TimerEntry entry, AudioOptions defaults)
    {
        public TimerEntry Entry { get; } = entry;

        public AudioOptions Defaults { get; } = defaults;

        public required TextBlock Label { get; init; }

        public required CheckBox Enabled { get; init; }

        public required CheckBox Visible { get; init; }

        public required CheckBox Speak { get; init; }

        public required TextBox Leads { get; init; }

        public required Slider Volume { get; init; }

        public required TextBlock VolumeText { get; init; }

        public required TextBlock SoundText { get; init; }

        public string? SoundPath { get; set; }
    }
}

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Watchtower.App.Draft;
using Watchtower.App.Hotkeys;
using Watchtower.Audio;
using Watchtower.Core.Hotkeys;
using Watchtower.Core;
using Watchtower.Core.Configuration;
using Watchtower.Gsi;
using Watchtower.Gsi.Config;
using Watchtower.Gsi.State;
using Watchtower.Gsi.Steam;
using Watchtower.Timers;
using Watchtower.Timers.Config;

namespace Watchtower.App.Settings;

/// <summary>
/// Settings window: Status (live GSI connection, refreshed every second), Timers (editor), Overlays,
/// Hotkeys (recorder), Audio, Draft data (meta statistics and STRATZ token) and Backup (export / import / reset). Everything except timer edits applies
/// immediately; timer edits are validated and written on Save.
/// </summary>
public partial class SettingsWindow : Window
{
    private static readonly Brush Green = Overlays.OverlayBrushes.Frozen(Color.FromRgb(0x2E, 0xA0, 0x43));
    private static readonly Brush Amber = Overlays.OverlayBrushes.Frozen(Color.FromRgb(0xD9, 0x8E, 0x04));
    private static readonly Brush Red = Overlays.OverlayBrushes.Frozen(Color.FromRgb(0xC9, 0x2A, 0x2A));
    private static readonly Brush Grey = Overlays.OverlayBrushes.Frozen(Color.FromRgb(0x99, 0x99, 0x99));
    private static readonly Brush Blue = Overlays.OverlayBrushes.Frozen(Color.FromRgb(0x2F, 0x6F, 0xD6));

    private readonly AppPaths _paths;
    private readonly AppSettings _settings;
    private readonly GsiService _gsi;
    private readonly Action<string> _openFolder;
    private readonly Action _saveSettings;
    private readonly Action _applyOverlaySettings;
    private readonly TimerConfigStore _timers;
    private readonly HotkeyManager _hotkeys;
    private readonly AudioManager _audio;
    private readonly Action _applyAudioSettings;
    private readonly Action _resetOverlayPositions;
    private readonly Action _applyAllSettings;
    private readonly MetaDataController _meta;
    private readonly Watchtower.Draft.Vision.DraftCaptureService _capture;
    private readonly Watchtower.Draft.Vision.Matching.DraftRecognizer _recognizer;
    private readonly Watchtower.Draft.Vision.SlotLayoutStore _slotLayouts;
    private readonly Action _openCalibration;
    private readonly Action _applyDraftSettings;
    private bool _loadingAudio;
    private readonly Action<string> _openFile;
    private readonly DispatcherTimer _refresh;
    private readonly Dictionary<HotkeyAction, (TextBox Box, TextBlock Status)> _hotkeyRows = [];
    private readonly Dictionary<HotkeyAction, (string Text, Brush Brush, DateTime Until)> _hotkeyMessages = [];
    private string _lastNoticeKey = string.Empty;

    internal SettingsWindow(
        AppPaths paths,
        AppSettings settings,
        GsiService gsi,
        TimerConfigStore timers,
        HotkeyManager hotkeys,
        AudioManager audio,
        MetaDataController meta,
        Watchtower.Draft.Vision.DraftCaptureService capture,
        Watchtower.Draft.Vision.Matching.DraftRecognizer recognizer,
        Watchtower.Draft.Vision.SlotLayoutStore slotLayouts,
        Action openCalibration,
        Action applyDraftSettings,
        Action<string> openFolder,
        Action<string> openFile,
        Action saveSettings,
        Action applyOverlaySettings,
        Action applyAudioSettings,
        Action resetOverlayPositions,
        Action applyAllSettings)
    {
        _resetOverlayPositions = resetOverlayPositions;
        _applyAllSettings = applyAllSettings;
        _paths = paths;
        _settings = settings;
        _gsi = gsi;
        _timers = timers;
        _hotkeys = hotkeys;
        _audio = audio;
        _meta = meta;
        _capture = capture;
        _recognizer = recognizer;
        _slotLayouts = slotLayouts;
        _openCalibration = openCalibration;
        _applyDraftSettings = applyDraftSettings;
        _applyAudioSettings = applyAudioSettings;
        _openFolder = openFolder;
        _openFile = openFile;
        _saveSettings = saveSettings;
        _applyOverlaySettings = applyOverlaySettings;
        InitializeComponent();

        VersionText.Text = $"Version {AppInfo.Version}";
        SettingsPath.Text = paths.SettingsFile;
        CachePath.Text = paths.CacheDirectory;
        LogPath.Text = paths.LogDirectory;
        ModeText.Text = paths.IsPortable
            ? "Portable mode: everything is stored next to the executable (portable.txt found)."
            : "Installed mode. To run portable, put an empty portable.txt next to Watchtower.exe.";

        BuildHotkeyRows();
        LoadAudioControls();
        LoadOverlayControls();
        LoadTimerEditor();
        LoadDraftDataControls();
        _timers.Changed += OnTimerFileChanged;
        Closed += (_, _) => _timers.Changed -= OnTimerFileChanged;

        _refresh = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            RefreshGsi();
            RefreshMetaButtons();
            RefreshCaptureStatus();
        }, Dispatcher);
        Loaded += (_, _) => RefreshGsi();
        Closed += (_, _) => _refresh.Stop();
        _refresh.Start();
    }

    private void LoadAudioControls()
    {
        _loadingAudio = true;
        try
        {
            var audio = _settings.Audio;
            var devices = AudioManager.ListOutputs().ToList();
            if (audio.OutputDeviceId is { } savedId && devices.All(d => d.Id != savedId))
            {
                devices.Add(new AudioDeviceInfo(savedId, $"{audio.OutputDeviceName ?? "Saved device"} (not connected)"));
            }

            DeviceBox.ItemsSource = devices;
            DeviceBox.SelectedItem = devices.FirstOrDefault(d => d.Id == audio.OutputDeviceId) ?? devices[0];
            VolumeSlider.Value = Math.Round(audio.MasterVolume * 100);
            VolumeText.Text = $"{VolumeSlider.Value:0}%";
            VoiceBox.IsChecked = audio.VoiceCues;
            ChimeBox.IsChecked = audio.Chimes;
            MuteBox.IsChecked = audio.Muted;
            VoiceBox.IsEnabled = _audio.VoiceAvailable;
            VoiceInfoText.Text = _audio.VoiceName is { } voice
                ? $"Voice: {voice} (built into Windows, works offline)."
                : "No Windows speech voice is installed, so alerts use chimes only. Add one in Windows Settings > Time & language > Speech.";
        }
        finally
        {
            _loadingAudio = false;
        }
    }

    private void DeviceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingAudio || DeviceBox.SelectedItem is not AudioDeviceInfo device)
        {
            return;
        }

        _settings.Audio.OutputDeviceId = device.Id;
        _settings.Audio.OutputDeviceName = device.Id is null ? null : device.Name.Replace(" (not connected)", string.Empty, StringComparison.Ordinal);
        _applyAudioSettings();
    }

    private void RefreshDevices_Click(object sender, RoutedEventArgs e) => LoadAudioControls();

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeText is not null)
        {
            VolumeText.Text = $"{e.NewValue:0}%";
        }
    }

    private void VolumeSlider_Committed(object sender, RoutedEventArgs e)
    {
        if (_loadingAudio)
        {
            return;
        }

        var volume = Math.Round(VolumeSlider.Value) / 100;
        if (Math.Abs(volume - _settings.Audio.MasterVolume) > 0.001)
        {
            _settings.Audio.MasterVolume = volume;
            _applyAudioSettings();
        }
    }

    private void AudioOption_Click(object sender, RoutedEventArgs e)
    {
        _settings.Audio.VoiceCues = VoiceBox.IsChecked == true;
        _settings.Audio.Chimes = ChimeBox.IsChecked == true;
        _settings.Audio.Muted = MuteBox.IsChecked == true;
        _applyAudioSettings();
    }

    private void TestSound_Click(object sender, RoutedEventArgs e)
    {
        VolumeSlider_Committed(sender, e);
        _audio.PlayTest();
    }

    private void BuildHotkeyRows()
    {
        var row = 0;
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            HotkeyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = HotkeyDefaults.DisplayName(action), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 12, 3) };
            var box = new TextBox
            {
                IsReadOnly = true,
                IsReadOnlyCaretVisible = false,
                Width = 150,
                FontFamily = new FontFamily("Consolas"),
                Margin = new Thickness(0, 3, 6, 3),
                Cursor = Cursors.Hand,
                Tag = action,
                ToolTip = "Click, then press the new key combination",
            };
            box.GotKeyboardFocus += (_, _) => StartRecording(box);
            box.LostKeyboardFocus += (_, _) => StopRecording();
            box.PreviewKeyDown += Recorder_PreviewKeyDown;
            var clear = new Button { Content = "Clear", Tag = action, Margin = new Thickness(0, 3, 8, 3) };
            clear.Click += (_, _) => ApplyHotkey(action, null);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };

            foreach (var (element, column) in new (UIElement, int)[] { (label, 0), (box, 1), (clear, 2), (status, 3) })
            {
                Grid.SetRow(element, row);
                Grid.SetColumn(element, column);
                HotkeyGrid.Children.Add(element);
            }

            _hotkeyRows[action] = (box, status);
            row++;
        }

        RefreshHotkeys();
    }

    private void RefreshHotkeys()
    {
        foreach (var status in _hotkeys.Status())
        {
            var (box, text) = _hotkeyRows[status.Action];
            if (!box.IsKeyboardFocused)
            {
                box.Text = status.Gesture ?? "(none)";
            }

            if (_hotkeyMessages.TryGetValue(status.Action, out var message) && DateTime.UtcNow < message.Until)
            {
                text.Text = message.Text;
                text.Foreground = message.Brush;
                continue;
            }

            (text.Text, text.Foreground) = status switch
            {
                { Error: { } error } => (error, Red),
                { Gesture: null } => ("disabled", Grey),
                { Registered: false } when _hotkeys.IsSuspended => ("paused while recording", Grey),
                { Registered: false } => ("not active", Amber),
                { Warning: { } warning } => ("✓ active · " + warning, Amber),
                _ => ("✓ active", Green),
            };
        }
    }

    private void StartRecording(TextBox box)
    {
        _hotkeys.Suspend();
        box.Text = "press keys…";
        RefreshHotkeys();
    }

    private void StopRecording()
    {
        _hotkeys.Resume();
        RefreshHotkeys();
    }

    private void Recorder_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var box = (TextBox)sender;
        var action = (HotkeyAction)box.Tag;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            Keyboard.ClearFocus();
            return;
        }

        var modifiers = HotkeyModifiers.None;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            modifiers |= HotkeyModifiers.Control;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            modifiers |= HotkeyModifiers.Alt;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            modifiers |= HotkeyModifiers.Shift;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows))
        {
            modifiers |= HotkeyModifiers.Win;
        }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            box.Text = HotkeyGesture.Format(modifiers, "…");
            return;
        }

        if (HotkeyKeys.NameFor((uint)KeyInterop.VirtualKeyFromKey(key)) is not { } name)
        {
            SetHotkeyMessage(action, $"{key} can't be used for a hotkey.", Red);
            return;
        }

        if (ApplyHotkey(action, HotkeyGesture.Format(modifiers, name)))
        {
            Keyboard.ClearFocus();
        }
        else
        {
            box.Text = "press keys…";
        }
    }

    /// <summary>Binds (or clears, when null) one action, saving settings on success.</summary>
    private bool ApplyHotkey(HotkeyAction action, string? gesture)
    {
        var result = _hotkeys.Bind(action, gesture);
        if (result.Success)
        {
            _settings.Hotkeys.Set(action, gesture);
            _saveSettings();
            SetHotkeyMessage(action, gesture is null ? "disabled" : "✓ saved" + (result.Warning is null ? string.Empty : " · " + result.Warning), result.Warning is null ? Green : Amber);
        }
        else
        {
            SetHotkeyMessage(action, result.Message, Red);
        }

        RefreshHotkeys();
        return result.Success;
    }

    private void SetHotkeyMessage(HotkeyAction action, string text, Brush brush)
    {
        _hotkeyMessages[action] = (text, brush, DateTime.UtcNow.AddSeconds(6));
        RefreshHotkeys();
    }

    private void ResetHotkeys_Click(object sender, RoutedEventArgs e)
    {
        // Clear first, so swapped bindings cannot block each other as duplicates.
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            _hotkeys.Bind(action, null);
        }

        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            ApplyHotkey(action, HotkeyDefaults.For(action));
        }
    }

    private void RefreshTimers()
    {
        var snapshot = _timers.Current;
        var config = snapshot.Config;
        var countdowns = config.Timers.Count(t => t.Enabled && t.Kind == TimerKind.Schedule);
        TimersStatusText.Text = snapshot.Source switch
        {
            TimerConfigSource.File => $"{config.Timers.Count} timers loaded from timers.jsonc (patch {config.Patch ?? "?"}): {countdowns} countdowns plus Tormentor and Roshan.",
            TimerConfigSource.LastValid => "timers.jsonc has a problem. Still using the last valid version.",
            _ => "timers.jsonc has a problem. Using the built-in 7.42 defaults.",
        };
        TimersErrorText.Text = string.Join(Environment.NewLine, snapshot.Errors.Take(5));
        TimersErrorText.Visibility = snapshot.Errors.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void EditTimers_Click(object sender, RoutedEventArgs e) => _openFile(_timers.FilePath);

    private void RestoreTimers_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "Replace timers.jsonc with the built-in patch 7.42 defaults?\n\nYour current file is kept as timers.jsonc.bak.",
            "Watchtower",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);
        if (answer == MessageBoxResult.OK)
        {
            _timers.RestoreDefaults();
            RefreshTimers();
            LoadTimerEditor();
            TimerEditMessage.Text = "Restored the 7.42 defaults.";
        }
    }

    private void RefreshGsi()
    {
        RefreshTimers();
        RefreshHotkeys();
        var s = _gsi.GetSnapshot();

        (StatusDot.Fill, StatusText.Text) = s.Connection switch
        {
            GsiConnectionStatus.Connected => (Green, $"Connected · {DescribeState(s.State)} · overlay: {s.Mode}"),
            GsiConnectionStatus.Lost => (Amber, $"Dota 2 stopped sending data ({FormatAge(s.SinceLastPayload)} ago)"),
            _ => (s.Notices.Any(n => n.Severity == NoticeSeverity.Error) ? Red : Grey, "Waiting for Dota 2…"),
        };

        var noticeKey = string.Join("|", s.Notices.Select(n => n.Id));
        if (noticeKey != _lastNoticeKey)
        {
            _lastNoticeKey = noticeKey;
            NoticeList.ItemsSource = s.Notices.Select(n => new
            {
                n.Title,
                n.Message,
                Brush = n.Severity switch { NoticeSeverity.Error => Red, NoticeSeverity.Warning => Amber, _ => Blue },
            }).ToList();
        }

        DotaFolderText.Text = s.DotaDirectory ?? "Not found";
        ConfigText.Text = s.ConfigPath is null
            ? "—"
            : s.ConfigState switch
            {
                GsiConfigState.UpToDate => "Installed",
                GsiConfigState.Outdated => "Installed but outdated",
                _ => s.AutoInstallConfig ? "Not installed" : "Removed (auto-install off)",
            } + (s.ConfigError is null ? string.Empty : $" · error: {s.ConfigError}") + Environment.NewLine + Path.GetFileName(s.ConfigPath);
        ListenerText.Text = s.ListenerError ?? (s.ListenerEndpoint is null ? "—" : $"Listening on {s.ListenerEndpoint} (local only) · {s.PayloadCount} messages");
        DisplayModeText.Text = s.DisplayMode.Mode switch
        {
            DotaDisplayMode.Borderless => "Borderless window ✓",
            DotaDisplayMode.Windowed => "Windowed ✓",
            DotaDisplayMode.ExclusiveFullscreen => "Exclusive fullscreen: overlays will not be visible",
            _ => "Unknown",
        } + $"  ({s.DisplayMode.Detail})";

        var o = s.Observations;
        ObservationsText.Text = string.Join(Environment.NewLine, new[]
        {
            "Phases: " + (o.GameStates.Count == 0 ? "none yet" : string.Join(", ", o.GameStates)),
            $"Draft block: {YesNo(o.SawDraftBlock)} · draft content during picks: {YesNo(o.SawDraftContentDuringHeroSelection)}",
            $"Own hero during picks: {YesNo(o.SawOwnHeroDuringHeroSelection)} · Roshan state: {YesNo(o.SawRoshanState)}",
            "Events: " + (o.EventTypes.Count == 0 ? "none yet" : string.Join(", ", o.EventTypes)),
        });

        RecordingText.Text = s.IsRecording ? $"Recording to {Path.GetFileName(s.RecordingFile)}" : "Off";
        RecordButton.Content = s.IsRecording ? "Stop recording" : "Start recording";
        InstallButton.IsEnabled = s.DotaDirectory is not null;
        RemoveButton.IsEnabled = s.DotaDirectory is not null && s.ConfigState != GsiConfigState.Missing;
    }

    private static string DescribeState(GameState? state)
    {
        var map = state?.Map;
        var phase = (map?.GameState ?? GameRulesState.Unknown).ToDisplayName();
        var parts = new List<string> { phase };
        if (map?.ClockTime is { } clock && map.GameState is GameRulesState.PreGame or GameRulesState.GameInProgress or GameRulesState.PostGame)
        {
            parts.Add(FormatClock(clock) + (map.IsPaused == true ? " (paused)" : string.Empty));
        }

        if (map?.IsDaytime is { } day && map.GameState is GameRulesState.PreGame or GameRulesState.GameInProgress)
        {
            parts.Add(day ? "day" : "night");
        }

        if (state?.Player?.Team is { } team and not Team.Unknown)
        {
            parts.Add(team.ToString());
        }

        return string.Join(" · ", parts);
    }

    private static string FormatClock(int seconds)
    {
        var sign = seconds < 0 ? "-" : string.Empty;
        var abs = Math.Abs(seconds);
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{abs / 60}:{abs % 60:00}");
    }

    private static string FormatAge(TimeSpan? age) =>
        age is not { } value ? "?" : value.TotalSeconds < 120 ? $"{(int)value.TotalSeconds} s" : $"{(int)value.TotalMinutes} min";

    private static string YesNo(bool value) => value ? "yes" : "not yet";

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        var outcome = _gsi.InstallConfig();
        _settings.Gsi.AutoInstallConfig = true;
        _saveSettings();
        if (outcome is GsiInstallOutcome.Created or GsiInstallOutcome.Updated)
        {
            MessageBox.Show(this, "Config installed. If Dota 2 is running, restart it once so it picks up the change.", "Watchtower", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        RefreshGsi();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "Remove Watchtower's game-data config from Dota 2?\n\nWatchtower will receive no game data until you install it again. Auto-install will be turned off.",
            "Watchtower",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
        {
            return;
        }

        _gsi.RemoveConfig();
        _settings.Gsi.AutoInstallConfig = false;
        _saveSettings();
        RefreshGsi();
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_gsi.GetSnapshot().IsRecording)
        {
            _gsi.StopRecording();
        }
        else
        {
            _gsi.StartRecording();
        }

        RefreshGsi();
    }

    private void OverlayOption_Click(object sender, RoutedEventArgs e)
    {
        _settings.Overlay.OnlyWhenDotaFocused = OnlyWhenFocusedBox.IsChecked == true;
        _settings.Overlay.HideFromScreenCapture = HideFromCaptureBox.IsChecked == true;
        _saveSettings();
        _applyOverlaySettings();
    }

    private void OpenRecordings_Click(object sender, RoutedEventArgs e) => _openFolder(_gsi.GetSnapshot().RecordingsDirectory);

    private void OpenConfig_Click(object sender, RoutedEventArgs e) => _openFolder(_paths.ConfigDirectory);

    private void OpenCache_Click(object sender, RoutedEventArgs e) => _openFolder(_paths.CacheDirectory);

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => _openFolder(_paths.LogDirectory);

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

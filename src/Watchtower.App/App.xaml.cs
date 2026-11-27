using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Extensions.Logging;
using Watchtower.App.Draft;
using Watchtower.App.Hotkeys;
using Watchtower.Audio;
using Watchtower.App.Overlays;
using Watchtower.Core.Hotkeys;
using Watchtower.App.Settings;
using Watchtower.App.Tray;
using Watchtower.Core;
using Watchtower.Core.Configuration;
using Watchtower.Core.FairPlay;
using Watchtower.Core.Logging;
using Watchtower.Draft.Data.Sync;
using Watchtower.Draft.Vision;
using Watchtower.Draft.Vision.Matching;
using Watchtower.Gsi;
using Watchtower.Gsi.Modes;
using Watchtower.Gsi.State;
using Watchtower.Gsi.Steam;
using Watchtower.Interop;
using Watchtower.Timers.Config;

namespace Watchtower.App;

/// <summary>
/// Composition root: single-instance tray app, settings, logging and the GSI service.
/// No overlay windows exist yet, so nothing can take focus or touch the game.
/// </summary>
public partial class App : Application
{
    private readonly HashSet<string> _shownNotices = new(StringComparer.Ordinal);
    private SingleInstance? _instance;
    private FileLoggerProvider? _logProvider;
    private ILoggerFactory? _loggerFactory;
    private ILogger _log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
    private AppPaths? _paths;
    private SettingsStore? _settingsStore;
    private GsiService? _gsi;
    private OverlayManager? _overlays;
    private TimerConfigStore? _timers;
    private HudController? _hudController;
    private HotkeyManager? _hotkeys;
    private AudioManager? _audio;
    private AlertController? _alerts;
    private MetaDataController? _meta;
    private SlotLayoutStore? _slotLayouts;
    private DraftCaptureService? _draftCapture;
    private DraftRecognizer? _recognizer;
    private DraftAssistant? _draftAssistant;
    private DraftPipeline? _draftPipeline;
    private Watchtower.Draft.Data.HeroCatalog? _heroNames;
    private CalibrationWindow? _calibrationWindow;
    private bool _purgeDataOnExit;
    private int? _lastProviderVersion;
    private readonly Queue<(string Title, string Message, bool IsError)> _idleNotices = new();
    private string? _lastTimerError;
    private TrayIcon? _tray;
    private SettingsWindow? _settingsWindow;

    internal AppSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Overlays are small and redraw at most once a second: render them on the CPU. This leaves the GPU
        // entirely to Dota and avoids a Direct3D device (measured: 46 instead of 73 MB at idle, 62 instead of 113 MB at the start-up peak). Issue 13.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        if (e.Args.Any(a => string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(UninstallFromCommandLine(e.Args));
            return;
        }

        _instance = SingleInstance.TryAcquire();
        if (_instance is null)
        {
            // Another Watchtower is running: ask it to show its settings window, then leave quietly.
            SingleInstance.SignalExisting();
            Shutdown(0);
            return;
        }

        var paths = AppPaths.Resolve();
        paths.EnsureCreated();
        _paths = paths;

        _logProvider = new FileLoggerProvider(paths.LogDirectory);
        _loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(_logProvider));
        _log = _loggerFactory.CreateLogger("Watchtower.App");
        HookUnhandledExceptions();

        _settingsStore = new SettingsStore(paths.SettingsFile, _loggerFactory.CreateLogger<SettingsStore>());
        Settings = _settingsStore.Load();
        if (Enum.TryParse<LogLevel>(Settings.Diagnostics.LogLevel, ignoreCase: true, out var level))
        {
            _logProvider.MinimumLevel = level;
        }

        if (Settings.Gsi.AuthToken is null)
        {
            Settings.Gsi.AuthToken = GsiSettings.CreateAuthToken();
            _settingsStore.Save(Settings);
            _log.LogInformation("Generated a new GSI auth token");
        }

        _log.LogInformation(
            "{App} {Version} started (.NET {Runtime}, {Os}, {Mode} mode, config {Config})",
            AppInfo.Name,
            AppInfo.Version,
            Environment.Version,
            RuntimeInformation.OSDescription,
            paths.IsPortable ? "portable" : "installed",
            PathRedactor.Redact(paths.ConfigDirectory));

        Stage("core");
        _tray = new TrayIcon(new TrayActions(
            OpenSettings: ShowSettings,
            SetOverlaysUnlocked: unlocked => _overlays?.SetUnlocked(unlocked),
            ResetOverlayPositions: () => _overlays?.ResetPositions(),
            SetTurbo: turbo =>
            {
                if (_hudController is not null)
                {
                    _hudController.Turbo = turbo;
                }
            },
            UndoLastKill: () => _hudController?.HandleHotkey(HotkeyAction.Undo),
            SetMuted: SetMuted,
            UpdateMetaData: StartMetaUpdateFromTray,
            CalibrateDraftSlots: ShowCalibration,
            OpenDataFolder: () => OpenFolder(paths.ConfigDirectory),
            ShowFairPlay: ShowFairPlay,
            Uninstall: Uninstall,
            Quit: Quit));

        Stage("tray");
        _timers = new TimerConfigStore(paths.ConfigDirectory, _loggerFactory.CreateLogger<TimerConfigStore>());
        _timers.Changed += (_, snapshot) => Dispatcher.BeginInvoke(() => OnTimerConfigChanged(snapshot));
        var initialTimers = _timers.Start();

        Stage("timers");
        StartGsi(paths);
        Stage("gsi");
        StartMetaData(paths);
        Stage("meta");
        _overlays = new OverlayManager(_gsi!, Settings, SaveSettings, _loggerFactory.CreateLogger("Watchtower.Overlays"));
        Stage("overlays");
        StartDraftCapture(paths);
        Stage("draft");
        _hudController = new HudController(_gsi!, _timers, _overlays.Hud, _loggerFactory.CreateLogger("Watchtower.Hud"));
        _hudController.TurboChanged += (_, turbo) => _tray?.SetTurboChecked(turbo);
        _hudController.Muted = Settings.Audio.Muted;
        _tray.SetMutedChecked(Settings.Audio.Muted);
        OnTimerConfigChanged(initialTimers);

        Stage("hud");
        _audio = new AudioManager(_loggerFactory.CreateLogger("Watchtower.Audio"));
        _audio.DeviceNotice += (_, message) => Dispatcher.BeginInvoke(() => _tray?.ShowNotice("Audio device", message, isError: false));
        _audio.Configure(AudioPreferences());
        _alerts = new AlertController(_hudController, _timers, _audio, _loggerFactory.CreateLogger("Watchtower.Alerts"));

        Stage("audio");
        _hotkeys = new HotkeyManager(_loggerFactory.CreateLogger("Watchtower.Hotkeys"));
        _hotkeys.Pressed += (_, action) => OnHotkey(action);
        var hotkeyProblems = _hotkeys.ApplyAll(Settings.Hotkeys);
        if (hotkeyProblems.Count > 0)
        {
            _tray.ShowNotice("Some hotkeys are not active", string.Join("\n", hotkeyProblems) + "\nChange them in Settings.", isError: false);
        }

        Stage("hotkeys");
        _instance.ListenForActivation(() => Dispatcher.BeginInvoke(ShowSettings));
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => Stage("first idle"));
        foreach (var seconds in new[] { 1, 3, 6, 15 })
        {
            _ = Task.Delay(TimeSpan.FromSeconds(seconds)).ContinueWith(_ => Stage($"idle after {seconds} s"), TaskScheduler.Default);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _log.LogInformation("Shutting down");
        _hotkeys?.Dispose();
        _alerts?.Dispose();
        _draftPipeline?.Dispose();
        _draftCapture?.Dispose();
        _meta?.Dispose();
        _audio?.Dispose();
        _hudController?.Dispose();
        _overlays?.Dispose();
        _timers?.Dispose();
        _gsi?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _tray?.Dispose();
        _instance?.Dispose();
        _loggerFactory?.Dispose();
        _logProvider?.Dispose();
        if (_purgeDataOnExit && _paths is not null)
        {
            DataCleaner.Delete(_paths); // after the logger has closed its file
            DataCleaner.DeleteRuntimeCopies(ExeName); // older versions' copies; this run's copy is in use
        }

        base.OnExit(e);
    }

    /// <summary>Logs memory after a startup stage (diagnostics for the footprint targets in docs/PLAN.md).</summary>
    private void Stage(string name)
    {
        using var self = Process.GetCurrentProcess();
        _log.LogDebug(
            "Memory after {Stage}: private {Private:0.0} MB, managed heap {Managed:0.0} MB, GC committed {Committed:0.0} MB, threads {Threads}",
            name,
            self.PrivateMemorySize64 / 1048576.0,
            GC.GetTotalMemory(false) / 1048576.0,
            GC.GetGCMemoryInfo().TotalCommittedBytes / 1048576.0,
            self.Threads.Count);
    }

    private void StartGsi(AppPaths paths)
    {
        var options = new GsiServiceOptions(
            Settings.Gsi.Port,
            Settings.Gsi.AuthToken!,
            Settings.Gsi.DotaPathOverride,
            Path.Combine(paths.CacheDirectory, "gsi-recordings"))
        {
            AutoInstallConfig = Settings.Gsi.AutoInstallConfig,
        };

        var loggerFactory = _loggerFactory!;
        _gsi = new GsiService(
            options,
            new SteamLocator(new RegistrySteamRootProvider(), loggerFactory.CreateLogger<SteamLocator>()),
            GameWindow.IsDotaWindowOpen,
            loggerFactory);
        _gsi.StatusChanged += (_, _) => Dispatcher.BeginInvoke(OnGsiStatusChanged);
        _gsi.Start();
    }

    /// <summary>
    /// Draft capture (Issue 10): scans the top bar only while GSI reports hero selection (capture lease) and
    /// Dota is the active window. Frames go to the portrait matcher in Issue 11.
    /// </summary>
    private void StartDraftCapture(AppPaths paths)
    {
        var loggers = _loggerFactory!;
        _slotLayouts = new SlotLayoutStore(paths.ConfigDirectory, loggers.CreateLogger<SlotLayoutStore>());
        _draftCapture = new DraftCaptureService(
            _gsi!.Modes,
            new DesktopCapture(),
            new DotaWindowProbe(),
            _slotLayouts,
            loggers.CreateLogger<DraftCaptureService>());
        _draftCapture.StatusChanged += (_, _) => Dispatcher.BeginInvoke(ShowCaptureStatus);

        // Issue 11: recognise the portraits in each scan. The player's own hero comes from GSI.
        var gsi = _gsi;
        _recognizer = new DraftRecognizer(
            () => gsi.Store.Current?.Player?.Team switch
            {
                Watchtower.Gsi.State.Team.Radiant => DraftSide.Radiant,
                Watchtower.Gsi.State.Team.Dire => DraftSide.Dire,
                _ => null,
            },
            () => gsi.Store.Current?.Hero?.Id);
        // Issue 12: turn the recognised picks into per-position suggestions on the draft panel.
        _draftAssistant = new DraftAssistant(_meta!, Settings, loggers.CreateLogger<DraftAssistant>());
        _draftAssistant.Updated += (_, view) => Dispatcher.BeginInvoke(() => _overlays?.Draft.ShowView(view, Settings.Draft.PinnedPositions));
        _draftPipeline = new DraftPipeline(_draftCapture, _recognizer, _draftAssistant);
        _overlays!.Draft.CompactToggled += (_, _) => ChangeDraftView(() => Settings.Draft.CompactView = !Settings.Draft.CompactView);
        _overlays.Draft.PinToggled += (_, position) => ChangeDraftView(() =>
        {
            if (!Settings.Draft.PinnedPositions.Remove(position))
            {
                Settings.Draft.PinnedPositions.Add(position);
                Settings.Draft.PinnedPositions.Sort();
            }
        });
        LoadPortraits();
        ShowCaptureStatus();
    }

    /// <summary>Prepares the portrait templates from the downloaded hero icons (in the background).</summary>
    private void LoadPortraits()
    {
        if (_meta is null || _recognizer is null)
        {
            return;
        }

        var store = _meta.Store;
        var recognizer = _recognizer;
        _ = Task.Run(() =>
        {
            var heroes = store.LoadHeroes();
            if (heroes is null)
            {
                _log.LogInformation("Draft recognition: no hero list yet (update the meta data)");
                return;
            }

            var watch = Stopwatch.StartNew();
            var matcher = PortraitMatcher.FromIconDirectory(store.IconDirectory, heroes.Heroes.Select(h => (h.Id, h.ShortName)));
            _heroNames = heroes;
            recognizer.Matcher = matcher.TemplateCount > 0 ? matcher : null;
            _log.LogInformation("Draft recognition: {Count} hero portraits ready in {Ms} ms", matcher.TemplateCount, watch.ElapsedMilliseconds);
        });
    }

    /// <summary>Compact view or pins changed (panel buttons or Settings): save and redraw.</summary>
    private void ChangeDraftView(Action change)
    {
        change();
        SaveSettings();
        ApplyDraftSettings();
    }

    private void ApplyDraftSettings()
    {
        if (_draftAssistant is null)
        {
            return;
        }

        _ = Task.Run(_draftAssistant.Refresh);
    }

    private void ShowCaptureStatus()
    {
        if (_draftCapture is null || _overlays is null)
        {
            return;
        }

        var status = _draftCapture.Status;
        if (status.State == CaptureState.Idle)
        {
            _draftAssistant?.Clear();
            _overlays.Draft.SetInteractive(false);
        }

        _overlays.Draft.ShowCapture(status.State switch
        {
            CaptureState.Capturing => $"Reading the top bar · {status.Frames} scans · {status.LastCaptureTime?.TotalMilliseconds ?? 0:0} ms",
            CaptureState.Paused => status.Detail,
            _ => "Waiting for hero selection.",
        });
    }

    private void ShowCalibration()
    {
        if (_slotLayouts is null || _draftCapture is null)
        {
            return;
        }

        if (_calibrationWindow is null)
        {
            _calibrationWindow = new CalibrationWindow(_slotLayouts, _draftCapture, _draftAssistant, Settings);
            _calibrationWindow.Closed += (_, _) => _calibrationWindow = null;
            _calibrationWindow.Show();
        }

        if (_calibrationWindow.WindowState == WindowState.Minimized)
        {
            _calibrationWindow.WindowState = WindowState.Normal;
        }

        _calibrationWindow.Activate();
    }

    /// <summary>Meta data (Issue 8): cache, background updates outside matches, and the patch-change hint.</summary>
    private void StartMetaData(AppPaths paths)
    {
        var gsi = _gsi!;
        _meta = new MetaDataController(
            Path.Combine(paths.CacheDirectory, "meta"),
            Settings,
            new StratzTokenStore(Settings, SaveSettings),
            () => gsi.Modes.Mode == OverlayMode.Hidden,
            _loggerFactory!);
        _meta.Finished += (_, result) => Dispatcher.BeginInvoke(() => OnMetaUpdateFinished(result));

        // A new Dota client version may come with a new patch: suggest refreshing the statistics.
        _lastProviderVersion = Settings.Data.LastGsiProviderVersion;
        gsi.Store.StateUpdated += (_, e) =>
        {
            if (e.Current.Provider?.Version is { } version && version != _lastProviderVersion)
            {
                _lastProviderVersion = version;
                Dispatcher.BeginInvoke(() => OnProviderVersion(version));
            }
        };
        gsi.Modes.ModeChanged += (_, mode) =>
        {
            if (mode == OverlayMode.Hidden)
            {
                Dispatcher.BeginInvoke(FlushIdleNotices);
            }
        };

        var info = _meta.Store.GetInfo(_meta.SelectedBracket);
        _log.LogInformation(
            "Meta data: {State}",
            info is null ? "none downloaded yet" : $"{info.Header.Source}, patch {info.Header.Patch}, {info.Header.Bracket}, fetched {info.Header.FetchedAt:yyyy-MM-dd}");
    }

    private void OnProviderVersion(int version)
    {
        var previous = Settings.Data.LastGsiProviderVersion;
        Settings.Data.LastGsiProviderVersion = version;
        SaveSettings();
        if (previous is { } old && old != version)
        {
            _log.LogInformation("Dota client version changed from {Old} to {New}", old, version);
            ShowWhenIdle("Dota 2 was updated", "Hero statistics may be out of date. Choose “Update patch & meta data” in the tray menu when you are not in a match.", isError: false);
        }
    }

    private void StartMetaUpdateFromTray()
    {
        if (_meta is null || _tray is null)
        {
            return;
        }

        if (_meta.IsSyncing)
        {
            _tray.ShowInfo("Draft data", "An update is already running. Progress: Settings > Draft data.");
        }
        else if (!_meta.CanUseNetwork())
        {
            _tray.ShowInfo("Draft data", "Updates run outside matches. Try again after this match.");
        }
        else
        {
            _meta.StartSync();
            _tray.ShowInfo("Draft data", _meta.HasToken ? "Updating from STRATZ (about a minute)." : "Updating from OpenDota (3 to 11 minutes).");
        }
    }

    private void OnMetaUpdateFinished(MetaSyncResult result)
    {
        if (result.Succeeded)
        {
            LoadPortraits(); // new heroes or portraits
            _draftAssistant?.Invalidate();
        }

        if (result.Outcome != MetaSyncOutcome.Cancelled)
        {
            ShowWhenIdle("Draft data", result.Describe(), isError: result.Outcome == MetaSyncOutcome.Failed);
        }
    }

    /// <summary>Shows a non-urgent notice now, or after the match when one is running.</summary>
    private void ShowWhenIdle(string title, string message, bool isError)
    {
        _idleNotices.Enqueue((title, message, isError));
        if (_gsi?.Modes.Mode == OverlayMode.Hidden)
        {
            FlushIdleNotices();
        }
    }

    private void FlushIdleNotices()
    {
        while (_tray is not null && _idleNotices.TryDequeue(out var notice))
        {
            if (notice.IsError)
            {
                _tray.ShowNotice(notice.Title, notice.Message, isError: true);
            }
            else
            {
                _tray.ShowInfo(notice.Title, notice.Message);
            }
        }
    }

    private void OnGsiStatusChanged()
    {
        if (_gsi is null || _tray is null)
        {
            return;
        }

        var snapshot = _gsi.GetSnapshot();
        _tray.SetStatus(snapshot.Connection switch
        {
            GsiConnectionStatus.Connected => $"connected · {(snapshot.State?.Map?.GameState ?? GameRulesState.Unknown).ToDisplayName()}",
            GsiConnectionStatus.Lost => "Dota 2 stopped sending data",
            _ => snapshot.Notices.Any(n => n.Severity == NoticeSeverity.Error) ? "needs attention" : "waiting for Dota 2",
        });

        // Show each actionable notice once per session. These only occur while no game data flows
        // (menus/desktop), except the display-mode hint, which is shown at startup.
        foreach (var notice in snapshot.Notices.Where(n => n.Severity >= NoticeSeverity.Warning))
        {
            if (_shownNotices.Add(notice.Id))
            {
                _log.LogInformation("Notice shown: {Id}", notice.Id);
                _tray.ShowNotice(notice.Title, notice.Message, notice.Severity == NoticeSeverity.Error);
            }
        }
    }

    private void OnHotkey(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.RoshanKilled:
            case HotkeyAction.TormentorKilled:
            case HotkeyAction.Undo:
                _hudController?.HandleHotkey(action);
                break;
            case HotkeyAction.Mute:
                SetMuted(!Settings.Audio.Muted);
                break;
            case HotkeyAction.DraftRescan:
                _draftCapture?.RequestRescan();
                break;
            case HotkeyAction.InteractiveMode:
                if (_overlays is not null && _gsi?.Modes.Mode == Watchtower.Gsi.Modes.OverlayMode.Draft)
                {
                    // Clickable, never focused (WS_EX_NOACTIVATE stays); ends with hero selection.
                    _overlays.Draft.SetInteractive(!_overlays.Draft.IsInteractive);
                }

                break;
            default:
                _log.LogInformation("Hotkey {Action} pressed; nothing to do", action);
                break;
        }
    }

    internal AudioPreferences AudioPreferences() => new(
        Settings.Audio.OutputDeviceId,
        Settings.Audio.OutputDeviceName,
        Settings.Audio.MasterVolume,
        Settings.Audio.Muted,
        Settings.Audio.Chimes,
        Settings.Audio.VoiceCues);

    private void ApplyAudioSettings()
    {
        SaveSettings();
        _audio?.Configure(AudioPreferences());
        _tray?.SetMutedChecked(Settings.Audio.Muted);
        if (_hudController is not null)
        {
            _hudController.Muted = Settings.Audio.Muted;
        }
    }

    /// <summary>Re-applies every live setting after an import or reset.</summary>
    private void ApplyAllSettings()
    {
        var problems = _hotkeys?.RebindAll(Settings.Hotkeys) ?? [];
        if (problems.Count > 0)
        {
            _tray?.ShowNotice("Some hotkeys are not active", string.Join("\n", problems), isError: false);
        }

        ApplyAudioSettings();
        _overlays?.ApplySettings();
        _log.LogInformation("All settings re-applied");
    }

    private void SetMuted(bool muted)
    {
        Settings.Audio.Muted = muted;
        SaveSettings();
        _audio?.Configure(AudioPreferences());
        _tray?.SetMutedChecked(muted);
        if (_hudController is not null)
        {
            _hudController.Muted = muted;
            _hudController.ShowFeedback(muted ? "Sound alerts muted." : "Sound alerts on.");
        }
    }

    /// <summary>Tells the user (once per distinct problem) when timers.jsonc cannot be used.</summary>
    private void OnTimerConfigChanged(TimerConfigSnapshot snapshot)
    {
        if (snapshot.Errors.Count == 0)
        {
            _lastTimerError = null;
            return;
        }

        var first = snapshot.Errors[0];
        if (first == _lastTimerError)
        {
            return;
        }

        _lastTimerError = first;
        var fallback = snapshot.Source == TimerConfigSource.LastValid ? "the last valid version" : "the built-in defaults";
        _tray?.ShowNotice("timers.jsonc has a problem", $"{first}\nUsing {fallback} until it is fixed.", isError: false);
    }

    private void OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // No program is associated with .jsonc: fall back to Notepad.
            Process.Start(new ProcessStartInfo { FileName = "notepad.exe", ArgumentList = { path }, UseShellExecute = false })?.Dispose();
        }
    }

    private void ShowSettings()
    {
        if (_paths is null || _gsi is null || _timers is null || _hotkeys is null || _audio is null || _meta is null || _draftCapture is null || _slotLayouts is null)
        {
            return;
        }

        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(
                _paths,
                Settings,
                _gsi,
                _timers,
                _hotkeys,
                _audio,
                _meta,
                _draftCapture,
                _recognizer!,
                _slotLayouts,
                ShowCalibration,
                ApplyDraftSettings,
                OpenFolder,
                OpenFile,
                SaveSettings,
                () => _overlays?.ApplySettings(),
                ApplyAudioSettings,
                () => _overlays?.ResetPositions(),
                ApplyAllSettings);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        if (_settingsWindow.WindowState == WindowState.Minimized)
        {
            _settingsWindow.WindowState = WindowState.Normal;
        }

        // Activate() only affects our own window, which the user explicitly asked to open.
        _settingsWindow.Activate();
    }

    private void SaveSettings()
    {
        try
        {
            _settingsStore?.Save(Settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogError(ex, "Could not save settings");
        }
    }

    private static void ShowFairPlay() =>
        MessageBox.Show(FairPlayRules.AsNumberedText(), $"{AppInfo.Name}: fair-play rules", MessageBoxButton.OK, MessageBoxImage.Information);

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Could not open {Folder}", PathRedactor.Redact(path));
        }
    }

    /// <summary>
    /// Tray → Uninstall: removes the Game State Integration file from Dota 2 (the only file Watchtower
    /// writes outside its own folders), optionally deletes Watchtower's data, and quits.
    /// </summary>
    private void Uninstall()
    {
        var confirm = MessageBox.Show(
            "Remove Watchtower from this PC?\n\nThis deletes gamestate_integration_watchtower.cfg from Dota 2 (the only file Watchtower ever puts there) and quits Watchtower. Afterwards, delete Watchtower.exe yourself.",
            $"{AppInfo.Name}: uninstall",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK)
        {
            return;
        }

        var purge = MessageBox.Show(
            "Also delete your Watchtower settings, timers, calibration, downloaded hero data and logs?\n\n" + string.Join("\n", DataCleaner.DataRoots(_paths!)),
            $"{AppInfo.Name}: uninstall",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question) == MessageBoxResult.Yes;

        var removed = _gsi?.RemoveConfig() ?? false;
        _log.LogInformation("Uninstall: GSI config removed {Removed}, delete data {Purge}", removed, purge);
        _purgeDataOnExit = purge;
        MessageBox.Show(
            (removed ? "The Game State Integration file was removed from Dota 2." : "There was no Game State Integration file to remove (or Dota 2 was not found).")
                + (purge ? "\nWatchtower's data is deleted as it quits." : "\nYour settings are kept.")
                + "\n\nYou can now delete Watchtower.exe.",
            $"{AppInfo.Name}: uninstalled",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        Shutdown(0);
    }

    /// <summary>
    /// <c>Watchtower.exe --uninstall [--purge] [--quiet]</c>: removes the GSI file from Dota 2 (and with
    /// --purge Watchtower's data) without starting the app. Exit code 0 = done, 2 = Watchtower is running.
    /// </summary>
    private static int UninstallFromCommandLine(string[] args)
    {
        bool Has(string flag) => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
        var quiet = Has("--quiet");
        using (var running = SingleInstance.TryAcquire())
        {
            if (running is null)
            {
                if (!quiet)
                {
                    MessageBox.Show("Watchtower is running. Quit it from the tray first (or use Uninstall… there).", $"{AppInfo.Name}: uninstall", MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                return 2;
            }
        }

        var paths = AppPaths.Resolve();
        var settings = File.Exists(paths.SettingsFile) ? new SettingsStore(paths.SettingsFile).Load() : new AppSettings();
        var installation = new SteamLocator(new RegistrySteamRootProvider()).FindDota(settings.Gsi.DotaPathOverride);
        var removed = false;
        try
        {
            removed = installation is not null && new Watchtower.Gsi.Config.GsiConfigInstaller(installation).Remove();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!quiet)
            {
                MessageBox.Show("The Game State Integration file could not be removed: " + ex.Message, $"{AppInfo.Name}: uninstall", MessageBoxButton.OK, MessageBoxImage.Error);
            }

            return 1;
        }

        var problems = Has("--purge") ? [.. DataCleaner.Delete(paths), .. DataCleaner.DeleteRuntimeCopies(ExeName)] : new List<string>();
        if (!quiet)
        {
            MessageBox.Show(
                (removed ? "Removed the Game State Integration file from Dota 2." : "No Game State Integration file was found.")
                    + (Has("--purge") ? problems.Count == 0 ? "\nDeleted Watchtower's data." : "\nSome data could not be deleted:\n" + string.Join("\n", problems) : string.Empty),
                $"{AppInfo.Name}: uninstall",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        return problems.Count == 0 ? 0 : 1;
    }

    // The name the .NET host uses for its %TEMP%\.net\<name> folder: the exe's file name, which a user may change.
    private static string ExeName => Path.GetFileNameWithoutExtension(Environment.ProcessPath) ?? AppInfo.Name;

    private void Quit()
    {
        _log.LogInformation("Quit requested from tray");
        Shutdown(0);
    }

    private void HookUnhandledExceptions()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            _log.LogCritical(args.Exception, "Unhandled UI exception");
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            _log.LogCritical(args.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", args.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _log.LogError(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
    }
}

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Watchtower.Timers;

namespace Watchtower.Audio;

public sealed record AudioDeviceInfo(string? Id, string Name);

/// <summary>User-facing audio options (from settings.json).</summary>
public sealed record AudioPreferences(string? DeviceId, string? DeviceName, double MasterVolume, bool Muted, bool Chimes, bool Voice);

/// <summary>
/// Plays sound alerts on one background thread. Alerts that arrive within <see cref="MergeWindow"/> become a
/// single cue (one chime, one sentence), cues never overlap, and anything older than <see cref="MaxAge"/> by
/// the time it could play is dropped. Output goes to the chosen device; while it is unplugged, the Windows
/// default device is used and the user is told, and it switches back automatically when the device returns.
/// </summary>
public sealed class AudioManager : IDisposable, IAlertSink
{
    public static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(6);

    private static readonly float[] Gap = AudioFormat.Silence(0.12);

    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Thread _worker;
    private readonly AutoResetEvent _signal = new(false);
    private readonly Lock _gate = new();
    private readonly AlertBatcher _pending = new(MergeWindow, MaxAge);
    private readonly Queue<CuePlan> _direct = new();
    private readonly Queue<string> _prewarm = new();
    private readonly SpeechRenderer _speech = new();
    private readonly Dictionary<string, float[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private AudioPreferences _preferences = new(null, null, 0.8, false, true, true);
    private volatile bool _stopping;
    private volatile bool _devicesChanged;
    private bool _onFallback;
    private bool _voiceLogged;

    public AudioManager(ILogger? logger = null, TimeProvider? time = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _time = time ?? TimeProvider.System;
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Watchtower audio" };
        _worker.SetApartmentState(ApartmentState.MTA);
        _worker.Start();
    }

    /// <summary>A user-facing message about the output device (e.g. it was unplugged). Raised on the audio thread.</summary>
    public event EventHandler<string>? DeviceNotice;

    /// <summary>Raised after each cue is played (diagnostics, tests).</summary>
    public event EventHandler<CuePlan>? Played;

    public bool VoiceAvailable => _speech.IsAvailable;

    public string? VoiceName => _speech.VoiceName;

    /// <summary>Active playback devices, with "System default" first.</summary>
    public static IReadOnlyList<AudioDeviceInfo> ListOutputs()
    {
        var list = new List<AudioDeviceInfo> { new(null, "System default (follows Windows)") };
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                list.Add(new AudioDeviceInfo(device.ID, device.FriendlyName));
                device.Dispose();
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // No audio subsystem: only "System default" is offered.
        }

        return list;
    }

    public void Configure(AudioPreferences preferences)
    {
        lock (_gate)
        {
            _preferences = preferences with { MasterVolume = Math.Clamp(preferences.MasterVolume, 0, 1) };
        }

        _devicesChanged = true;
        _signal.Set();
    }

    public void Enqueue(IReadOnlyList<AlertEvent> alerts)
    {
        if (alerts.Count == 0)
        {
            return;
        }

        var now = _time.GetUtcNow();
        lock (_gate)
        {
            _pending.Add(alerts, now);
        }

        _signal.Set();
    }

    /// <summary>Plays a test cue now (even when muted: the user asked for it).</summary>
    public void PlayTest()
    {
        lock (_gate)
        {
            _direct.Enqueue(new CuePlan(
                [new CueSegment(CueSegmentKind.Chime, "test", 1.0), new CueSegment(CueSegmentKind.Speech, "Watchtower sound test. Power in 30 seconds.", 1.0)],
                []));
        }

        _signal.Set();
    }

    /// <summary>Plays one timer's cue now, exactly as a real alert would sound (even when muted).</summary>
    public void Preview(AlertEvent alert)
    {
        AudioPreferences preferences;
        lock (_gate)
        {
            preferences = _preferences;
        }

        var plan = CueComposer.Compose([alert], preferences.Chimes, preferences.Voice && _speech.IsAvailable);
        lock (_gate)
        {
            _direct.Enqueue(plan);
        }

        _signal.Set();
    }

    /// <summary>Renders phrases in the background so the first real alert has no delay.</summary>
    public void Prewarm(IEnumerable<string> phrases)
    {
        lock (_gate)
        {
            foreach (var phrase in phrases)
            {
                _prewarm.Enqueue(phrase);
            }
        }

        _signal.Set();
    }

    public void Dispose()
    {
        _stopping = true;
        _signal.Set();
        _worker.Join(TimeSpan.FromSeconds(3));
        _signal.Dispose();
    }

    /// <summary>Device notifications arrive on a Windows audio thread: just flag and wake the worker.</summary>
    private void FlagDevicesChanged()
    {
        _devicesChanged = true;
        _signal.Set();
    }

    // ---- Worker ----------------------------------------------------------------------------------------

    private void WorkerLoop()
    {
        MMDeviceEnumerator? enumerator = null;
        MMDeviceNotificationClient? notifications = null;
        try
        {
            enumerator = new MMDeviceEnumerator();
            notifications = enumerator.CreateNotificationClient(false);
            notifications.DeviceStateChanged += (_, _) => FlagDevicesChanged();
            notifications.DeviceAdded += (_, _) => FlagDevicesChanged();
            notifications.DeviceRemoved += (_, _) => FlagDevicesChanged();
            notifications.DefaultDeviceChanged += (_, _) => FlagDevicesChanged();
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            _logger.LogWarning(ex, "No audio subsystem; sound alerts are disabled");
        }

        while (!_stopping)
        {
            _signal.WaitOne(TimeSpan.FromMilliseconds(250));
            try
            {
                if (_devicesChanged && enumerator is not null)
                {
                    _devicesChanged = false;
                    CheckSelectedDevice(enumerator, announce: true)?.Dispose();
                }

                RunPrewarm();

                CuePlan? plan = null;
                lock (_gate)
                {
                    if (_direct.Count > 0)
                    {
                        plan = _direct.Dequeue();
                    }
                }

                plan ??= TakeMergedBatch();
                if (plan is not null && enumerator is not null)
                {
                    Play(enumerator, plan);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Audio playback failed");
            }
        }

        notifications?.Dispose();
        enumerator?.Dispose();
    }

    private CuePlan? TakeMergedBatch()
    {
        IReadOnlyList<AlertEvent> batch;
        AudioPreferences preferences;
        lock (_gate)
        {
            if (_pending.TryTake(_time.GetUtcNow()) is not { } taken)
            {
                return null; // the 250 ms wait loop comes back when the merge window closes
            }

            batch = taken.Batch;
            preferences = _preferences;
            if (taken.Dropped > 0)
            {
                _logger.LogInformation("Dropped {Count} stale alert(s)", taken.Dropped);
            }
        }

        if (batch.Count == 0)
        {
            return null;
        }

        var plan = CueComposer.Compose(batch, preferences.Chimes, preferences.Voice && _speech.IsAvailable);
        if (preferences.Muted)
        {
            _logger.LogInformation("Muted: skipped {Cue}", plan.Description);
            return null;
        }

        return plan;
    }

    private void RunPrewarm()
    {
        while (true)
        {
            string? phrase;
            lock (_gate)
            {
                if (_prewarm.Count == 0 || _pending.PendingCount > 0 || _direct.Count > 0)
                {
                    return; // real alerts first
                }

                phrase = _prewarm.Dequeue();
            }

            if (!_voiceLogged)
            {
                _voiceLogged = true;
                _logger.LogInformation("Spoken cues: {Voice}", _speech.VoiceName ?? "no Windows voice installed (chimes only)");
            }

            _speech.Render(phrase);
        }
    }

    private void Play(MMDeviceEnumerator enumerator, CuePlan plan)
    {
        float master;
        lock (_gate)
        {
            master = (float)_preferences.MasterVolume;
        }

        var parts = new List<ISampleProvider>();
        foreach (var segment in plan.Segments)
        {
            var samples = segment.Kind switch
            {
                CueSegmentKind.Chime => ChimeSynth.Render(segment.Value),
                CueSegmentKind.Speech => _speech.Render(segment.Value),
                _ => LoadFile(segment.Value),
            };

            if (samples is null || samples.Length == 0)
            {
                continue;
            }

            if (parts.Count > 0)
            {
                parts.Add(new BufferSampleProvider(Gap, 0));
            }

            parts.Add(new BufferSampleProvider(samples, (float)Math.Clamp(segment.Volume, 0, 1) * master));
        }

        if (parts.Count == 0)
        {
            return;
        }

        using var device = CheckSelectedDevice(enumerator, announce: true) ?? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        using var output = new WasapiPlayerBuilder()
            .WithDevice(device)
            .WithSharedMode()
            .WithEventSync()
            .WithLatency(80)
            .Build();
        using var done = new ManualResetEventSlim(false);
        output.PlaybackStopped += (_, _) => done.Set();
        output.Init(new SampleToWaveProvider(new ConcatenatingSampleProvider(parts)));
        output.Play();
        done.Wait(TimeSpan.FromSeconds(SoundFiles.MaxSeconds * Math.Max(1, plan.Segments.Count) + 5));
        _logger.LogInformation("Alert played on {Device}: {Cue}", device.FriendlyName, plan.Description);
        Played?.Invoke(this, plan);
    }

    /// <summary>
    /// The chosen device if it is connected (caller disposes), otherwise null (use the default). Announces
    /// changes between "on the chosen device" and "falling back to the default".
    /// </summary>
    private MMDevice? CheckSelectedDevice(MMDeviceEnumerator enumerator, bool announce)
    {
        string? id;
        string? name;
        lock (_gate)
        {
            id = _preferences.DeviceId;
            name = _preferences.DeviceName;
        }

        if (id is null)
        {
            _onFallback = false;
            return null;
        }

        MMDevice? device = null;
        try
        {
            device = enumerator.GetDevice(id);
            if (device.State != DeviceState.Active)
            {
                device.Dispose();
                device = null;
            }
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            device = null;
        }

        if (device is null && !_onFallback)
        {
            _onFallback = true;
            if (announce)
            {
                Announce($"{name ?? "The chosen audio device"} is not connected. Alerts play on the Windows default device until it is back.");
            }
        }
        else if (device is not null && _onFallback)
        {
            _onFallback = false;
            if (announce)
            {
                Announce($"{device.FriendlyName} is back. Alerts play there again.");
            }
        }

        return device;
    }

    private void Announce(string message)
    {
        _logger.LogInformation("{Message}", message);
        DeviceNotice?.Invoke(this, message);
    }

    private float[]? LoadFile(string path)
    {
        if (_files.TryGetValue(path, out var cached))
        {
            return cached;
        }

        try
        {
            var samples = SoundFiles.Load(path);
            _files[path] = samples;
            return samples;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException or FormatException or System.Runtime.InteropServices.COMException)
        {
            _logger.LogWarning(ex, "Custom sound {File} could not be played", Path.GetFileName(path));
            return null;
        }
    }
}

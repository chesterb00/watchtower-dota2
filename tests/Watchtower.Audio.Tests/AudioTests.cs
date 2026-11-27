using NAudio.Wave;
using Watchtower.Timers;

namespace Watchtower.Audio.Tests;

public sealed class AudioTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("watchtower-audio-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Chimes_are_short_clean_and_distinct_per_timer()
    {
        var roshan = ChimeSynth.Render("roshan");
        var pull = ChimeSynth.Render("pull");

        Assert.InRange(AudioFormat.Duration(roshan), 0.5, 0.6);
        Assert.InRange(roshan.Max(Math.Abs), 0.1f, 1.0f); // audible, never clipping
        Assert.NotEqual(ChimeSynth.PitchFor("roshan"), ChimeSynth.PitchFor("pull"));
        Assert.False(roshan.AsSpan().SequenceEqual(pull));
    }

    [Fact]
    public void Speech_pcm_is_upsampled_to_stereo_44k()
    {
        var pcm = new byte[] { 0x00, 0x40, 0x00, 0xC0 }; // +0.5, -0.5 as 16-bit little endian

        var samples = SpeechRenderer.ToMixFormat(pcm);

        Assert.Equal(new[] { 0.5f, 0.5f, 0f, 0f, -0.5f, -0.5f, -0.5f, -0.5f }, samples);
    }

    [Fact]
    public void Offline_windows_voice_renders_a_cue_without_playing_it()
    {
        var renderer = new SpeechRenderer();
        Assert.SkipUnless(renderer.IsAvailable, "No Windows speech voice installed on this machine.");

        var samples = renderer.Render("Wisdom in 30 seconds.")!;

        Assert.InRange(AudioFormat.Duration(samples), 0.6, 4.0);
        Assert.True(samples.Max(Math.Abs) > 0.05f);
        Assert.Same(samples, renderer.Render("Wisdom in 30 seconds.")); // cached
    }

    [Fact]
    public void Wav_files_are_decoded_resampled_and_made_stereo()
    {
        var path = Path.Combine(_dir, "beep.wav");
        using (var writer = new WaveFileWriter(path, new WaveFormat(22_050, 16, 1)))
        {
            for (var i = 0; i < 22_050 / 5; i++) // 0.2 s
            {
                writer.WriteSample((float)(0.4 * Math.Sin(2 * Math.PI * 440 * i / 22_050.0)));
            }
        }

        var samples = SoundFiles.Load(path);

        Assert.InRange(AudioFormat.Duration(samples), 0.18, 0.22);
        Assert.Equal(samples[1000], samples[1001]); // mono duplicated into both channels
    }

    [Fact]
    public void Unsupported_sound_formats_are_rejected_with_a_clear_message()
    {
        var path = Path.Combine(_dir, "sound.flac");
        File.WriteAllBytes(path, [1, 2, 3]);

        var error = Assert.Throws<NotSupportedException>(() => SoundFiles.Load(path));

        Assert.Contains(".wav, .mp3 and .ogg", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Device_list_starts_with_the_system_default()
    {
        var devices = AudioManager.ListOutputs();

        Assert.Equal(new AudioDeviceInfo(null, "System default (follows Windows)"), devices[0]);
        Assert.All(devices.Skip(1), d => Assert.False(string.IsNullOrWhiteSpace(d.Id)));
    }

    [Fact]
    public async Task An_unavailable_device_falls_back_to_the_default_and_tells_the_user()
    {
        using var audio = new AudioManager();
        var notice = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        audio.DeviceNotice += (_, message) => notice.TrySetResult(message);

        audio.Configure(new AudioPreferences("{0.0.0.00000000}.{not-a-real-device}", "Test Headset", 0.5, Muted: true, Chimes: true, Voice: true));

        var message = await notice.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Contains("Test Headset is not connected", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Muted_alerts_are_skipped()
    {
        using var audio = new AudioManager();
        var played = 0;
        audio.Played += (_, _) => Interlocked.Increment(ref played);
        audio.Configure(new AudioPreferences(null, null, 0.5, Muted: true, Chimes: true, Voice: false));

        audio.Enqueue([new AlertEvent("power", "Power", AlertKind.BeforeSpawn, 30, 360, 3, AudioOptions.Default with { Enabled = true })]);
        await Task.Delay(TimeSpan.FromSeconds(2.2), TestContext.Current.CancellationToken);

        Assert.Equal(0, played);
    }
}

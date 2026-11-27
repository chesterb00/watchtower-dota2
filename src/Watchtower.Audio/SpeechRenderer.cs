using System.Collections.Concurrent;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;

namespace Watchtower.Audio;

/// <summary>
/// Renders spoken cues with the voices built into Windows (System.Speech / SAPI): entirely offline, on this
/// PC, at first use. Results are cached in memory, and common phrases are pre-rendered in the background.
/// </summary>
public sealed class SpeechRenderer
{
    private const int SourceRate = 22_050;

    private readonly ConcurrentDictionary<string, float[]> _cache = new(StringComparer.Ordinal);
    private readonly Lazy<string?> _voice;

    public SpeechRenderer() => _voice = new Lazy<string?>(FindVoice);

    /// <summary>The voice used, or null if Windows has no speech voices installed.</summary>
    public string? VoiceName => _voice.Value;

    public bool IsAvailable => VoiceName is not null;

    public int CachedPhrases => _cache.Count;

    /// <summary>Interleaved 44.1 kHz stereo samples for <paramref name="text"/>, or null if no voice exists.</summary>
    public float[]? Render(string text)
    {
        if (!IsAvailable)
        {
            return null;
        }

        return _cache.GetOrAdd(text, Synthesize);
    }

    private float[] Synthesize(string text)
    {
        using var pcm = new MemoryStream();
        using (var synth = new SpeechSynthesizer())
        {
            if (VoiceName is { } voice)
            {
                synth.SelectVoice(voice);
            }

            synth.Rate = 1;
            synth.Volume = 100;
            synth.SetOutputToAudioStream(pcm, new SpeechAudioFormatInfo(SourceRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            synth.Speak(text);
            synth.SetOutputToNull();
        }

        return ToMixFormat(pcm.ToArray());
    }

    /// <summary>16-bit mono 22.05 kHz PCM → 44.1 kHz stereo float (exact 2x linear upsampling).</summary>
    internal static float[] ToMixFormat(byte[] pcm16Mono)
    {
        var count = pcm16Mono.Length / 2;
        var output = new float[count * 2 * 2];
        for (var i = 0; i < count; i++)
        {
            var current = BitConverter.ToInt16(pcm16Mono, i * 2) / 32768f;
            var next = i + 1 < count ? BitConverter.ToInt16(pcm16Mono, (i + 1) * 2) / 32768f : current;
            var middle = (current + next) / 2;
            var o = i * 4;
            output[o] = current;
            output[o + 1] = current;
            output[o + 2] = middle;
            output[o + 3] = middle;
        }

        return output;
    }

    private static string? FindVoice()
    {
        try
        {
            using var synth = new SpeechSynthesizer();
            var voices = synth.GetInstalledVoices().Where(v => v.Enabled).Select(v => v.VoiceInfo).ToList();

            // Prefer an English voice (cue text is English), else whatever Windows has.
            return (voices.FirstOrDefault(v => v.Culture.TwoLetterISOLanguageName == "en") ?? voices.FirstOrDefault())?.Name;
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}

using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Watchtower.Audio;

/// <summary>Everything is mixed as 44.1 kHz stereo float.</summary>
internal static class AudioFormat
{
    public const int SampleRate = 44_100;
    public const int Channels = 2;

    public static WaveFormat Wave { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);

    public static float[] Silence(double seconds) => new float[(int)(seconds * SampleRate) * Channels];

    public static double Duration(float[] samples) => samples.Length / (double)(SampleRate * Channels);
}

/// <summary>
/// Synthesised two-note chimes (generated in code: no sound files, no licensing). Each timer gets its own
/// pitch so Roshan, Wisdom, Power, ... are recognisable before the voice even starts.
/// </summary>
public static class ChimeSynth
{
    private static readonly Dictionary<string, double> Pitches = new(StringComparer.OrdinalIgnoreCase)
    {
        ["roshan"] = 392.00,    // G4
        ["tormentor"] = 440.00, // A4
        ["wisdom"] = 523.25,    // C5
        ["power"] = 587.33,     // D5
        ["lotus"] = 659.25,     // E5
        ["bounty"] = 698.46,    // F5
        ["water"] = 783.99,     // G5
        ["stack"] = 880.00,     // A5
        ["pull"] = 987.77,      // B5
        ["test"] = 523.25,
    };

    public static double PitchFor(string timerId) => Pitches.GetValueOrDefault(timerId, 523.25);

    /// <summary>~0.55 s rising fifth with soft attack and natural decay; interleaved stereo at 44.1 kHz.</summary>
    public static float[] Render(string timerId)
    {
        var baseFrequency = PitchFor(timerId);
        var length = (int)(0.55 * AudioFormat.SampleRate);
        var mono = new float[length];
        AddNote(mono, baseFrequency, start: 0.0, decay: 0.14, amplitude: 0.30f);
        AddNote(mono, baseFrequency * 1.5, start: 0.11, decay: 0.22, amplitude: 0.26f);

        var stereo = new float[length * 2];
        for (var i = 0; i < length; i++)
        {
            stereo[2 * i] = mono[i];
            stereo[(2 * i) + 1] = mono[i];
        }

        return stereo;
    }

    private static void AddNote(float[] buffer, double frequency, double start, double decay, float amplitude)
    {
        var first = (int)(start * AudioFormat.SampleRate);
        for (var i = first; i < buffer.Length; i++)
        {
            var t = (i - first) / (double)AudioFormat.SampleRate;
            var attack = Math.Min(1.0, t / 0.006);
            var envelope = attack * Math.Exp(-t / decay);
            var phase = 2 * Math.PI * frequency * t;
            var tone = Math.Sin(phase) + (0.35 * Math.Sin(2 * phase)) + (0.12 * Math.Sin(3 * phase));
            buffer[i] += (float)(amplitude * envelope * tone / 1.47);
        }
    }
}

/// <summary>Decodes user sound files into the mixing format.</summary>
public static class SoundFiles
{
    public static readonly IReadOnlyList<string> SupportedExtensions = [".wav", ".mp3", ".ogg"];

    /// <summary>Longest custom sound that is played (a cue, not music).</summary>
    public const double MaxSeconds = 15;

    public static float[] Load(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        using WaveStream reader = extension switch
        {
            ".wav" => new WaveFileReader(path),
            ".mp3" => new MediaFoundationReader(path),
            ".ogg" => new VorbisWaveReader(path),
            _ => throw new NotSupportedException($"{Path.GetFileName(path)}: only .wav, .mp3 and .ogg are supported."),
        };

        return ToMixFormat(reader.ToSampleProvider());
    }

    internal static float[] ToMixFormat(ISampleProvider source)
    {
        if (source.WaveFormat.Channels > 2)
        {
            throw new NotSupportedException("Sounds with more than two channels are not supported.");
        }

        if (source.WaveFormat.SampleRate != AudioFormat.SampleRate)
        {
            source = new WdlResamplingSampleProvider(source, AudioFormat.SampleRate);
        }

        if (source.WaveFormat.Channels == 1)
        {
            source = new MonoToStereoSampleProvider(source);
        }

        var max = (int)(MaxSeconds * AudioFormat.SampleRate) * AudioFormat.Channels;
        var output = new List<float>(AudioFormat.SampleRate * AudioFormat.Channels);
        var buffer = new float[AudioFormat.SampleRate];
        int read;
        while (output.Count < max && (read = source.Read(buffer.AsSpan())) > 0)
        {
            output.AddRange(buffer.AsSpan(0, Math.Min(read, max - output.Count)));
        }

        return [.. output];
    }
}

/// <summary>Plays a prepared float buffer once, with a volume.</summary>
internal sealed class BufferSampleProvider(float[] samples, float volume) : ISampleProvider
{
    private int _position;

    public WaveFormat WaveFormat => AudioFormat.Wave;

    public int Read(Span<float> buffer)
    {
        var available = Math.Min(buffer.Length, samples.Length - _position);
        for (var i = 0; i < available; i++)
        {
            buffer[i] = samples[_position + i] * volume;
        }

        _position += available;
        return available;
    }
}

using NAudio.Wave;

namespace Drumpilot.Audio;

/// <summary>
/// Metronome sounds as mono samples at the engine's rate. The built-in ones are synthesized (sine bursts, a two-partial
/// woodblock, an 808-style cowbell, filtered noise for the hi-hat), so their license is ours (ADR-0006).
/// </summary>
public static class ClickSounds
{
    /// <summary>Longest custom sample kept (a click longer than this would blur the next beat anyway).</summary>
    public const double MaxSeconds = 1.0;

    public static float[] Render(ClickSound sound, int sampleRate) => sound switch
    {
        ClickSound.ClickHigh => Tone(sampleRate, 0.05, 0.010, (1600, 1)),
        ClickSound.Woodblock => Tone(sampleRate, 0.08, 0.015, (900, 1), (2300, 0.5)),
        ClickSound.WoodblockHigh => Tone(sampleRate, 0.08, 0.015, (1300, 1), (3100, 0.5)),
        ClickSound.Cowbell => Tone(sampleRate, 0.25, 0.060, (562, 1), (845, 0.8), (1124, 0.3), (1690, 0.25)),
        ClickSound.HiHat => Noise(sampleRate, 0.12, 0.020),
        _ => Tone(sampleRate, 0.05, 0.010, (1000, 1)),
    };

    /// <summary>A WAV file folded to mono, resampled to <paramref name="sampleRate"/> and cut to <see cref="MaxSeconds"/>.</summary>
    public static float[] Load(string path, int sampleRate)
    {
        using var reader = new WaveFileReader(path);
        var source = reader.ToSampleProvider();
        var channels = source.WaveFormat.Channels;
        var frames = (int)Math.Min(reader.SampleCount, (long)(source.WaveFormat.SampleRate * MaxSeconds));
        var interleaved = new float[frames * channels];
        var read = source.Read(interleaved);
        var mono = new float[read / channels];
        for (var i = 0; i < mono.Length; i++)
        {
            var sum = 0f;
            for (var c = 0; c < channels; c++)
                sum += interleaved[i * channels + c];
            mono[i] = sum / channels;
        }
        return Normalize(Resample(mono, source.WaveFormat.SampleRate, sampleRate));
    }

    /// <summary>Linear interpolation; plenty for short percussive samples.</summary>
    public static float[] Resample(float[] samples, int fromRate, int toRate)
    {
        if (fromRate == toRate || samples.Length == 0)
            return samples;
        var result = new float[(int)((long)samples.Length * toRate / fromRate)];
        var step = (double)fromRate / toRate;
        for (var i = 0; i < result.Length; i++)
        {
            var position = i * step;
            var index = (int)position;
            var next = Math.Min(index + 1, samples.Length - 1);
            result[i] = (float)(samples[index] + (samples[next] - samples[index]) * (position - index));
        }
        return result;
    }

    /// <summary>Drops near-silence at both ends, so a sample (e.g. a spoken word) starts on its beat and ends when it fades out.</summary>
    public static float[] Trim(float[] samples, float threshold = 0.02f)
    {
        var start = Array.FindIndex(samples, s => Math.Abs(s) >= threshold);
        if (start < 0)
            return [];
        var end = Array.FindLastIndex(samples, s => Math.Abs(s) >= threshold / 4);
        return samples[start..(end + 1)];
    }

    private static float[] Tone(int sampleRate, double seconds, double decay, params (double Frequency, double Level)[] partials)
    {
        var samples = new float[(int)(sampleRate * seconds)];
        for (var i = 0; i < samples.Length; i++)
        {
            var t = (double)i / sampleRate;
            var value = partials.Sum(p => p.Level * Math.Sin(2 * Math.PI * p.Frequency * t));
            samples[i] = (float)(value * Math.Exp(-t / decay) * Math.Min(1, i / 24.0)); // 0.5 ms attack, no click artefact
        }
        return Normalize(samples);
    }

    private static float[] Noise(int sampleRate, double seconds, double decay)
    {
        var random = new Random(42); // the same hi-hat every time
        var samples = new float[(int)(sampleRate * seconds)];
        double previous = 0, previousHigh = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var white = random.NextDouble() * 2 - 1;
            var high = white - previous; // first difference twice: a crude high-pass
            previous = white;
            samples[i] = (float)((high - previousHigh) * Math.Exp(-(double)i / sampleRate / decay));
            previousHigh = high;
        }
        return Normalize(samples);
    }

    public static float[] Normalize(float[] samples, float peak = 0.8f)
    {
        var max = samples.Length == 0 ? 0 : samples.Max(Math.Abs);
        if (max > 0)
            for (var i = 0; i < samples.Length; i++)
                samples[i] *= peak / max;
        return samples;
    }
}

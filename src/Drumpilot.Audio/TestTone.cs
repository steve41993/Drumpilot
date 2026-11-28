using NAudio.Wave;

namespace Drumpilot.Audio;

/// <summary>A short A4 sine (440 Hz, −12 dBFS) with soft edges, then silence. Amplitude 0 gives silence only.</summary>
public sealed class TestTone(int sampleRate, int channels, double seconds = 0.8, float amplitude = 0.25f) : ISampleProvider
{
    public const double Frequency = 440;
    private readonly long _length = (long)(sampleRate * seconds);
    private readonly int _fade = sampleRate / 100; // 10 ms, avoids clicks
    private long _frame;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);

    public TimeSpan Duration => TimeSpan.FromSeconds(seconds);

    public int Read(Span<float> buffer)
    {
        var frames = buffer.Length / channels;
        for (var i = 0; i < frames; i++, _frame++)
        {
            var value = 0f;
            if (_frame < _length && amplitude != 0)
            {
                var edge = Math.Min(1.0, Math.Min(_frame, _length - 1 - _frame) / (double)_fade);
                value = (float)(amplitude * edge * Math.Sin(2 * Math.PI * Frequency * _frame / sampleRate));
            }
            buffer.Slice(i * channels, channels).Fill(value);
        }
        // Keeps delivering silence after the tone, so the driver runs until it is stopped.
        return frames * channels;
    }
}

using System.Diagnostics;
using NAudio.Wave;

namespace Drumpilot.Audio;

/// <summary>
/// The audio engine (#19, ADR-0005): the output stream's sample position is the master clock. Every buffer callback
/// records the clock, renders the mixer at the transport's song position and advances the stream. The device (ASIO, see
/// <see cref="AudioOutput.StartEngineAsync"/>) pulls <see cref="Read"/>; tests call it directly with a fake timestamp.
/// </summary>
public sealed class AudioEngine : ISampleProvider
{
    private readonly Func<long> _timestamp;
    private float[] _stereo = new float[2 * 4096];
    private long _streamFrame; // frames written so far; written by the audio thread only

    /// <param name="channels">Device channels: 2 (stereo) or 1 (the mix is folded to mono).</param>
    /// <param name="timestamp">QPC source; <see cref="Stopwatch.GetTimestamp"/> unless a test fakes time.</param>
    public AudioEngine(int sampleRate, int channels = 2, Func<long>? timestamp = null, long? qpcFrequency = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 2);
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        _timestamp = timestamp ?? Stopwatch.GetTimestamp;
        Clock = new AudioClock(sampleRate, qpcFrequency ?? Stopwatch.Frequency);
        Transport = new Transport(sampleRate, () => StreamFrame);
    }

    public WaveFormat WaveFormat { get; }
    public int SampleRate => WaveFormat.SampleRate;

    public AudioClock Clock { get; }
    public Transport Transport { get; }
    public Mixer Mixer { get; } = new();

    /// <summary>The stream frame the next buffer starts at.</summary>
    public long StreamFrame => Interlocked.Read(ref _streamFrame);

    /// <summary>Buffers rendered so far.</summary>
    public long Buffers { get; private set; }

    /// <summary>How the callbacks keep up (#206): render time against the buffer's budget, late callbacks, audio-thread allocations.</summary>
    public RenderStats Stats { get; } = new();

    /// <summary>Song position (frames) at a QPC timestamp, e.g. a MIDI hit stamped on arrival (#27).</summary>
    public double SongFrameAt(long qpc) => Transport.State.SongFrameAt(Clock.FrameAt(qpc));

    public double SongSecondsAt(long qpc) => Transport.ToSeconds(SongFrameAt(qpc));

    public double SongTicksAt(long qpc) => Transport.ToTicks(SongFrameAt(qpc));

    /// <summary>QPC time at which a song position is written to the device (add the output latency for when it is heard).</summary>
    public long QpcAtSongFrame(double songFrame)
    {
        var state = Transport.State;
        return Clock.QpcAt(state.AnchorStream + (songFrame - state.AnchorSong));
    }

    /// <summary>Sizes the buffers for the device's buffer size, so the callback does not allocate.</summary>
    public void Prepare(int framesPerBuffer)
    {
        if (_stereo.Length < 2 * framesPerBuffer)
            _stereo = new float[2 * framesPerBuffer];
        Mixer.Prepare(framesPerBuffer);
    }

    /// <summary>The buffer callback (audio thread).</summary>
    public int Read(Span<float> buffer)
    {
        var began = Stopwatch.GetTimestamp();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var channels = WaveFormat.Channels;
        var frames = buffer.Length / channels;
        var start = _streamFrame;
        Clock.Record(_timestamp(), start);
        var state = Transport.State;
        Prepare(frames);
        var stereo = _stereo.AsSpan(0, 2 * frames);
        // A buffer that crosses the loop end is rendered in two blocks: up to the end, then from the loop start (#23).
        for (var done = 0; done < frames;)
        {
            var stream = start + done;
            var song = state.SongFrameAt(stream);
            var count = frames - done;
            if (state.Playing && state.IsLooping && song < state.LoopEnd && state.AnchorSong < state.LoopEnd)
                count = (int)Math.Min(count, state.LoopEnd - song);
            var block = new MixBlock(stream, song, state.Playing, count, SampleRate, state.TempoMap, state.LoopStart, state.LoopEnd);
            Mixer.Render(stereo.Slice(2 * done, 2 * count), block);
            done += count;
        }
        if (channels == 2)
            stereo.CopyTo(buffer);
        else
            for (var i = 0; i < frames; i++)
                buffer[i] = 0.5f * (stereo[2 * i] + stereo[2 * i + 1]);
        Buffers++;
        Interlocked.Exchange(ref _streamFrame, start + frames);
        Stats.Record(began, Stopwatch.GetTimestamp(), frames * Stopwatch.Frequency / SampleRate,
            GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
        return frames * channels;
    }
}

using Drumpilot.Core.Music;

namespace Drumpilot.Audio;

/// <summary>One audio buffer: where it is on the stream and in the song.</summary>
/// <param name="SongFrame">Song position of the buffer's first frame (constant while stopped).</param>
/// <param name="LoopStart">The transport's loop (#23): a block never crosses its end; the next block starts at LoopStart.</param>
public readonly record struct MixBlock(long StreamFrame, long SongFrame, bool Playing, int Frames, int SampleRate, TempoMap TempoMap,
    long LoopStart = 0, long LoopEnd = 0)
{
    public bool IsLooping => LoopEnd > LoopStart;

    /// <summary>This block starts where the loop jumped back to, right after a block that ended at the loop end.</summary>
    public bool FollowsLoopEnd(long previousEnd) => IsLooping && previousEnd == LoopEnd && SongFrame == LoopStart;
}

/// <summary>Something that sounds: metronome (#20), synth (#21), backing track (#62). Runs on the audio thread.</summary>
public interface IMixerSource
{
    /// <summary>Adds the block's audio to <paramref name="stereo"/> (interleaved L/R). Must not block or allocate.</summary>
    void Mix(Span<float> stereo, in MixBlock block);
}

/// <summary>A source on the mixer bus with its own volume.</summary>
public sealed class MixerChannel(string name, IMixerSource source)
{
    private float _volume = 1f;

    public string Name { get; } = name;
    public IMixerSource Source { get; } = source;

    public float Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, Math.Clamp(value, 0f, 2f));
    }

    public bool Muted { get; set; }

    /// <summary>While any channel is soloed, only soloed channels sound (#108)…</summary>
    public bool Solo { get; set; }

    /// <summary>…and channels that ignore solo, like the metronome, which is always included.</summary>
    public bool IgnoresSolo { get; init; }

    private long _renderTicks;
    private long _maxRenderTicks;
    private long _blocks;

    /// <summary>#206: what rendering this channel costs (audio thread time), on average and at most per block, in ms.</summary>
    public double AverageRenderMs => Interlocked.Read(ref _blocks) is var n and > 0 ? Interlocked.Read(ref _renderTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency / n : 0;

    public double MaxRenderMs => Interlocked.Read(ref _maxRenderTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Starts a new measurement (#206).</summary>
    public void ResetStats()
    {
        Interlocked.Exchange(ref _renderTicks, 0);
        Interlocked.Exchange(ref _maxRenderTicks, 0);
        Interlocked.Exchange(ref _blocks, 0);
        Interlocked.Exchange(ref _allocatedBytes, 0);
    }

    private long _allocatedBytes;

    /// <summary>#206: what rendering this channel allocated on the audio thread (should stay 0).</summary>
    public long AllocatedBytes => Interlocked.Read(ref _allocatedBytes);

    internal void Record(long ticks, long allocated)
    {
        Interlocked.Add(ref _allocatedBytes, allocated);
        Interlocked.Add(ref _renderTicks, ticks);
        Interlocked.Increment(ref _blocks);
        if (ticks > Interlocked.Read(ref _maxRenderTicks))
            Interlocked.Exchange(ref _maxRenderTicks, ticks);
    }
}

/// <summary>
/// The mixer bus (#19): sums its channels into a stereo buffer, applies the master volume and clips.
/// Channels are added and removed from the UI thread (copy on write); the audio thread reads an array snapshot.
/// </summary>
public sealed class Mixer
{
    private readonly Lock _gate = new();
    private MixerChannel[] _channels = [];
    private float[] _scratch = new float[2 * 4096];
    private float _masterVolume = 1f;

    public IReadOnlyList<MixerChannel> Channels => Volatile.Read(ref _channels);

    public float MasterVolume
    {
        get => Volatile.Read(ref _masterVolume);
        set => Volatile.Write(ref _masterVolume, Math.Clamp(value, 0f, 2f));
    }

    public MixerChannel Add(string name, IMixerSource source, bool ignoresSolo = false)
    {
        var channel = new MixerChannel(name, source) { IgnoresSolo = ignoresSolo };
        lock (_gate)
            Volatile.Write(ref _channels, [.. _channels, channel]);
        return channel;
    }

    public void Remove(MixerChannel channel)
    {
        lock (_gate)
            Volatile.Write(ref _channels, _channels.Where(c => c != channel).ToArray());
    }

    /// <summary>Sizes the scratch buffer for the device's buffer, so rendering does not allocate.</summary>
    public void Prepare(int frames)
    {
        if (_scratch.Length < 2 * frames)
            _scratch = new float[2 * frames];
    }

    /// <summary>Renders one block into <paramref name="stereo"/> (overwritten). Audio thread.</summary>
    public void Render(Span<float> stereo, in MixBlock block)
    {
        stereo.Clear();
        Prepare(block.Frames); // allocates only if the driver changed its buffer size
        var scratch = _scratch.AsSpan(0, stereo.Length);
        var channels = Volatile.Read(ref _channels);
        var anySolo = false;
        foreach (var c in channels)
            anySolo |= c.Solo;
        foreach (var channel in channels)
        {
            var volume = channel.Volume;
            if (channel.Muted || volume == 0 || (anySolo && !channel.Solo && !channel.IgnoresSolo))
                continue;
            scratch.Clear();
            var began = System.Diagnostics.Stopwatch.GetTimestamp();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            channel.Source.Mix(scratch, block);
            channel.Record(System.Diagnostics.Stopwatch.GetTimestamp() - began, GC.GetAllocatedBytesForCurrentThread() - allocated);
            for (var i = 0; i < stereo.Length; i++)
                stereo[i] += scratch[i] * volume;
        }
        var master = MasterVolume;
        for (var i = 0; i < stereo.Length; i++)
            stereo[i] = Math.Clamp(stereo[i] * master, -1f, 1f);
    }
}

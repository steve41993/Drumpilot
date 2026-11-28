namespace Drumpilot.Audio;

/// <summary>
/// Single-producer / single-consumer ring of samples: a feeder thread renders ahead (synth #21, backing track #62), the audio
/// thread only copies out (spike #7). Lock-free; each side owns one index.
/// </summary>
public sealed class SampleRing(int capacity)
{
    private readonly float[] _buffer = new float[capacity];
    private long _written; // producer
    private long _read; // consumer

    public int Capacity => _buffer.Length;
    public int Available => (int)(Volatile.Read(ref _written) - Volatile.Read(ref _read));
    public int Free => Capacity - Available;

    /// <summary>Producer: copies as much as fits; returns the number of samples written.</summary>
    public int Write(ReadOnlySpan<float> samples)
    {
        var written = _written;
        var count = Math.Min(samples.Length, Capacity - (int)(written - Volatile.Read(ref _read)));
        var start = (int)(written % Capacity);
        var first = Math.Min(count, Capacity - start); // two parts when the range wraps around the end
        samples[..first].CopyTo(_buffer.AsSpan(start));
        samples[first..count].CopyTo(_buffer);
        Volatile.Write(ref _written, written + count);
        return count;
    }

    /// <summary>Consumer: copies up to <paramref name="target"/>.Length samples; returns how many were there.</summary>
    public int Read(Span<float> target)
    {
        var read = _read;
        var count = Math.Min(target.Length, (int)(Volatile.Read(ref _written) - read));
        var start = (int)(read % Capacity);
        var first = Math.Min(count, Capacity - start);
        _buffer.AsSpan(start, first).CopyTo(target);
        _buffer.AsSpan(0, count - first).CopyTo(target[first..]);
        Volatile.Write(ref _read, read + count);
        return count;
    }

    /// <summary>Total samples written so far (a ring position the producer can hand to the consumer).</summary>
    public long WrittenTotal => Volatile.Read(ref _written);

    /// <summary>Consumer: skips ahead to a position the producer reported (drops what lies before it).</summary>
    public void SkipTo(long position) => Volatile.Write(ref _read, Math.Clamp(position, _read, Volatile.Read(ref _written)));

    /// <summary>Consumer: drops up to <paramref name="count"/> samples.</summary>
    public void Discard(int count) => SkipTo(_read + count);

    /// <summary>Consumer: drops everything buffered (e.g. after a seek).</summary>
    public void Clear() => Volatile.Write(ref _read, Volatile.Read(ref _written));
}

/// <summary>A mixer source that plays what a feeder thread put into a <see cref="SampleRing"/> (stereo).</summary>
public sealed class RingSource(SampleRing ring) : IMixerSource
{
    private long _underruns;

    public SampleRing Ring { get; } = ring;

    /// <summary>Buffers that found the ring short of samples (the feeder fell behind).</summary>
    public long Underruns => Interlocked.Read(ref _underruns);

    public void Mix(Span<float> stereo, in MixBlock block)
    {
        if (!block.Playing)
            return;
        Span<float> chunk = stackalloc float[256];
        var done = 0;
        while (done < stereo.Length)
        {
            var part = chunk[..Math.Min(chunk.Length, stereo.Length - done)];
            var got = Ring.Read(part);
            for (var i = 0; i < got; i++)
                stereo[done + i] += part[i];
            done += got;
            if (got < part.Length)
            {
                Interlocked.Increment(ref _underruns);
                return;
            }
        }
    }
}

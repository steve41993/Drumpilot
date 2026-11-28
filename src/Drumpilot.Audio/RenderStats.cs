using System.Diagnostics;

namespace Drumpilot.Audio;

/// <summary>
/// How the audio callbacks keep up (#206): per block the time it took against the time the buffer lasts (its budget), the gap since
/// the previous callback, and what the audio thread allocated. A block over its budget, or a callback much later than one buffer after
/// the last, is heard as a crackle or a drop; allocations on the audio thread feed the garbage collector, whose pauses stop it.
/// Written by the audio thread only; read anywhere (a value may be a block old). <see cref="Reset"/> starts a new measurement.
/// </summary>
public sealed class RenderStats
{
    private long _blocks;
    private long _renderTicks;
    private long _maxRenderTicks;
    private long _overruns;
    private long _lateCallbacks;
    private long _maxGapTicks;
    private long _allocatedBytes;
    private long _allocatingBlocks;
    private long _lastStart;
    private long _resetRequested;

    /// <summary>A callback this much later than one buffer after the previous one counts as late (the device waited).</summary>
    public const double LateFactor = 1.5;

    public long Blocks => Interlocked.Read(ref _blocks);

    /// <summary>Average render time of a block, in ms.</summary>
    public double AverageRenderMs => Blocks == 0 ? 0 : Ms(Interlocked.Read(ref _renderTicks)) / Blocks;

    public double MaxRenderMs => Ms(Interlocked.Read(ref _maxRenderTicks));

    /// <summary>Blocks that took longer than the buffer lasts.</summary>
    public long Overruns => Interlocked.Read(ref _overruns);

    /// <summary>Callbacks that came more than <see cref="LateFactor"/> buffers after the previous one.</summary>
    public long LateCallbacks => Interlocked.Read(ref _lateCallbacks);

    /// <summary>The longest time between two callbacks, in ms.</summary>
    public double MaxGapMs => Ms(Interlocked.Read(ref _maxGapTicks));

    /// <summary>Bytes the audio thread allocated while rendering (should stay 0), and in how many blocks.</summary>
    public long AllocatedBytes => Interlocked.Read(ref _allocatedBytes);

    public long AllocatingBlocks => Interlocked.Read(ref _allocatingBlocks);

    /// <summary>Starts a new measurement (any thread; the audio thread clears at its next block).</summary>
    public void Reset() => Interlocked.Exchange(ref _resetRequested, 1);

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    /// <summary>Audio thread: a block rendered from <paramref name="start"/> to <paramref name="end"/> (timestamps), lasting
    /// <paramref name="budgetTicks"/>, allocating <paramref name="allocated"/> bytes.</summary>
    internal void Record(long start, long end, long budgetTicks, long allocated)
    {
        if (Interlocked.Exchange(ref _resetRequested, 0) == 1)
        {
            _blocks = _renderTicks = _maxRenderTicks = _overruns = _lateCallbacks = _maxGapTicks = _allocatedBytes = _allocatingBlocks = 0;
            _lastStart = 0;
        }
        var render = end - start;
        Interlocked.Increment(ref _blocks);
        Interlocked.Add(ref _renderTicks, render);
        if (render > _maxRenderTicks)
            Interlocked.Exchange(ref _maxRenderTicks, render);
        if (render > budgetTicks)
            Interlocked.Increment(ref _overruns);
        if (_lastStart != 0)
        {
            var gap = start - _lastStart;
            if (gap > _maxGapTicks)
                Interlocked.Exchange(ref _maxGapTicks, gap);
            if (gap > budgetTicks * LateFactor)
                Interlocked.Increment(ref _lateCallbacks);
        }
        _lastStart = start;
        if (allocated > 0)
        {
            Interlocked.Add(ref _allocatedBytes, allocated);
            Interlocked.Increment(ref _allocatingBlocks);
        }
    }
}

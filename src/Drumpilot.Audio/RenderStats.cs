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
    private long _since = Stopwatch.GetTimestamp();

    // #226: every late or overrunning block (a whole song of them), with what the garbage collector did since the block before: a
    // ring, written by the audio thread without allocating, read as a copy.
    private const int KeptGlitches = 4096;
    private readonly Glitch[] _glitches = new Glitch[KeptGlitches];
    private long _glitchCount;
    private long _glitchesWithGc;
    private int _gen0, _gen1, _gen2;
    private TimeSpan _gcPause;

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

    /// <summary>#226: late or overrunning blocks since the reset, and how many of them had a garbage collection since the block before.</summary>
    public long Glitches => Interlocked.Read(ref _glitchCount);

    public long GlitchesWithGc => Interlocked.Read(ref _glitchesWithGc);

    /// <summary>#226: the latest glitches (at most 4096), oldest first; a copy (a value may be one being written).</summary>
    public IReadOnlyList<Glitch> RecentGlitches()
    {
        var count = Glitches;
        var kept = (int)Math.Min(count, KeptGlitches);
        var result = new Glitch[kept];
        for (var i = 0; i < kept; i++)
            result[i] = _glitches[(count - kept + i) % KeptGlitches];
        return result;
    }

    /// <summary>Starts a new measurement (any thread; the audio thread clears at its next block).</summary>
    public void Reset() => Interlocked.Exchange(ref _resetRequested, 1);

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    /// <summary>Audio thread: a block rendered from <paramref name="start"/> to <paramref name="end"/> (timestamps), lasting
    /// <paramref name="budgetTicks"/>, allocating <paramref name="allocated"/> bytes, at <paramref name="songSeconds"/> of the song (NaN while
    /// stopped); <paramref name="audible"/>: the output had sound just before or in this block (#227: a gap in silence is not heard).</summary>
    internal void Record(long start, long end, long budgetTicks, long allocated, double songSeconds = double.NaN, bool audible = true)
    {
        var (gen0, gen1, gen2, pause) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), GC.GetTotalPauseDuration());
        if (Interlocked.Exchange(ref _resetRequested, 0) == 1)
        {
            _blocks = _renderTicks = _maxRenderTicks = _overruns = _lateCallbacks = _maxGapTicks = _allocatedBytes = _allocatingBlocks = 0;
            _glitchCount = _glitchesWithGc = 0;
            _lastStart = 0;
            _since = start;
            (_gen0, _gen1, _gen2, _gcPause) = (gen0, gen1, gen2, pause);
        }
        var render = end - start;
        Interlocked.Increment(ref _blocks);
        Interlocked.Add(ref _renderTicks, render);
        if (render > _maxRenderTicks)
            Interlocked.Exchange(ref _maxRenderTicks, render);
        var overrun = render > budgetTicks;
        if (overrun)
            Interlocked.Increment(ref _overruns);
        var late = false;
        var gapTicks = 0L;
        if (_lastStart != 0)
        {
            gapTicks = start - _lastStart;
            if (gapTicks > _maxGapTicks)
                Interlocked.Exchange(ref _maxGapTicks, gapTicks);
            late = gapTicks > budgetTicks * LateFactor;
            if (late)
                Interlocked.Increment(ref _lateCallbacks);
        }
        if (late || overrun)
        {
            // The collections since the block before: a pause there stopped this thread (or the one feeding it).
            var glitch = new Glitch(Ms(start - _since) / 1000, songSeconds, Ms(gapTicks), Ms(render), gen0 - _gen0, gen1 - _gen1, gen2 - _gen2,
                (pause - _gcPause).TotalMilliseconds, audible);
            var n = _glitchCount;
            _glitches[n % KeptGlitches] = glitch;
            Interlocked.Exchange(ref _glitchCount, n + 1);
            if (glitch.Collections > 0)
                Interlocked.Increment(ref _glitchesWithGc);
        }
        (_gen0, _gen1, _gen2, _gcPause) = (gen0, gen1, gen2, pause);
        _lastStart = start;
        if (allocated > 0)
        {
            Interlocked.Add(ref _allocatedBytes, allocated);
            Interlocked.Increment(ref _allocatingBlocks);
        }
    }
}

/// <summary>
/// #226: a block that came late (its gap since the previous callback, in ms) or took longer than its buffer lasts (its render time), at
/// <paramref name="Seconds"/> since the measurement started and <paramref name="SongSeconds"/> into the song; with the collections up to
/// each generation and the GC pause time since the block before; <paramref name="Audible"/>: there was sound around it.
/// </summary>
public readonly record struct Glitch(double Seconds, double SongSeconds, double GapMs, double RenderMs, int Gen0, int Gen1, int Gen2, double GcPauseMs,
    bool Audible = true)
{
    /// <summary>Collections of any generation (a gen1 or gen2 collection also counts as one of gen0).</summary>
    public int Collections => Gen0;
}

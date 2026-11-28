namespace Drumpilot.Audio;

/// <summary>The fitted line frame = <see cref="FrameRef"/> + <see cref="FramesPerTick"/> · (qpc − <see cref="QpcRef"/>).</summary>
public sealed record ClockFit(long QpcRef, double FrameRef, double FramesPerTick)
{
    public double FrameAt(long qpc) => FrameRef + FramesPerTick * (qpc - QpcRef);

    public long QpcAt(double frame) => QpcRef + (long)Math.Round((frame - FrameRef) / FramesPerTick);
}

/// <summary>
/// Maps QPC timestamps (<see cref="System.Diagnostics.Stopwatch"/>) onto the stream's sample position and back (ADR-0005, #19).
/// Every buffer callback records (QPC, frame). Callbacks are averaged in 5 ms bins (the UMC delivers them in USB-frame bursts)
/// and a least-squares line over the last ~5 s of bins is the mapping, so it follows the real audio clock: the UMC runs
/// 143 ppm off QPC, which a nominal-rate mapping would turn into 34 ms per 4-minute song (spike #5).
/// <see cref="Record"/> is called on the audio thread only; the mapping can be read from any thread.
/// </summary>
public sealed class AudioClock
{
    public const int Capacity = 1024;
    private readonly double[] _x = new double[Capacity]; // bin mean QPC, relative to _origin
    private readonly double[] _y = new double[Capacity]; // bin mean frame
    private readonly long _binTicks;
    private long _origin = long.MinValue;
    private int _count;
    private int _next;
    private long _binStart;
    private int _binCount;
    private double _binX;
    private double _binY;
    private ClockFit _fit;

    public AudioClock(int sampleRate, long qpcFrequency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(qpcFrequency);
        SampleRate = sampleRate;
        QpcFrequency = qpcFrequency;
        NominalFramesPerTick = (double)sampleRate / qpcFrequency;
        _binTicks = qpcFrequency / 200;
        _fit = new ClockFit(0, 0, NominalFramesPerTick);
    }

    public int SampleRate { get; }
    public long QpcFrequency { get; }
    public double NominalFramesPerTick { get; }

    /// <summary>The current mapping (an immutable snapshot).</summary>
    public ClockFit Fit => Volatile.Read(ref _fit);

    /// <summary>How far the audio clock runs off QPC, in parts per million (+ = audio faster).</summary>
    public double DriftPpm => (Fit.FramesPerTick / NominalFramesPerTick - 1) * 1e6;

    /// <summary>The stream frame that was being written at <paramref name="qpc"/> (fractional).</summary>
    public double FrameAt(long qpc) => Fit.FrameAt(qpc);

    public long QpcAt(double frame) => Fit.QpcAt(frame);

    /// <summary>A buffer callback started writing <paramref name="frame"/> at <paramref name="qpc"/>. Audio thread only; does not allocate except to publish a new fit.</summary>
    public void Record(long qpc, long frame)
    {
        if (_origin == long.MinValue)
        {
            _origin = qpc;
            _binStart = qpc;
        }
        if (qpc - _binStart >= _binTicks && _binCount > 0)
        {
            _x[_next] = _binX / _binCount;
            _y[_next] = _binY / _binCount;
            _next = (_next + 1) % Capacity;
            _count = Math.Min(_count + 1, Capacity);
            _binStart = qpc;
            _binCount = 0;
            _binX = _binY = 0;
            if (_count >= 2)
                Volatile.Write(ref _fit, Compute());
        }
        _binX += qpc - _origin;
        _binY += frame;
        _binCount++;
        // Until two bins exist the nominal rate through the latest callback is the best guess.
        if (_count < 2)
            Volatile.Write(ref _fit, new ClockFit(qpc, frame, NominalFramesPerTick));
    }

    private ClockFit Compute()
    {
        double mx = 0, my = 0;
        for (var i = 0; i < _count; i++)
        {
            mx += _x[i];
            my += _y[i];
        }
        mx /= _count;
        my /= _count;
        double sxy = 0, sxx = 0;
        for (var i = 0; i < _count; i++)
        {
            var dx = _x[i] - mx;
            sxy += dx * (_y[i] - my);
            sxx += dx * dx;
        }
        var slope = sxx > 0 ? sxy / sxx : NominalFramesPerTick;
        // Reference at the window's mean (rounded to a whole tick, the frame adjusted to match).
        var qpcRef = _origin + (long)Math.Round(mx);
        return new ClockFit(qpcRef, my + slope * (qpcRef - _origin - mx), slope);
    }
}

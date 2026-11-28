namespace Drumpilot.Core.Music;

public readonly record struct TempoChange(long Tick, double Bpm);

/// <summary>
/// Converts between ticks and seconds on a timeline with stepwise tempo changes (quarter note = beat).
/// Ticks before the first change (e.g. a count-in at negative ticks) use the initial tempo.
/// </summary>
public sealed class TempoMap
{
    private readonly TempoChange[] _changes;
    private readonly double[] _secondsAtChange;

    public TempoMap(double initialBpm, IEnumerable<TempoChange>? changes = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(initialBpm);
        // A later change at the same tick wins; tick 0 always has a tempo.
        var byTick = new SortedDictionary<long, double> { [0] = initialBpm };
        foreach (var c in changes ?? [])
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(c.Bpm);
            ArgumentOutOfRangeException.ThrowIfNegative(c.Tick);
            byTick[c.Tick] = c.Bpm;
        }
        _changes = byTick.Select(kv => new TempoChange(kv.Key, kv.Value)).ToArray();
        _secondsAtChange = new double[_changes.Length];
        for (var i = 1; i < _changes.Length; i++)
            _secondsAtChange[i] = _secondsAtChange[i - 1] + SecondsPerTick(_changes[i - 1].Bpm) * (_changes[i].Tick - _changes[i - 1].Tick);
    }

    public IReadOnlyList<TempoChange> Changes => _changes;

    public double TempoAt(long tick) => _changes[SegmentAtTick(tick)].Bpm;

    public double ToSeconds(long tick) => ToSeconds((double)tick);

    public double ToSeconds(double tick)
    {
        var i = SegmentAtTick(tick);
        return _secondsAtChange[i] + (tick - _changes[i].Tick) * SecondsPerTick(_changes[i].Bpm);
    }

    /// <summary>Inverse of <see cref="ToSeconds(double)"/>; returns fractional ticks.</summary>
    public double ToTicks(double seconds)
    {
        var i = _secondsAtChange.Length - 1;
        while (i > 0 && _secondsAtChange[i] > seconds)
            i--;
        return _changes[i].Tick + (seconds - _secondsAtChange[i]) / SecondsPerTick(_changes[i].Bpm);
    }

    /// <summary>The same map played faster or slower (factor 0.8 = 80 % speed).</summary>
    public TempoMap Scaled(double factor)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(factor);
        return new TempoMap(_changes[0].Bpm * factor, _changes.Skip(1).Select(c => c with { Bpm = c.Bpm * factor }));
    }

    private static double SecondsPerTick(double bpm) => 60.0 / bpm / Ticks.PerQuarter;

    private int SegmentAtTick(double tick)
    {
        var i = _changes.Length - 1;
        while (i > 0 && _changes[i].Tick > tick)
            i--;
        return i;
    }
}

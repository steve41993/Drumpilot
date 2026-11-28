namespace Drumpilot.Core.Judging;

/// <summary>One tap matched to its click: the raw offset in ms (hit − click as written, positive = the hit arrived later).</summary>
public sealed record CalibrationTap(int Click, double OffsetMs);

/// <summary>
/// The optional play-along test of the latency calibration (#28): clicks at a fixed tempo, the first ones a count-in; each later
/// click takes the nearest hit within half a beat. The raw mean offset contains the output latency, the MIDI input latency and the
/// player's own rushing or dragging, which cannot be told apart, so <see cref="Split"/> divides it into the estimated hardware part
/// and the rest ("you"); the player decides what to apply (owner decision on #28: the player's own offset is never hidden silently).
/// </summary>
public sealed class LatencyCalibration
{
    /// <summary>The spread below which the taps count as consistent enough to rely on.</summary>
    public const double ConsistentSdMs = 15;

    private readonly CalibrationTap?[] _taps;

    public LatencyCalibration(int clicks = 16, int countIn = 4, double bpm = 90)
    {
        Clicks = clicks;
        CountIn = countIn;
        Bpm = bpm;
        _taps = new CalibrationTap?[clicks];
    }

    public int Clicks { get; }
    public int CountIn { get; }
    public double Bpm { get; }
    public double IntervalMs => 60_000 / Bpm;

    /// <summary>Click times in ms from the start (click 0 at 0).</summary>
    public double ClickMs(int click) => click * IntervalMs;

    /// <summary>Clicks that are measured (after the count-in).</summary>
    public int Measured => Clicks - CountIn;

    public IReadOnlyList<CalibrationTap?> Taps => _taps;

    public IReadOnlyList<CalibrationTap> Valid => _taps.OfType<CalibrationTap>().ToList();

    /// <summary>Takes a hit at <paramref name="timeMs"/> (raw song time); returns its tap, or null for count-in, stray or second hits.</summary>
    public CalibrationTap? Add(double timeMs)
    {
        var click = (int)Math.Round(timeMs / IntervalMs);
        if (click < CountIn || click >= Clicks || _taps[click] is not null)
            return null;
        var tap = new CalibrationTap(click, timeMs - ClickMs(click));
        _taps[click] = tap;
        return tap;
    }

    public double? MeanMs => Valid.Count == 0 ? null : Valid.Average(t => t.OffsetMs);

    public double? SpreadMs
    {
        get
        {
            var valid = Valid;
            if (valid.Count < 2)
                return null;
            var mean = valid.Average(t => t.OffsetMs);
            return Math.Sqrt(valid.Sum(t => (t.OffsetMs - mean) * (t.OffsetMs - mean)) / (valid.Count - 1));
        }
    }

    public bool IsConsistent => SpreadMs is { } sd && sd <= ConsistentSdMs && Valid.Count >= Measured / 2;

    /// <summary>The mean split into the estimated hardware latency and the rest, which is the player (positive = late).</summary>
    public (double HardwareMs, double PlayerMs)? Split(double outputLatencyMs, double inputLatencyMs) =>
        MeanMs is { } mean ? (outputLatencyMs + inputLatencyMs, mean - outputLatencyMs - inputLatencyMs) : null;
}

using Drumpilot.Core.Music;

namespace Drumpilot.Audio;

/// <summary>Where a played bar lies in the recording: the audio time (s) of the song's time 0 there, and how well its hits fit.</summary>
/// <param name="Bar">The played bar (0-based).</param>
/// <param name="LagSeconds">The audio time of the song's second 0, measured at this bar (equal lags: the recording keeps the notated tempo).</param>
/// <param name="Fit">How strongly the recording has onsets at the bar's hits (relative; about 1 = no better than chance).</param>
/// <param name="Poor">The fit is well below the song's usual one: the tab may not match the recording here.</param>
public sealed record BarFit(int Bar, double LagSeconds, double Fit, bool Poor);

/// <summary>Played bars in which the recording keeps the song's notated tempo: one lag throughout.</summary>
public sealed record SteadyStretch(int FirstBar, int LastBar, double LagSeconds);

/// <summary>Suggested pins (#180) with what they come from: the steady stretches and the fit of every bar with hits.</summary>
public sealed record AlignmentSuggestion(IReadOnlyList<BackingAnchor> Pins, IReadOnlyList<SteadyStretch> Stretches, IReadOnlyList<BarFit> Bars);

/// <summary>
/// Assisted alignment (#180): follows the song's kick, snare and tom hits through the recording and finds where it keeps the
/// notated tempo and where it drifts. Pins go to the first bar, and around every drift: the bar where it starts (at the old lag)
/// and the bar where it is steady again (at the new one); where a drift is uneven, more pins follow it (within the tolerance, 20 ms by default). Between pins
/// the alignment then stretches the song evenly (#64), outside them it plays as written, so the suggestion goes with a speed of 100 %.
/// </summary>
public static class AlignmentAnalysis
{
    private const double NominalStep = 0.005; // s; the step of the onset envelope is the nearest whole number of samples
    private const double FollowSeconds = 0.15; // how far the lag may move from one bar to the next
    private const double RangeSeconds = 3; // how far from the start the recording may drift in all ("Too Late": 1.5 s)
    private const double ChangeCost = 40; // per second of lag change, in units of fit
    private const double SteadyTolerance = 0.015;
    private const int MinSteadyBars = 4;
    private const int MinHits = 3;
    /// <summary>How far a bar between two pins may be from their even stretch by default (#180: right for "Black Mammoth").</summary>
    public const double DefaultToleranceMs = 20;
    private const int StartBars = 32; // the bars that find where the song starts
    private const int StartCandidates = 6; // the best places for them, each followed through the whole song

    /// <param name="timeline">The song as it plays with the recording (with its drumless intro, if on): the pins' bars are its played bars.</param>
    /// <param name="song">The same song (its notes).</param>
    /// <param name="stereo">The recording, interleaved stereo; its drums alone work best (the recording less its drumless version).</param>
    /// <param name="toleranceMs">How far a bar between two pins may be from their even stretch before it gets a pin of its own
    /// (Settings → Audio, #180): smaller follows the recording more closely with more pins.</param>
    public static AlignmentSuggestion Suggest(Timeline timeline, Song song, ReadOnlySpan<float> stereo, int sampleRate,
        double toleranceMs = DefaultToleranceMs, CancellationToken cancel = default)
    {
        var (envelope, step) = Onsets(stereo, sampleRate, cancel);
        var map = timeline.TempoMap;
        var hits = timeline.Measures.Select(m => song.Measures[m.WrittenIndex].Notes.Where(n => IsDrum(n.Instrument))
            .Select(n => map.ToSeconds(m.StartTick + n.Offset)).ToArray()).ToArray();
        var bars = Follow(hits, envelope, step, cancel);
        if (bars.Count == 0)
            return new AlignmentSuggestion([], [], []);
        var stretches = Steady(bars);
        return new AlignmentSuggestion(Refine(Pins(stretches, timeline), bars, timeline, Math.Max(1, toleranceMs) / 1000), stretches, bars);
    }

    private static bool IsDrum(DrumInstrument instrument) => instrument is DrumInstrument.Kick or DrumInstrument.Kick2 or DrumInstrument.Snare
        or DrumInstrument.Tom1 or DrumInstrument.Tom2 or DrumInstrument.Tom3 or DrumInstrument.Tom4 or DrumInstrument.FloorTom;

    // Onset strength every 5 ms: the rise of the log energy of the signal's slope (transients stand out), normalised over ±1 s.
    private static (double[] Envelope, double Step) Onsets(ReadOnlySpan<float> stereo, int sampleRate, CancellationToken cancel)
    {
        var hop = (int)Math.Round(sampleRate * NominalStep);
        var frames = stereo.Length / 2 / hop;
        var rise = new double[frames];
        var previous = 0.0;
        for (var f = 0; f < frames; f++)
        {
            if (f % 4096 == 0)
                cancel.ThrowIfCancellationRequested();
            double energy = 0;
            for (var i = Math.Max(1, f * hop); i < (f + 1) * hop; i++)
            {
                var slope = stereo[2 * i] + stereo[2 * i + 1] - stereo[2 * i - 2] - stereo[2 * i - 1];
                energy += slope * slope;
            }
            var log = Math.Log(1e-9 + energy);
            rise[f] = Math.Max(0, log - previous);
            previous = log;
        }
        // A running mean over ±1 s, so loud and quiet passages weigh alike.
        var window = (int)Math.Round(sampleRate / (double)hop);
        var sum = new double[frames + 1];
        for (var f = 0; f < frames; f++)
            sum[f + 1] = sum[f] + rise[f];
        var envelope = new double[frames];
        for (var f = 0; f < frames; f++)
        {
            var (from, to) = (Math.Max(0, f - window), Math.Min(frames, f + window));
            envelope[f] = rise[f] / ((sum[to] - sum[from]) / (to - from) + 1e-9);
        }
        // Each frame holds the strongest of itself and its neighbours (a hit may fall 5 ms either side), computed once for all lags.
        var peaks = new double[frames];
        for (var f = 0; f < frames; f++)
            peaks[f] = Math.Max(envelope[f], Math.Max(f > 0 ? envelope[f - 1] : 0, f + 1 < frames ? envelope[f + 1] : 0));
        return (peaks, (double)hop / sampleRate);
    }

    // The mean onset strength at the hits moved by the lag (each frame holds its strongest neighbour); a hit outside the
    // recording counts as none, so a lag that pushes the song past the recording's end does not win on its few hits left inside.
    private static double Score(double[] envelope, double step, double[] seconds, double lag)
    {
        var sum = 0.0;
        foreach (var t in seconds)
        {
            var f = (int)Math.Round((t + lag) / step);
            if (f >= 0 && f < envelope.Length)
                sum += envelope[f];
        }
        return seconds.Length == 0 ? 0 : sum / seconds.Length;
    }

    private static List<BarFit> Follow(double[][] hits, double[] envelope, double step, CancellationToken cancel)
    {
        var withHits = Enumerable.Range(0, hits.Length).Where(b => hits[b].Length >= MinHits).ToList();
        if (withHits.Count == 0)
            return [];
        // Where the song starts, searched over the whole recording (a song may start minutes into it). Two kinds of candidates, each
        // followed through the whole song; the path that fits best in total is the start:
        // - the places where the first bars with hits fit best at the notated tempo. They alone can fit better somewhere else when
        //   the recording drifts early (#180, "Too Late": a later passage won by the first bars, but from there the song runs past
        //   the recording's end), so they are only candidates;
        // - the places where the whole song fits best at the notated tempo (#228, "Spring"): a groove that repeats through the song
        //   fits its first bars about as well in many places, and the best of them may all lie in one later passage, but only the
        //   true start lines up every section in its order.
        var first = withHits.Take(StartBars).SelectMany(b => hits[b]).ToArray();
        var all = withHits.SelectMany(b => hits[b]).ToArray();
        var audioSeconds = envelope.Length * step;
        var start = -first.Min();
        var steps = (int)Math.Round(audioSeconds / step);
        var candidates = new List<int>();
        AddCandidates(Enumerable.Range(0, steps).Select(k => Score(envelope, step, first, start + k * step)).ToArray(), candidates, step, cancel);
        AddCandidates(Enumerable.Range(0, steps).Select(k => Score(envelope, step, all, start + k * step)).ToArray(), candidates, step, cancel);
        var paths = candidates.Select(k => Path(hits, withHits, envelope, step, start + k * step, audioSeconds, cancel)).ToList();
        return paths.MaxBy(p => p.Total).Bars;
    }

    // The best StartCandidates places by a score (at least a second apart, and apart from those already chosen).
    private static void AddCandidates(double[] scores, List<int> candidates, double step, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var apart = (int)Math.Round(1 / step);
        var added = 0;
        foreach (var k in Enumerable.Range(0, scores.Length).OrderByDescending(k => scores[k]))
        {
            if (candidates.All(c => Math.Abs(c - k) > apart))
            {
                candidates.Add(k);
                added++;
            }
            if (added == StartCandidates)
                break;
        }
    }

    // The lag of every bar, as the path through the possible lags (±3 s around the start) with the best fit in total, less a
    // cost for every change of lag: a bar caught on a neighbouring sixteenth does not pay, a drift that holds for bars does (Viterbi).
    private static (List<BarFit> Bars, double Total) Path(double[][] hits, List<int> withHits, double[] envelope, double step, double lag,
        double audioSeconds, CancellationToken cancel)
    {
        var played = withHits.Where(b => hits[b].Min() + lag <= audioSeconds).ToList(); // the recording may end before the song
        if (played.Count == 0)
            return ([], double.NegativeInfinity);
        var reach = (int)Math.Round(FollowSeconds / step);
        var range = (int)Math.Round(RangeSeconds / step);
        var states = 2 * range + 1;
        double Lag(int state) => lag + (state - range) * step;
        var fits = new double[played.Count][];
        for (var i = 0; i < played.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var window = hits[played[i]];
            fits[i] = [.. Enumerable.Range(0, states).Select(s => Score(envelope, step, window, Lag(s)))];
        }
        var total = Enumerable.Range(0, states).Select(s => fits[0][s] - ChangeCost * Math.Abs(s - range) * step).ToArray();
        var from = new int[played.Count][];
        for (var i = 1; i < played.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var next = new double[states];
            from[i] = new int[states];
            for (var s = 0; s < states; s++)
            {
                var (best, bestFrom) = (double.NegativeInfinity, s);
                for (var p = Math.Max(0, s - reach); p <= Math.Min(states - 1, s + reach); p++)
                {
                    var value = total[p] - ChangeCost * Math.Abs(s - p) * step;
                    if (value > best)
                        (best, bestFrom) = (value, p);
                }
                next[s] = best + fits[i][s];
                from[i][s] = bestFrom;
            }
            total = next;
        }
        var path = new int[played.Count];
        path[^1] = Array.IndexOf(total, total.Max());
        for (var i = played.Count - 1; i > 0; i--)
            path[i - 1] = from[i][path[i]];

        var bars = played.Select((bar, i) => new BarFit(bar, Math.Round(Lag(path[i]), 4), fits[i][path[i]], false)).ToList();
        var usual = Median(bars.Select(b => b.Fit));
        return ([.. bars.Select(b => b with { Poor = b.Fit < 0.6 * usual })], total.Max());
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
    }

    // Runs of bars with the same lag (within the tolerance), at least a few bars long; neighbours with the same lag are joined. The
    // lags are smoothed over five bars first, so a single bar caught on a neighbouring note does not break a run.
    private static List<SteadyStretch> Steady(List<BarFit> bars)
    {
        var smooth = bars.Select((_, i) => Median(bars.Skip(Math.Max(0, i - 2)).Take(Math.Min(i, 2) + 3).Select(b => b.LagSeconds))).ToList();
        var runs = new List<List<int>>();
        for (var i = 0; i < bars.Count; i++)
        {
            if (runs.Count > 0 && Math.Abs(smooth[i] - Median(runs[^1].Select(k => smooth[k]))) <= SteadyTolerance)
                runs[^1].Add(i);
            else
                runs.Add([i]);
        }
        var stretches = new List<SteadyStretch>();
        foreach (var run in runs.Select(r => r.Select(k => bars[k]).ToList()).Where(r => r.Count(b => !b.Poor) >= MinSteadyBars))
        {
            var good = run.Where(b => !b.Poor).ToList();
            var lag = Median(good.Select(b => b.LagSeconds));
            // The smoothing reaches into a drift by a bar or two: the stretch begins and ends with bars that have its lag themselves.
            var inside = run.Where(b => Math.Abs(b.LagSeconds - lag) <= SteadyTolerance).ToList();
            if (inside.Count == 0)
                continue;
            var stretch = new SteadyStretch(inside[0].Bar, inside[^1].Bar, lag);
            if (stretches.Count > 0 && Math.Abs(stretches[^1].LagSeconds - stretch.LagSeconds) <= SteadyTolerance)
                stretches[^1] = stretches[^1] with { LastBar = stretch.LastBar };
            else
                stretches.Add(stretch);
        }
        return stretches;
    }

    // The pins go where the measurement puts them, never onto section starts or other fixed places (owner, #180: with the pin on the
    // Chorus start, bar 51, "Black Mammoth" drifted in bars 46–50, because between two pins the song is stretched evenly).
    private static List<BackingAnchor> Pins(List<SteadyStretch> stretches, Timeline timeline)
    {
        BackingAnchor Pin(int bar, double lag) => new(bar, Math.Round((lag + timeline.TempoMap.ToSeconds(timeline.Measures[bar].StartTick)) * 1000, 1));

        var pins = new List<BackingAnchor>();
        if (stretches.Count == 0)
            return pins;
        pins.Add(Pin(stretches[0].FirstBar, stretches[0].LagSeconds));
        for (var k = 1; k < stretches.Count; k++)
        {
            var (before, after) = (stretches[k - 1], stretches[k]);
            // Where the drift starts: the downbeat after the last steady bar (steady to its end, so still at the old lag).
            var end = Math.Min(before.LastBar + 1, timeline.Measures.Count - 1);
            // Where it is steady again: the bar after its first steady one, whose downbeat may still drift.
            var start = Math.Min(after.FirstBar + 1, after.LastBar);
            if (end > pins[^1].Bar && end < start)
                pins.Add(Pin(end, before.LagSeconds));
            if (start > pins[^1].Bar)
                pins.Add(Pin(start, after.LagSeconds));
        }
        return pins;
    }

    // Between two pins the song is stretched evenly. Where a measured bar is further than the tolerance from that even line (a drift
    // that is not even), it gets a pin of its own, until every bar between pins is within it.
    private static List<BackingAnchor> Refine(List<BackingAnchor> pins, List<BarFit> bars, Timeline timeline, double tolerance)
    {
        var measured = bars; // with the poor-fit bars: a fast drift smears a bar's hits, but the path still follows it
        // Smoothed over three bars: where the tab fits poorly, single bars wander a little around the drift.
        var smooth = measured.Select((_, i) => Median(measured.Skip(Math.Max(0, i - 1)).Take(i == 0 ? 2 : 3).Select(b => b.LagSeconds))).ToList();
        // A bar's lag is its average; at its downbeat (where a pin goes) it is between that and the previous bar's.
        var lags = smooth.Select((l, i) => i > 0 && measured[i - 1].Bar == measured[i].Bar - 1 ? (smooth[i - 1] + l) / 2 : l).ToList();
        double Seconds(int bar) => timeline.TempoMap.ToSeconds(timeline.Measures[bar].StartTick);
        double LagOf(BackingAnchor pin) => pin.AudioMs / 1000 - Seconds(pin.Bar);
        for (var round = 0; round < 32; round++)
        {
            var (worst, worstIndex, worstGap) = (0.0, -1, -1);
            for (var k = 1; k < pins.Count; k++)
            {
                var (from, to) = (pins[k - 1], pins[k]);
                var (t0, t1, l0, l1) = (Seconds(from.Bar), Seconds(to.Bar), LagOf(from), LagOf(to));
                for (var i = 0; i < measured.Count; i++)
                {
                    if (measured[i].Bar <= from.Bar || measured[i].Bar >= to.Bar)
                        continue;
                    var even = l0 + (l1 - l0) * (Seconds(measured[i].Bar) - t0) / (t1 - t0);
                    var off = Math.Abs(lags[i] - even);
                    if (off > worst)
                        (worst, worstIndex, worstGap) = (off, i, k);
                }
            }
            if (worst <= tolerance)
                break;
            var bar = measured[worstIndex].Bar;
            pins.Insert(worstGap, new BackingAnchor(bar, Math.Round((lags[worstIndex] + Seconds(bar)) * 1000, 1)));
        }
        return pins;
    }
}

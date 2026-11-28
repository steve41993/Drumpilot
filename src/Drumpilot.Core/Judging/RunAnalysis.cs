using Drumpilot.Core.Music;

namespace Drumpilot.Core.Judging;

/// <summary>The mean offset of the hits of one played bar, in the order they were played (#58: "offset over the session").</summary>
/// <param name="Round">0 for the first pass through the music; counts up each time the played bars jump back (a loop round).</param>
public sealed record DriftPoint(int Index, int Bar, int Round, double MeanMs);

/// <summary>How a written bar went in a run (#58: worst bars).</summary>
public sealed record BarResult(int Bar, int Notes, int Perfect, int Early, int Late, int Missed, int Wrong)
{
    /// <summary>The timing score of the bar (docs/judging.md#accuracy-and-score-summary), 0–100.</summary>
    public double Score => Notes == 0 ? 0 : Math.Max(0, (Perfect * 100.0 + (Early + Late) * 50.0 - Wrong * 25.0) / Notes);
}

/// <summary>Where a note sits in its bar: the beat (1-based) and the part of the beat after it (0 = on the beat, 0.5 = the "and").</summary>
public sealed record BeatPosition(int Beat, double Fraction);

public enum InsightKind
{
    /// <summary>A group plays a position of the bar early or late on average.</summary>
    Timing,

    /// <summary>A group misses a position of the bar again and again.</summary>
    Missed,

    /// <summary>The run drifts earlier or later from its start to its end.</summary>
    Drift,
}

/// <summary>A finding of the run (#58, mockup 04 "Insights"); the summary words it.</summary>
/// <param name="Value">Timing: the mean offset in ms; Missed: how often; Drift: the change in ms from start to end.</param>
public sealed record Insight(InsightKind Kind, InstrumentGroup? Group, BeatPosition? Position, double Value, int Count)
{
    /// <summary>How much it matters, to put the strongest first.</summary>
    public double Weight { get; init; }
}

/// <summary>
/// Summary v2 (#58): what a run's judgements say beyond the counts. The offset over the run (per played bar), the bars that went
/// worst, and insights: a group that rushes or drags on one position of the bar, a position missed again and again, a drift.
/// </summary>
public static class RunAnalysis
{
    /// <summary>A position needs this many hits (or misses) before it is an insight.</summary>
    public const int MinCount = 3;

    /// <summary>A mean offset from here on is worth a word (the same as the summary's highlighted groups).</summary>
    public const double NotableMs = 10;

    /// <summary>A drift from start to end from here on is worth a word.</summary>
    public const double NotableDriftMs = 8;

    /// <summary>A bar from this score on is not among the worst.</summary>
    public const double GoodBarScore = 95;

    private static double? OffsetOf(Judgement j) => j.IsHit ? j.OffsetMs : null;

    /// <summary>The mean offset per played bar in the order played; a new point whenever the bar changes.</summary>
    public static IReadOnlyList<DriftPoint> Drift(IReadOnlyList<Judgement> judgements)
    {
        var points = new List<DriftPoint>();
        var hits = judgements.Where(j => OffsetOf(j) is not null && j.Note is not null && j.Hit is not null).OrderBy(j => j.Hit!.TimeMs).ToList();
        var round = 0;
        int? lastBar = null;
        var current = new List<double>();
        void Flush()
        {
            if (current.Count > 0 && lastBar is { } bar)
                points.Add(new DriftPoint(points.Count, bar, round, current.Average()));
            current.Clear();
        }
        foreach (var j in hits)
        {
            var bar = j.Note!.Bar;
            if (bar != lastBar)
            {
                Flush();
                if (lastBar is { } previous && bar < previous)
                    round++; // the played bars jumped back: the next round of a loop
                lastBar = bar;
            }
            current.Add(OffsetOf(j)!.Value);
        }
        Flush();
        return points;
    }

    /// <summary>How far the run drifted from its start to its end: the change of a straight line through the drift points, in ms.</summary>
    public static double? DriftChange(IReadOnlyList<DriftPoint> points)
    {
        if (points.Count < 4)
            return null;
        var n = points.Count;
        var meanX = (n - 1) / 2.0;
        var meanY = points.Average(p => p.MeanMs);
        var sxx = points.Sum(p => (p.Index - meanX) * (p.Index - meanX));
        var sxy = points.Sum(p => (p.Index - meanX) * (p.MeanMs - meanY));
        return sxx == 0 ? null : sxy / sxx * (n - 1);
    }

    /// <summary>The written bars of the run, worst first, without the good ones (score ≥ <see cref="GoodBarScore"/>).</summary>
    /// <param name="bars">The written bar of each judgement (from where it was in the song); null when unknown.</param>
    public static IReadOnlyList<BarResult> WorstBars(IReadOnlyList<Judgement> judgements, IReadOnlyList<int?> bars, int max = 3)
    {
        var results = new Dictionary<int, int[]>();
        for (var i = 0; i < judgements.Count && i < bars.Count; i++)
        {
            if (bars[i] is not { } bar || judgements[i].Rating is not (Rating.Perfect or Rating.Early or Rating.Late or Rating.Missed or Rating.Wrong))
                continue;
            if (!results.TryGetValue(bar, out var counts))
                results[bar] = counts = new int[5];
            counts[(int)judgements[i].Rating]++;
        }
        return results.Select(r => new BarResult(r.Key, r.Value[0] + r.Value[1] + r.Value[2] + r.Value[3], r.Value[0], r.Value[1], r.Value[2], r.Value[3], r.Value[4]))
            .Where(b => b.Notes > 0 && b.Score < GoodBarScore)
            .OrderBy(b => b.Score).ThenByDescending(b => b.Missed + b.Wrong).ThenBy(b => b.Bar)
            .Take(max).ToList();
    }

    /// <summary>The position of a note in its bar.</summary>
    public static BeatPosition PositionOf(TimedNote note, Song song)
    {
        var written = note.Measure.WrittenIndex;
        var signature = written < song.Measures.Count ? song.Measures[written].TimeSignature : TimeSignature.FourFour;
        var beat = note.Note.Offset / signature.TicksPerBeat;
        var rest = note.Note.Offset % signature.TicksPerBeat;
        return new BeatPosition((int)beat + 1, (double)rest / signature.TicksPerBeat);
    }

    /// <summary>The findings of a run, strongest first: timing per group and position, positions missed often, the drift.</summary>
    public static IReadOnlyList<Insight> Insights(IReadOnlyList<Judgement> judgements, Song song, int max = 3)
    {
        var insights = new List<Insight>();
        var notes = judgements.Where(j => j.IsNoteRating && j.Note?.Source is not null).ToList();
        foreach (var g in notes.GroupBy(j => (Group: j.Note!.Instrument.Group(), Position: PositionOf(j.Note.Source!, song))))
        {
            var offsets = g.Select(OffsetOf).OfType<double>().ToList();
            if (offsets.Count >= MinCount && Math.Abs(offsets.Average()) >= NotableMs)
                insights.Add(new Insight(InsightKind.Timing, g.Key.Group, g.Key.Position, offsets.Average(), offsets.Count)
                    { Weight = Math.Abs(offsets.Average()) / NotableMs * Math.Min(1, offsets.Count / 6.0) });
            var missed = g.Count(j => j.Rating == Rating.Missed);
            if (missed >= MinCount && missed * 4 >= g.Count())
                insights.Add(new Insight(InsightKind.Missed, g.Key.Group, g.Key.Position, missed, missed) { Weight = 1.0 * missed / g.Count() * 3 });
        }
        // A rushing hi-hat on every 8th is one finding, not one per 8th: keep the strongest per group and kind.
        var kept = insights.GroupBy(i => (i.Kind, i.Group)).Select(g => g.MaxBy(i => i.Weight)!).ToList();
        if (DriftChange(Drift(judgements)) is { } change && Math.Abs(change) >= NotableDriftMs)
            kept.Add(new Insight(InsightKind.Drift, null, null, change, 0) { Weight = Math.Abs(change) / NotableDriftMs });
        return kept.OrderByDescending(i => i.Weight).Take(max).ToList();
    }
}

namespace Drumpilot.Data;

/// <summary>One day of the statistics chart (#60): minutes played, accuracy (null without notes), mean offset (null without hits).</summary>
public sealed record DayPoint(DateOnly Day, double Minutes, double? Accuracy, double? MeanOffsetMs);

/// <summary>The totals of a period (#60): practice time, days practised, runs, accuracy over all notes, mean offset over all hits.</summary>
public sealed record PeriodTotals(double Seconds, int Days, int Runs, double? Accuracy, double? MeanOffsetMs);

/// <summary>
/// The numbers of the statistics page (#60, mockup 11) from the stored runs (#57) and the best clean tempo history. Days are local
/// calendar days of a run's end, as the practice days of the history.
/// </summary>
public static class PracticeStatistics
{
    public static DateOnly DayOf(PracticeRun run) => DateOnly.FromDateTime(run.EndedAt.LocalDateTime);

    private static int Hits(PracticeRun r) => r.Perfect + r.Early + r.Late;

    /// <summary>The runs that ended on the days from <paramref name="from"/> to <paramref name="to"/> (both included).</summary>
    public static IEnumerable<PracticeRun> Between(IEnumerable<PracticeRun> runs, DateOnly from, DateOnly to) =>
        runs.Where(r => DayOf(r) >= from && DayOf(r) <= to);

    /// <summary>Accuracy over all notes and the mean offset over all hits (each run's mean weighted by its hits).</summary>
    public static PeriodTotals Totals(IEnumerable<PracticeRun> runs)
    {
        var list = runs.ToList();
        var notes = list.Sum(r => r.Notes);
        var hits = list.Where(r => r.MeanOffsetMs is not null).Sum(Hits);
        return new PeriodTotals(
            list.Sum(r => Math.Max(0, (r.EndedAt - r.StartedAt).TotalSeconds)),
            list.Select(DayOf).Distinct().Count(),
            list.Count,
            notes == 0 ? null : (double)list.Sum(Hits) / notes,
            hits == 0 ? null : list.Where(r => r.MeanOffsetMs is not null).Sum(r => r.MeanOffsetMs!.Value * Hits(r)) / hits);
    }

    /// <summary>Every day from <paramref name="from"/> to <paramref name="to"/>, also those without practice.</summary>
    public static IReadOnlyList<DayPoint> Days(IEnumerable<PracticeRun> runs, DateOnly from, DateOnly to)
    {
        var byDay = Between(runs, from, to).GroupBy(DayOf).ToDictionary(g => g.Key, g => Totals(g));
        var days = new List<DayPoint>();
        for (var day = from; day <= to; day = day.AddDays(1))
            days.Add(byDay.TryGetValue(day, out var t) ? new DayPoint(day, t.Seconds / 60, t.Accuracy, t.MeanOffsetMs) : new DayPoint(day, 0, null, null));
        return days;
    }

    /// <summary>The best clean tempo at a moment: the last one reached before it; null before the first.</summary>
    public static double? BestAt(IEnumerable<CleanTempo> history, DateTimeOffset at) =>
        history.Where(c => c.At <= at).OrderBy(c => c.At).LastOrDefault()?.Bpm;
}

/// <summary>Days in a row with practice (#61): the current streak (ending today, or yesterday while today is still open) and the best.</summary>
public sealed record Streak(int Current, int Best)
{
    public static Streak Of(IEnumerable<DateOnly> practised, DateOnly today)
    {
        var days = practised.Where(d => d <= today).Distinct().Order().ToList();
        var (best, run) = (0, 0);
        for (var i = 0; i < days.Count; i++)
        {
            run = i > 0 && days[i - 1].AddDays(1) == days[i] ? run + 1 : 1;
            best = Math.Max(best, run);
        }
        var last = days.Count == 0 ? (DateOnly?)null : days[^1];
        var current = last is { } l && l >= today.AddDays(-1) ? run : 0;
        return new Streak(current, best);
    }
}

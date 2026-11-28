using Drumpilot.Core.Music;

namespace Drumpilot.Core.Judging;

/// <summary>
/// How much louder an accent and how much softer a ghost note must be than the normal hits around it (docs/judging.md#dynamics-m6):
/// accent ≥ reference × (1 + <see cref="AccentContrast"/>), ghost ≤ reference × (1 − <see cref="GhostContrast"/>).
/// </summary>
public sealed record DynamicsSettings(double AccentContrast = 0.25, double GhostContrast = 0.40)
{
    public static DynamicsSettings Default { get; } = new();

    /// <summary>Below this coefficient of variation (SD / mean) the normal hits of a group count as even (mockup 04).</summary>
    public const double EvenSpread = 0.15;
}

/// <summary>
/// The dynamics of one hit note (#49): its velocity against the <see cref="Reference"/> (the median velocity of the normal hits of
/// its instrument group within ±1 bar), the dynamic that makes (<see cref="Played"/>) and the notated one.
/// </summary>
public sealed record DynamicsJudgement(ExpectedNote Note, int Velocity, double Reference, Dynamic Played)
{
    public Dynamic Notated => Note.Dynamic;

    public bool IsCorrect => Played == Notated;

    /// <summary>Velocity / reference − 1: +0.25 is 25 % louder than the normal hits around it.</summary>
    public double Contrast => Velocity / Reference - 1;
}

/// <summary>A run's dynamics (#49): the score and how far the accents and ghosts stood out, per instrument group how even the normal hits were.</summary>
public sealed record DynamicsSummary(int Judged, int Correct, double? AccentContrast, double? GhostContrast,
    IReadOnlyDictionary<InstrumentGroup, double> Spread)
{
    /// <summary>The dynamics score: the share of the judged notes played with the notated dynamic, 0–100; null without any.</summary>
    public double? Score => Judged == 0 ? null : 100.0 * Correct / Judged;

    /// <summary>The run has accents or ghost notes (otherwise the score only says that normal notes stayed normal).</summary>
    public bool HasContrast => AccentContrast is not null || GhostContrast is not null;

    public static DynamicsSummary Empty { get; } = new(0, 0, null, null, new Dictionary<InstrumentGroup, double>());
}

/// <summary>
/// Dynamics judging by relative contrast (#49, docs/judging.md#dynamics-m6). Absolute velocities differ between pads and modules, so a
/// hit is compared with the normal hits of its instrument group around it (the velocities are already normalised per pad by the mapping
/// profile). It is a separate score dimension: the timing ratings do not change.
/// </summary>
public static class Dynamics
{
    /// <summary>The dynamic a velocity makes against a reference.</summary>
    public static Dynamic Classify(int velocity, double reference, DynamicsSettings? settings = null)
    {
        var s = settings ?? DynamicsSettings.Default;
        return velocity >= reference * (1 + s.AccentContrast) ? Dynamic.Accent
            : velocity <= reference * (1 - s.GhostContrast) ? Dynamic.Ghost
            : Dynamic.Normal;
    }

    /// <summary>
    /// Every hit note (Perfect, Early, Late) that has normal hits of its group within ±1 bar, in the order given. Notes without such a
    /// reference (only accents around, or nothing played) cannot be judged and are left out.
    /// </summary>
    public static IReadOnlyList<DynamicsJudgement> Judge(IEnumerable<Judgement> judgements, DynamicsSettings? settings = null)
    {
        var hits = Hits(judgements).ToList();
        var normals = Normals(hits);
        var results = new List<DynamicsJudgement>();
        foreach (var (note, hit) in hits)
            if (Reference(normals, note) is { } reference)
                results.Add(new DynamicsJudgement(note, hit.Velocity, reference, Classify(hit.Velocity, reference, settings)));
        return results;
    }

    /// <summary>The dynamics of one judged note against the hits judged so far (live, #49); null if it was not hit or has no reference.</summary>
    public static DynamicsJudgement? JudgeOne(Judgement judgement, IEnumerable<Judgement> judgements, DynamicsSettings? settings = null)
    {
        if (judgement is not { IsHit: true, Note: { } note, Hit: { } hit })
            return null;
        return Reference(Normals(Hits(judgements)), note) is { } reference
            ? new DynamicsJudgement(note, hit.Velocity, reference, Classify(hit.Velocity, reference, settings))
            : null;
    }

    /// <summary>The score, the mean contrast of the accents and of the ghosts, and the spread of the normal hits per group.</summary>
    public static DynamicsSummary Summarize(IReadOnlyList<DynamicsJudgement> results)
    {
        if (results.Count == 0)
            return DynamicsSummary.Empty;
        double? Mean(Dynamic dynamic)
        {
            var contrasts = results.Where(r => r.Notated == dynamic).Select(r => r.Contrast).ToList();
            return contrasts.Count == 0 ? null : contrasts.Average();
        }
        var spread = results.Where(r => r.Notated == Dynamic.Normal).GroupBy(r => r.Note.Instrument.Group())
            .Where(g => g.Count() > 1)
            .ToDictionary(g => g.Key, g => SpreadOf(g.Select(r => (double)r.Velocity).ToList()));
        return new DynamicsSummary(results.Count, results.Count(r => r.IsCorrect), Mean(Dynamic.Accent), Mean(Dynamic.Ghost), spread);
    }

    private static IEnumerable<(ExpectedNote Note, PlayedHit Hit)> Hits(IEnumerable<Judgement> judgements) =>
        judgements.Where(j => j is { IsHit: true, Note: not null, Hit: not null }).Select(j => (j.Note!, j.Hit!));

    private static Dictionary<InstrumentGroup, List<(int Bar, int Velocity)>> Normals(IEnumerable<(ExpectedNote Note, PlayedHit Hit)> hits) =>
        hits.Where(h => h.Note.Dynamic == Dynamic.Normal).GroupBy(h => h.Note.Instrument.Group())
            .ToDictionary(g => g.Key, g => g.Select(h => (h.Note.Bar, h.Hit.Velocity)).ToList());

    // The median velocity of the normal hits of the note's group within ±1 bar; null if there are none.
    private static double? Reference(Dictionary<InstrumentGroup, List<(int Bar, int Velocity)>> normals, ExpectedNote note)
    {
        if (!normals.TryGetValue(note.Instrument.Group(), out var group))
            return null;
        var near = group.Where(n => Math.Abs(n.Bar - note.Bar) <= 1).Select(n => n.Velocity).Order().ToList();
        if (near.Count == 0)
            return null;
        return near.Count % 2 == 1 ? near[near.Count / 2] : (near[near.Count / 2 - 1] + near[near.Count / 2]) / 2.0;
    }

    // Coefficient of variation (sample SD / mean).
    private static double SpreadOf(List<double> velocities)
    {
        var mean = velocities.Average();
        var sd = Math.Sqrt(velocities.Sum(v => (v - mean) * (v - mean)) / (velocities.Count - 1));
        return mean > 0 ? sd / mean : 0;
    }
}

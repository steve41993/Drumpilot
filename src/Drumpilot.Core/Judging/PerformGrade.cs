namespace Drumpilot.Core.Judging;

/// <summary>The overall grade of a Perform run (#40), worst to best; courses need at least <see cref="A"/> (M7).</summary>
public enum PerformGrade
{
    F,
    D,
    C,
    B,
    A,
    S,
}

/// <summary>
/// The result of a Perform run (#51, docs/judging.md#perform-grade): the detail scores (0–100; null when the song has nothing to judge
/// for them), the overall score weighted from them and its grade.
/// </summary>
public sealed record PerformResult(double Timing, double? Dynamics, double? Consistency, double? Ornaments, double Overall, PerformGrade Grade);

/// <summary>
/// Grades a Perform run (docs/judging.md#perform-grade). The overall score weighs timing 70 %, dynamics 15 %, consistency 10 % and
/// ornaments 5 % (#51, owner); parts a song does not have drop out and the others are rescaled. Grade: S from 90 without a missed
/// note, A from 80, B from 70, C from 60, D from 50, otherwise F (#40, kept by the owner for #51). To be tuned with real playing.
/// </summary>
public static class PerformGrades
{
    public const double TimingWeight = 0.70;
    public const double DynamicsWeight = 0.15;
    public const double ConsistencyWeight = 0.10;
    public const double OrnamentsWeight = 0.05;

    /// <summary>Velocity spread (SD / mean of a group's normal hits) at or below which consistency scores 100, and from which 0.</summary>
    public const double SteadySpread = 0.10;

    public const double UnsteadySpread = 0.40;

    /// <summary>The grade from the timing score alone (before #51).</summary>
    public static PerformGrade Of(JudgingTally tally) => Of(tally.Score ?? 0, tally.Missed);

    /// <summary>
    /// The full result: timing score; dynamics score only when the song has accents or ghost notes; consistency from the velocity
    /// spread of the normal hits per instrument group; ornament score when it has ornaments.
    /// </summary>
    public static PerformResult Result(JudgingTally tally, DynamicsSummary dynamics)
    {
        var timing = tally.Score ?? 0;
        var dynamicsScore = dynamics.HasContrast ? dynamics.Score : null;
        var consistency = Consistency(dynamics.Spread);
        var ornaments = tally.OrnamentScore;
        var parts = new List<(double Score, double Weight)> { (timing, TimingWeight) };
        if (dynamicsScore is { } d)
            parts.Add((d, DynamicsWeight));
        if (consistency is { } c)
            parts.Add((c, ConsistencyWeight));
        if (ornaments is { } o)
            parts.Add((o, OrnamentsWeight));
        var overall = parts.Sum(p => p.Score * p.Weight) / parts.Sum(p => p.Weight);
        return new PerformResult(timing, dynamicsScore, consistency, ornaments, overall, Of(overall, tally.Missed));
    }

    /// <summary>Consistency 0–100: the mean over the groups, 100 for a spread up to 10 %, 0 from 40 %, linear between; null without groups.</summary>
    public static double? Consistency(IReadOnlyDictionary<Drumpilot.Core.Music.InstrumentGroup, double> spread) =>
        spread.Count == 0 ? null
            : spread.Values.Average(s => 100 * Math.Clamp((UnsteadySpread - s) / (UnsteadySpread - SteadySpread), 0, 1));

    public static PerformGrade Of(double score, int missed) => score switch
    {
        >= 90 when missed == 0 => PerformGrade.S,
        >= 80 => PerformGrade.A,
        >= 70 => PerformGrade.B,
        >= 60 => PerformGrade.C,
        >= 50 => PerformGrade.D,
        _ => PerformGrade.F,
    };
}

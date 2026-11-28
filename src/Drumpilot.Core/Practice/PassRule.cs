using Drumpilot.Core.Judging;

namespace Drumpilot.Core.Practice;

/// <summary>
/// The pass rule of a technique exercise (docs/judging.md#pass-rule-technique-m7, #52): a tempo is reached when <see cref="Runs"/>
/// runs in a row at it have at least <see cref="MinAccuracy"/> accuracy and at most <see cref="MaxMissed"/> missed notes. Every
/// parameter is configurable per exercise; the defaults are 3 runs, 90 %, none missed.
/// </summary>
public sealed record PassRule(int Runs = 3, double MinAccuracy = 0.9, int MaxMissed = 0)
{
    public static PassRule Default { get; } = new();

    /// <summary>A run that counts towards the rule.</summary>
    public bool Passes(JudgingTally run) => run.Notes > 0 && run.Missed <= MaxMissed && run.Accuracy >= MinAccuracy - 1e-9;
}

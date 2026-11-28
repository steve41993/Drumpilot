using Drumpilot.Core.Judging;

namespace Drumpilot.Core.Practice;

/// <summary>
/// Counts the runs in a row at one tempo that pass an exercise's <see cref="PassRule"/> (#53, docs/judging.md#pass-rule-technique-m7):
/// another tempo starts the count again, a run that fails sets it back to 0. The tempo is reached once <see cref="PassRule.Runs"/> runs
/// in a row passed (it stays reached while more clean runs follow).
/// </summary>
public sealed class PassTracker(PassRule rule)
{
    public PassRule Rule { get; } = rule;

    /// <summary>The tempo of the runs counted, null before the first.</summary>
    public int? Bpm { get; private set; }

    /// <summary>Passing runs in a row at <see cref="Bpm"/>.</summary>
    public int CleanInARow { get; private set; }

    /// <summary>The rule holds at <see cref="Bpm"/>.</summary>
    public bool Reached => CleanInARow >= Rule.Runs;

    /// <summary>A complete run at <paramref name="bpm"/>; returns true when it is the one that makes the rule hold.</summary>
    public bool Add(JudgingTally run, int bpm)
    {
        if (Bpm != bpm)
            (Bpm, CleanInARow) = (bpm, 0);
        CleanInARow = Rule.Passes(run) ? CleanInARow + 1 : 0;
        return CleanInARow == Rule.Runs;
    }
}

using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Core.Practice;

namespace Drumpilot.Core.Tests;

/// <summary>#53: runs in a row at one tempo that pass the rule.</summary>
public class PassTrackerTests
{
    private static JudgingTally Run(bool clean)
    {
        var tally = new JudgingTally();
        tally.Add(new Judgement(clean ? Rating.Perfect : Rating.Missed, new ExpectedNote(0, 0, DrumInstrument.Snare), null, clean ? 0 : null));
        return tally;
    }

    [Fact]
    public void Three_clean_runs_in_a_row_reach_the_tempo()
    {
        var tracker = new PassTracker(PassRule.Default);
        tracker.Add(Run(true), 80).ShouldBeFalse();
        tracker.Add(Run(false), 80).ShouldBeFalse(); // back to 0
        tracker.Add(Run(true), 80).ShouldBeFalse();
        tracker.Add(Run(true), 80).ShouldBeFalse();
        (tracker.CleanInARow, tracker.Reached).ShouldBe((2, false));
        tracker.Add(Run(true), 80).ShouldBeTrue();
        tracker.Reached.ShouldBeTrue();
        tracker.Add(Run(true), 80).ShouldBeFalse(); // reached already: only the third says so
        tracker.Reached.ShouldBeTrue();
    }

    [Fact]
    public void Another_tempo_starts_the_count_again()
    {
        var tracker = new PassTracker(new PassRule(Runs: 2));
        tracker.Add(Run(true), 80);
        tracker.Add(Run(true), 84).ShouldBeFalse();
        (tracker.Bpm, tracker.CleanInARow).ShouldBe((84, 1));
        tracker.Add(Run(true), 84).ShouldBeTrue();
    }
}

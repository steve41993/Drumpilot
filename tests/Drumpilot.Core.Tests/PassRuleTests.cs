using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Core.Practice;

namespace Drumpilot.Core.Tests;

/// <summary>#52: the pass rule of a technique exercise.</summary>
public class PassRuleTests
{
    private static JudgingTally Run(int hit, int missed)
    {
        var tally = new JudgingTally();
        for (var i = 0; i < hit; i++)
            tally.Add(new Judgement(Rating.Early, new ExpectedNote(i, 0, DrumInstrument.Snare), null, -40));
        for (var i = 0; i < missed; i++)
            tally.Add(new Judgement(Rating.Missed, new ExpectedNote(100 + i, 0, DrumInstrument.Snare), null, null));
        return tally;
    }

    [Fact]
    public void The_default_needs_90_percent_and_no_miss()
    {
        PassRule.Default.ShouldBe(new PassRule(3, 0.9, 0));
        PassRule.Default.Passes(Run(10, 0)).ShouldBeTrue(); // Early counts for accuracy
        PassRule.Default.Passes(Run(19, 1)).ShouldBeFalse(); // 95 %, but a miss
        PassRule.Default.Passes(new JudgingTally()).ShouldBeFalse();
    }

    [Fact]
    public void Every_parameter_is_configurable()
    {
        var rule = new PassRule(5, 0.8, 2);
        rule.Passes(Run(8, 2)).ShouldBeTrue(); // 80 %, two missed
        rule.Passes(Run(9, 3)).ShouldBeFalse();
    }
}

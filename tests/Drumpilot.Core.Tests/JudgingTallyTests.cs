using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#131: what a clean loop round is (the tempo trainer counts them).</summary>
public class JudgingTallyTests
{
    private static JudgingTally Tally(int perfect, int early = 0, int late = 0, int missed = 0, int wrong = 0)
    {
        var tally = new JudgingTally();
        var id = 0;
        void Add(Rating rating, int count, double? offset)
        {
            for (var i = 0; i < count; i++, id++)
            {
                var note = new ExpectedNote(id, id * 250, DrumInstrument.Snare);
                tally.Add(rating == Rating.Wrong
                    ? new Judgement(rating, null, new PlayedHit(id * 250, DrumInstrument.Tom1), null)
                    : new Judgement(rating, note, offset is null ? null : new PlayedHit(id * 250 + offset.Value, DrumInstrument.Snare), offset));
            }
        }
        Add(Rating.Perfect, perfect, 0);
        Add(Rating.Early, early, -45);
        Add(Rating.Late, late, 45);
        Add(Rating.Missed, missed, null);
        Add(Rating.Wrong, wrong, null);
        return tally;
    }

    [Fact]
    public void A_clean_round_has_no_miss_no_wrong_hit_and_at_least_80_percent_perfect()
    {
        Tally(perfect: 8, early: 1, late: 1).IsCleanRound().ShouldBeTrue(); // exactly 80 %
        Tally(perfect: 7, early: 2, late: 1).IsCleanRound().ShouldBeFalse(); // every note hit, but 70 % Perfect
        Tally(perfect: 9, missed: 1).IsCleanRound().ShouldBeFalse();
        Tally(perfect: 10, wrong: 1).IsCleanRound().ShouldBeFalse(); // a wrong pad on the way
        Tally(perfect: 10).IsCleanRound().ShouldBeTrue();
        new JudgingTally().IsCleanRound().ShouldBeFalse(); // no notes
    }

    [Fact]
    public void The_perfect_share_is_configurable()
    {
        var round = Tally(perfect: 6, early: 2, late: 2);
        round.PerfectShare.ShouldBe(0.6);
        round.IsCleanRound().ShouldBeFalse();
        round.IsCleanRound(0.6).ShouldBeTrue();
        Tally(perfect: 0, early: 5).IsCleanRound(0).ShouldBeTrue(); // 0 %: only misses and wrong hits count
    }
}

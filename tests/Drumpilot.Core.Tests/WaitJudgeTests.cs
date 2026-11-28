using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#43: wait mode judges the pads of each chord, not the time.</summary>
public class WaitJudgeTests
{
    [Fact]
    public void A_chord_waits_for_all_its_pads_in_any_order_and_wrong_pads_count_as_wrong()
    {
        var judge = new WaitJudge([new ExpectedNote(0, 0, DrumInstrument.HiHat, Tick: 0), new ExpectedNote(1, 0, DrumInstrument.Kick, Tick: 0),
            new ExpectedNote(2, 250, DrumInstrument.Snare, Tick: 480)], Strictness.Lenient);
        judge.Current!.Count.ShouldBe(2);
        judge.Hit(new PlayedHit(5000, DrumInstrument.Kick)).Rating.ShouldBe(Rating.Perfect); // whenever
        var wrong = judge.Hit(new PlayedHit(5100, DrumInstrument.Snare));
        (wrong.Rating, wrong.Reason).ShouldBe((Rating.Wrong, JudgementReason.WrongPad)); // the snare comes next, not now
        judge.Hit(new PlayedHit(5200, DrumInstrument.Kick)).Rating.ShouldBe(Rating.Wrong); // already hit
        judge.Open.ShouldHaveSingleItem().Instrument.ShouldBe(DrumInstrument.HiHat);
        judge.Hit(new PlayedHit(5300, DrumInstrument.HiHat)).Note!.Id.ShouldBe(0);
        judge.Current!.ShouldHaveSingleItem().Id.ShouldBe(2); // on to the next chord
        judge.Hit(new PlayedHit(9000, DrumInstrument.Snare)).Rating.ShouldBe(Rating.Perfect);
        judge.IsComplete.ShouldBeTrue();
        judge.Hit(new PlayedHit(9100, DrumInstrument.Snare)).Reason.ShouldBe(JudgementReason.Extra);
    }

    [Fact]
    public void Strict_wants_the_exact_zone()
    {
        var judge = new WaitJudge([new ExpectedNote(0, 0, DrumInstrument.Snare, Zone.Rim, Tick: 0)], Strictness.Strict);
        judge.Hit(new PlayedHit(0, DrumInstrument.Snare)).Rating.ShouldBe(Rating.Wrong);
        judge.Hit(new PlayedHit(0, DrumInstrument.Snare, Zone.Rim)).Rating.ShouldBe(Rating.Perfect);
    }
}

using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Core.Practice;

namespace Drumpilot.Core.Tests;

/// <summary>#44: which bars and beats the gap click silences.</summary>
public class GapClickTests
{
    private static IEnumerable<bool> Bars(GapClick gap, int count) => Enumerable.Range(0, count).Select(gap.IsSilent);

    [Fact]
    public void A_pattern_repeats_bars_on_and_off()
    {
        Bars(new GapClick(new GapClickSettings(GapClickMode.Pattern, BarsOn: 2, BarsOff: 1)), 6).ShouldBe([false, false, true, false, false, true]);
    }

    [Fact]
    public void Random_keeps_the_first_bar_and_silences_about_the_share()
    {
        var gap = new GapClick(new GapClickSettings(GapClickMode.Random, RandomPercent: 30), new Random(7));
        var bars = Bars(gap, 1000).ToList();
        bars[0].ShouldBeFalse();
        bars.Count(b => b).ShouldBeInRange(250, 350);
    }

    [Fact]
    public void Progressive_silences_more_bars_while_the_silent_ones_stay_on_time()
    {
        var gap = new GapClick(new GapClickSettings(GapClickMode.Progressive));
        Bars(gap, 4).ShouldBe([false, false, false, true]);
        gap.CycleDone(Tally(offset: 8), JudgingSettings.Normal); // within Perfect
        Bars(gap, 4).ShouldBe([false, false, true, true]);
        gap.CycleDone(Tally(offset: 50), JudgingSettings.Normal); // between Perfect (±40) and the hit window (±65): stays
        gap.Level.ShouldBe(2);
        gap.CycleDone(Tally(offset: 0, missed: true), JudgingSettings.Normal);
        gap.Level.ShouldBe(1);
        gap.CycleDone(Tally(offset: 0, missed: true), JudgingSettings.Normal);
        gap.Level.ShouldBe(1); // at least one silent bar
    }

    [Fact]
    public void Beats_mask_the_clicks()
    {
        new GapClick(new GapClickSettings(GapClickMode.Beats, Beats: GapBeats.TwoAndFour)).BeatMask.ShouldBe(unchecked((int)0xAAAAAAAA));
        new GapClick(new GapClickSettings(GapClickMode.Beats, Beats: GapBeats.One)).BeatMask.ShouldBe(1);
        new GapClick(new GapClickSettings(GapClickMode.Pattern)).BeatMask.ShouldBe(0);
    }

    private static JudgingTally Tally(double offset, bool missed = false)
    {
        var tally = new JudgingTally();
        var note = new ExpectedNote(0, 1000, DrumInstrument.Snare);
        tally.Add(new Judgement(Rating.Perfect, note, new PlayedHit(1000 + offset, DrumInstrument.Snare), offset));
        if (missed)
            tally.Add(new Judgement(Rating.Missed, note, null, null, JudgementReason.NotPlayed));
        return tally;
    }
}

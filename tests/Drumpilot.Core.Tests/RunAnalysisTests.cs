using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#58: drift over the run, worst bars and insights.</summary>
public class RunAnalysisTests
{
    private static readonly Song Groove = new() { Metadata = new SongMetadata("Groove"), Measures = [SampleSongs.Groove(), SampleSongs.Groove()] };
    private static readonly Timeline Timeline = new(Groove);

    // The timeline's notes in play order, judged one after another: offsets[i] for note i (null = missed).
    private static List<Judgement> Judge(Func<TimedNote, int, double?> offset)
    {
        var notes = ExpectedNote.From(Timeline, Timeline.TempoMap, 0);
        return notes.Select((n, i) => offset(n.Source!, i) is { } o
            ? new Judgement(Math.Abs(o) <= 30 ? Rating.Perfect : o < 0 ? Rating.Early : Rating.Late, n, new PlayedHit(n.TimeMs + o, n.Instrument), o)
            : new Judgement(Rating.Missed, n, null, null, JudgementReason.NotPlayed)).ToList();
    }

    [Fact]
    public void The_drift_has_a_point_per_played_bar_and_a_trend()
    {
        // Bar 1 on time, bar 2 15 ms early.
        var run = Judge((n, _) => n.Measure.WrittenIndex == 0 ? 0 : -15);
        var drift = RunAnalysis.Drift(run);
        drift.Select(p => (p.Bar, p.Round, p.MeanMs)).ShouldBe([(0, 0, 0.0), (1, 0, -15.0)]);
        RunAnalysis.DriftChange(drift).ShouldBeNull(); // too few bars for a trend

        var points = Enumerable.Range(0, 8).Select(i => new DriftPoint(i, i % 2, i / 2, -2.0 * i)).ToList();
        RunAnalysis.DriftChange(points)!.Value.ShouldBe(-14, 0.001);
    }

    [Fact]
    public void A_loop_round_starts_where_the_bars_jump_back()
    {
        var notes = ExpectedNote.From(Timeline, Timeline.TempoMap, 0);
        var loopMs = Timeline.TempoMap.ToSeconds(Timeline.Measures[^1].StartTick + Groove.Measures[1].TimeSignature.TicksPerMeasure) * 1000;
        var run = notes.Concat(notes.Select(n => n with { TimeMs = n.TimeMs + loopMs }))
            .Select(n => new Judgement(Rating.Perfect, n, new PlayedHit(n.TimeMs, n.Instrument), 0)).ToList();
        RunAnalysis.Drift(run).Select(p => (p.Bar, p.Round)).ShouldBe([(0, 0), (1, 0), (0, 1), (1, 1)]);
    }

    [Fact]
    public void Worst_bars_come_first_and_good_bars_are_left_out()
    {
        // Bar 2: every other note missed; bar 1 clean.
        var run = Judge((n, i) => n.Measure.WrittenIndex == 1 && i % 2 == 0 ? null : 0);
        var bars = run.Select(j => (int?)j.Note!.Source!.Measure.WrittenIndex).ToList();
        run.Add(new Judgement(Rating.Wrong, null, new PlayedHit(0, DrumInstrument.Crash1), null, JudgementReason.Extra));
        bars.Add(0);
        var worst = RunAnalysis.WorstBars(run, bars);
        worst.Select(b => b.Bar).ShouldBe([1]); // bar 1 with one extra hit still scores 98
        worst[0].Missed.ShouldBeInRange(worst[0].Notes / 2, (worst[0].Notes + 1) / 2); // every other note
        worst[0].Score.ShouldBe(100.0 * (worst[0].Notes - worst[0].Missed) / worst[0].Notes);
        RunAnalysis.WorstBars(run, bars, max: 1).Count.ShouldBe(1);
        RunAnalysis.WorstBars(Judge((_, _) => 0), Judge((_, _) => 0).Select(j => (int?)j.Note!.Source!.Measure.WrittenIndex).ToList()).ShouldBeEmpty();
    }

    [Fact]
    public void The_snare_rushing_on_beat_4_and_a_missed_kick_are_insights()
    {
        // The groove's snare is on 2 and 4; on 4 it comes 15 ms early. The kick on the "and" of 3 is never played.
        var run = Judge((n, _) =>
        {
            var p = RunAnalysis.PositionOf(n, Groove);
            return n.Note.Instrument == DrumInstrument.Snare && p.Beat == 4 ? -15
                : n.Note.Instrument == DrumInstrument.Kick && p == new BeatPosition(3, 0.5) ? null
                : 0;
        });
        var insights = RunAnalysis.Insights(run.Concat(run).ToList(), Groove);
        insights.ShouldContain(i => i.Kind == InsightKind.Timing && i.Group == InstrumentGroup.Snare && i.Position == new BeatPosition(4, 0) && i.Value == -15);
        insights.ShouldContain(i => i.Kind == InsightKind.Missed && i.Group == InstrumentGroup.Kick && i.Position == new BeatPosition(3, 0.5));
        RunAnalysis.Insights(Judge((_, _) => 2), Groove).ShouldBeEmpty();
    }
}

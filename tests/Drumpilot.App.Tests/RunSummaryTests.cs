using System.Globalization;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Tests;

/// <summary>#30: the run summary after a play → stop.</summary>
public class RunSummaryTests
{
    public RunSummaryTests() => CultureInfo.CurrentCulture = new CultureInfo("en-US");

    private static Judgement Hit(Rating rating, double offset, DrumInstrument instrument = DrumInstrument.Snare) =>
        new(rating, new ExpectedNote(0, 1000, instrument), new PlayedHit(1000 + offset, instrument), offset);

    private static JudgingTally Run()
    {
        var tally = new JudgingTally();
        tally.AddRange([
            Hit(Rating.Perfect, -10), Hit(Rating.Perfect, -4), Hit(Rating.Early, -45), Hit(Rating.Late, 50, DrumInstrument.Kick),
            Hit(Rating.Perfect, 2, DrumInstrument.HiHat),
            new Judgement(Rating.Missed, new ExpectedNote(1, 2000, DrumInstrument.Kick), null, null, JudgementReason.NotPlayed),
            new Judgement(Rating.Wrong, null, new PlayedHit(2100, DrumInstrument.Ride), null, JudgementReason.WrongPad),
        ]);
        return tally;
    }

    private static RunSummaryViewModel Summary(JudgingTally run, DayTally? today = null, Action? retry = null) =>
        new(run, today ?? new DayTally { Runs = 1 }, JudgingSettings.Normal, "Normal", "Groove", new LibraryItemTypeText("Technique", true), 96,
            TimeSpan.FromSeconds(78), retry ?? (() => { }), () => { }, () => { });

    [Fact]
    public void The_dynamics_score_the_contrast_and_how_even_the_velocities_were()
    {
        // #49: four hi-hats around 80, two accents (one too weak), one ghost.
        Judgement H(int velocity, Dynamic dynamic = Dynamic.Normal) =>
            new(Rating.Perfect, new ExpectedNote(0, 1000, DrumInstrument.HiHat) { Dynamic = dynamic }, new PlayedHit(1000, DrumInstrument.HiHat, Velocity: velocity), 0);
        var hits = new[] { H(80), H(78), H(82), H(80), H(104, Dynamic.Accent), H(90, Dynamic.Accent), H(40, Dynamic.Ghost) };
        var run = new JudgingTally();
        run.AddRange(hits);
        var summary = new RunSummaryViewModel(run, new DayTally { Runs = 1 }, JudgingSettings.Normal, "Normal", "Groove", new LibraryItemTypeText("Song", false), 96,
            TimeSpan.FromSeconds(30), () => { }, () => { }, () => { }, dynamics: Dynamics.Summarize(Dynamics.Judge(hits)));
        summary.DynamicsScoreText.ShouldBe("86"); // 6 of 7
        summary.DynamicsTip.ShouldStartWith("6 of 7 notes with the notated dynamic");
        summary.DynamicsText.ShouldBe("Accents +21 % louder than the normal hits (target +25 %) · ghost notes −50 % (target −40 %)");
        summary.Groups.ShouldHaveSingleItem().VelocityText.ShouldBe("even");

        Summary(Run()).DynamicsScoreText.ShouldBe("—"); // no dynamics given: nothing judged
        Summary(Run()).HasDynamics.ShouldBeFalse();
    }

    [Fact]
    public void Ornaments_are_counted_per_kind()
    {
        // #50
        var run = Run();
        Summary(run).HasOrnaments.ShouldBeFalse();
        foreach (var o in new[] { new OrnamentOutcome(OrnamentKind.Flam, true, 1, 1, 30), new OrnamentOutcome(OrnamentKind.Flam, false, 0, 1),
                     new OrnamentOutcome(OrnamentKind.Buzz, true, 6, 6) })
            run.Add(new Judgement(Rating.Ornament, new ExpectedNote(0, 0, DrumInstrument.Snare), null, null) { Ornament = o });
        Summary(run).OrnamentsText.ShouldBe("2 of 3 as notated · Flam 1/2 · Buzz 1/1");
    }

    [Fact]
    public void Hi_hat_notes_counted_against_the_pedal_are_a_warning()
    {
        // #48: lenient judging counts them; the summary says how many.
        Summary(Run()).HasHiHatWarning.ShouldBeFalse();
        var run = Run();
        run.Add(Hit(Rating.Perfect, 0, DrumInstrument.HiHat) with { Reason = JudgementReason.HiHatOpenClosed });
        Summary(run).HiHatText.ShouldStartWith("⚠ Hi-hat: 1 note(s) played with the pedal in another position than notated");
    }

    [Fact]
    public void Loop_rounds_are_listed_with_the_clean_ones_marked()
    {
        // #41
        var clean = new JudgingTally();
        clean.AddRange([Hit(Rating.Perfect, 0), Hit(Rating.Perfect, 3), Hit(Rating.Perfect, -5), Hit(Rating.Perfect, 8), Hit(Rating.Early, -40)]);
        var loose = new JudgingTally(); // every note hit, but only half of them Perfect (#131)
        loose.AddRange([Hit(Rating.Perfect, 0), Hit(Rating.Early, -40)]);
        RunSummaryViewModel.Loops([Run(), clean, loose]).ShouldBe("3 rounds · 1 clean · best 100 %\n83 % · 100 % ✓ · 100 %");
        RunSummaryViewModel.Loops([Run(), clean, loose], minPerfectShare: 0.5).ShouldBe("3 rounds · 2 clean · best 100 %\n83 % · 100 % ✓ · 100 % ✓");
        RunSummaryViewModel.Loops([]).ShouldBeEmpty();
        Summary(Run()).HasLoops.ShouldBeFalse();
    }

    [Fact]
    public void Shows_accuracy_score_offset_and_counts()
    {
        var s = Summary(Run());
        s.AccuracyText.ShouldBe("83 %"); // 5 of 6 notes
        s.Sweep.ShouldBe(300, 0.1);
        s.ScoreText.ShouldBe("62"); // (3 × 100 + 2 × 50 − 1 × 25) / 6 notes = 62.5
        s.MeanText.ShouldBe("−1 ms (on time)");
        s.NotesText.ShouldBe("6 / 6"); // 6 notes, 5 hits on notes + 1 wrong
        (s.Perfect, s.Early, s.Late, s.Missed, s.Wrong).ShouldBe((3, 1, 1, 1, 1));
        s.Subtitle.ShouldBe("Practice · 96 BPM · Normal · 1:18 min");
        s.TypeText.ShouldBe("Technique");
    }

    [Fact]
    public void A_perform_run_shows_its_grade()
    {
        // #40: the grade of a Perform run is shown large; a practice run has none.
        Summary(Run()).HasGrade.ShouldBeFalse();
        var s = new RunSummaryViewModel(Run(), new DayTally { Runs = 1 }, JudgingSettings.Pro, "Pro", "Groove", new LibraryItemTypeText("Song", false), 96,
            TimeSpan.FromSeconds(78), () => { }, () => { }, () => { }, PerformGrades.Result(Run(), DynamicsSummary.Empty));
        (s.HasGrade, s.GradeText).ShouldBe((true, "C")); // score 62.5
        // #149: the ring takes the colour of the grade; a practice run the colour of its accuracy's grade band.
        (s.AccuracyGrade, s.AccuracyLabel).ShouldBe(("C", "accuracy · Pro"));
        (Summary(Run()).AccuracyGrade, Summary(Run()).AccuracyLabel).ShouldBe(("A", "accuracy · Normal")); // 83 %
        s.Subtitle.ShouldBe("Perform · 96 BPM · Pro · 1:18 min");
        s.PerformText.ShouldBe("Overall 63 · timing 63"); // nothing else to judge in this run
    }

    [Fact]
    public void The_perform_line_lists_the_scores_behind_the_grade()
    {
        // #51
        RunSummaryViewModel.PerformLine(new PerformResult(92, 80, 95, 100, 90.4, PerformGrade.S))
            .ShouldBe("Overall 90 · timing 92 · dynamics 80 · consistency 95 · ornaments 100");
        Summary(Run()).PerformText.ShouldBeEmpty();
    }

    [Fact]
    public void Groups_list_accuracy_mean_and_spread()
    {
        var s = Summary(Run());
        s.Groups.Select(g => (g.Name, g.AccuracyText, g.MeanText)).ShouldBe([("Kick", "50 %", "+50"), ("Snare", "100 %", "−20"), ("Hi-hat", "100 %", "+2")]);
        s.Groups[1].IsRushing.ShouldBeTrue(); // −20 ms: highlighted
        s.Groups[0].IsWeak.ShouldBeTrue();
        s.Groups[0].SpreadText.ShouldBe("—"); // one hit has no spread
    }

    [Fact]
    public void The_histogram_has_5_ms_bins_coloured_by_window()
    {
        var bars = RunSummaryViewModel.Histogram([-10, -4, -45, 50, 2, 200], 30);
        bars.Count.ShouldBe(24);
        bars[0].IsEarly.ShouldBeTrue();
        bars[12].IsPerfect.ShouldBeTrue();
        bars[23].IsLate.ShouldBeTrue();
        bars[23].Height.ShouldBe(RunSummaryViewModel.HistogramHeight); // the clamped +200 lands in the last bin; every filled bin has one hit
        bars[1].Height.ShouldBe(2); // empty
    }

    [Fact]
    public void Today_and_retry()
    {
        var today = new DayTally { Runs = 3, BestAccuracy = 0.9 };
        today.Total.AddRange([Hit(Rating.Perfect, 0), Hit(Rating.Early, -40)]);
        var retried = false;
        var s = Summary(Run(), today, () => retried = true);
        s.TodayText.ShouldBe("Runs: 3 · accuracy 100 % · best run 90 %");
        s.RetryCommand.Execute(null);
        retried.ShouldBeTrue();
    }

    [Fact]
    public void Live_feedback_keeps_a_tally_per_run()
    {
        var song = new Song { Metadata = new SongMetadata("t"), Measures = [SampleSongs.Groove()] };
        var timeline = new Timeline(song);
        var feedback = new LiveFeedbackViewModel();
        feedback.BeginRun();
        feedback.Start(song, timeline, timeline.TempoMap, 0);
        feedback.Hit(5, new Midi.MappedPad(DrumInstrument.HiHat));
        feedback.RunTally.Perfect.ShouldBe(1);
        feedback.RunJudgements.Count.ShouldBe(1);
        feedback.BeginRun();
        feedback.RunTally.Played.ShouldBe(0);
        feedback.Perfect.ShouldBe(1); // the counters keep running until Reset
    }
}

/// <summary>#58: summary v2: histogram per group, the drift over the run, insights and the worst bars.</summary>
public class RunSummaryDetailTests
{
    public RunSummaryDetailTests() => CultureInfo.CurrentCulture = new CultureInfo("en-US");

    [Fact]
    public void The_detail_shows_drift_insights_and_the_worst_bar()
    {
        // The groove twice (2 bars each): the snare on beat 4 15 ms early, the kick on the "and" of 3 never played; the run gets earlier.
        var song = new Song { Metadata = new SongMetadata("Groove"), Measures = [SampleSongs.Groove(), SampleSongs.Groove()] };
        var timeline = new Timeline(song);
        var notes = ExpectedNote.From(timeline, timeline.TempoMap, 0);
        var judgements = new List<Judgement>();
        var places = new List<SongPlace>();
        var heads = new Dictionary<Notation.NoteRef, Judgement>();
        for (var round = 0; round < 3; round++)
            foreach (var n in notes)
            {
                var p = RunAnalysis.PositionOf(n.Source!, song);
                var kickMissed = n.Instrument == DrumInstrument.Kick && p == new BeatPosition(3, 0.5);
                double offset = n.Instrument == DrumInstrument.Snare && p.Beat == 4 ? -15 : -4 * round;
                var j = kickMissed ? new Judgement(Rating.Missed, n, null, null, JudgementReason.NotPlayed)
                    : new Judgement(Rating.Perfect, n, new PlayedHit(n.TimeMs + round * 10_000 + offset, n.Instrument), offset);
                judgements.Add(j);
                places.Add(new SongPlace(n.Tick, n.Source!.Measure.WrittenIndex));
                heads[new Notation.NoteRef(n.Source.Measure.WrittenIndex, n.Source.Note)] = j;
            }
        var tally = new JudgingTally();
        tally.AddRange(judgements);
        var summary = new RunSummaryViewModel(tally, new DayTally { Runs = 1 }, JudgingSettings.Normal, "Normal", "Groove", new LibraryItemTypeText("Technique", true),
            96, TimeSpan.FromSeconds(30), () => { }, () => { }, () => { }).WithDetail(new RunDetail(judgements, places, song, heads));

        summary.HistogramTabs.Select(t => t.Label).ShouldBe(["All", "Kick", "Snare", "Hi-hat"]);
        summary.SelectedTab = summary.HistogramTabs[2];
        summary.MeanLabel.ShouldBe("mean −10 ms"); // the snare: −15 on 4, 0 / −4 / −8 on 2: −9.5
        summary.HasDrift.ShouldBeTrue();
        summary.DriftMarks.Select(m => m.Label).ShouldBe(["loop 2", "loop 3"]);

        // #155: the charts are drawn for the width of their card.
        summary.HistogramAxis.Select(m => m.X).ShouldBe([16, 120, 240, 360, 464]);
        var mark = summary.DriftMarks[0].X;
        summary.SetChartWidth(960);
        (summary.ChartWidth, summary.DriftWidth).ShouldBe((960, 930));
        summary.HistogramAxis.Select(m => m.X).ShouldBe([16, 240, 480, 720, 944]);
        (summary.ZeroX, summary.PerfectBandLeft + summary.PerfectBandWidth / 2).ShouldBe((480, 480));
        summary.DriftMarks[0].X.ShouldBe(mark * 930 / 450, 0.01);
        summary.Insights.Select(i => i.Bold).ShouldContain("Snare rushes on beat 4");
        summary.Insights.Select(i => i.Bold + i.Rest).ShouldContain("Kick on the “and” of 3 was missed 6×.");
        summary.WorstBars.Count.ShouldBe(2);
        summary.WorstBars[0].Title.ShouldStartWith("Bar ");
        summary.WorstBars[0].Detail.ShouldBe("3 missed");
        summary.WorstBars[0].Song.Measures.Count.ShouldBe(1);
        summary.WorstBars[0].Heads.Count.ShouldBe(13);

        // #59: the worst bar (or a clicked one) is handed to the play view, which loops it at ⅞ of the tempo.
        int? practised = null;
        summary.PractiseBar = bar => practised = bar;
        summary.WorstBarsHint.ShouldEndWith("Click a bar to loop it at 85 BPM.");
        summary.WorstBarsTip.ShouldBe("Loop bar " + (summary.WorstBars[0].Bar + 1) + " at 85 BPM");
        summary.PractiseWorstCommand.Execute(null);
        practised.ShouldBe(summary.WorstBars[0].Bar);
        summary.PractiseWorstBarCommand.Execute(summary.WorstBars[1]);
        practised.ShouldBe(summary.WorstBars[1].Bar);
    }

    [Theory]
    [InlineData(0.04, -0.10, "Accents too weak: accented notes only 4 % louder than the notes around them (target: 25 % louder).",
        "Ghost notes too loud: only 10 % softer than the notes around them (target: 40 % softer).")]
    [InlineData(-0.05, 0.04, "Accents too weak: accented notes 5 % softer than the notes around them (target: 25 % louder).",
        "Ghost notes too loud: 4 % louder than the notes around them (target: 40 % softer).")]
    public void Dynamics_insights_say_the_direction_in_words(double accent, double ghost, string accents, string ghosts)
    {
        // #186: "only +4 % softer" contradicted itself; the number is a size, the words say louder or softer.
        var song = new Song { Metadata = new SongMetadata("Groove"), Measures = [SampleSongs.Groove()] };
        var dynamics = new DynamicsSummary(10, 5, accent, ghost, new Dictionary<InstrumentGroup, double>());
        var summary = new RunSummaryViewModel(new JudgingTally(), new DayTally { Runs = 1 }, JudgingSettings.Normal, "Normal", "Groove", new LibraryItemTypeText("Technique", true),
            96, TimeSpan.FromSeconds(30), () => { }, () => { }, () => { }).WithDetail(new RunDetail([], [], song, new Dictionary<Notation.NoteRef, Judgement>(), dynamics));
        var rows = summary.Insights.Select(i => i.Bold + i.Rest).ToList();
        rows.ShouldContain(accents);
        rows.ShouldContain(ghosts);
    }

    [Fact]
    public void A_note_missed_by_a_hit_too_far_off_shows_the_way_it_was_off() // #213
    {
        // One groove bar: the first snare hit 90 ms late, the first kick 95 ms early (both too far off, so Missed), one kick not played.
        var song = new Song { Metadata = new SongMetadata("Groove"), Measures = [SampleSongs.Groove()] };
        var timeline = new Timeline(song);
        var notes = ExpectedNote.From(timeline, timeline.TempoMap, 0);
        var (snare, kick) = (notes.First(n => n.Instrument == DrumInstrument.Snare), notes.First(n => n.Instrument == DrumInstrument.Kick));
        var unplayed = notes.Last(n => n.Instrument == DrumInstrument.Kick);
        var judgements = notes.Select(n =>
            n == snare ? new Judgement(Rating.Missed, n, new PlayedHit(n.TimeMs + 90, n.Instrument), 90, JudgementReason.TooFar)
            : n == kick ? new Judgement(Rating.Missed, n, new PlayedHit(n.TimeMs - 95, n.Instrument), -95, JudgementReason.TooFar)
            : n == unplayed ? new Judgement(Rating.Missed, n, null, null, JudgementReason.NotPlayed)
            : new Judgement(Rating.Perfect, n, new PlayedHit(n.TimeMs, n.Instrument), 0)).ToList();
        var heads = judgements.ToDictionary(j => new Notation.NoteRef(0, j.Note!.Source!.Note), j => j);

        var off = OffTimeHeads.Of(heads);
        off.Count.ShouldBe(2); // not the note that was not played, nor the hit ones
        off[new Notation.NoteRef(0, snare.Source!.Note)].ShouldBeFalse(); // too late: ▶
        off[new Notation.NoteRef(0, kick.Source!.Note)].ShouldBeTrue(); // too early: ◀

        var tally = new JudgingTally();
        tally.AddRange(judgements);
        var places = notes.Select(n => new SongPlace(n.Tick, 0)).ToList();
        var summary = new RunSummaryViewModel(tally, new DayTally { Runs = 1 }, JudgingSettings.Normal, "Normal", "Groove", new LibraryItemTypeText("Technique", true),
            96, TimeSpan.FromSeconds(10), () => { }, () => { }, () => { }).WithDetail(new RunDetail(judgements, places, song, heads));
        var bar = summary.WorstBars.ShouldHaveSingleItem();
        bar.Heads.Values.Count(h => h == (int)Rating.Missed).ShouldBe(3);
        bar.OffTimeHeads.Values.ShouldBe([false, true], ignoreOrder: true);
    }
}

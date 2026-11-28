using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#50: flams, drags and buzz rolls (docs/judging.md#ornaments-m6).</summary>
public class OrnamentTests
{
    private static ExpectedNote Snare(int id, double ms, Articulation articulation = Articulation.None, double eighthMs = 250) =>
        new(id, ms, DrumInstrument.Snare, Articulation: articulation) { EighthMs = eighthMs };

    private static PlayedHit Hit(double ms, DrumInstrument instrument = DrumInstrument.Snare) => new(ms, instrument);

    private static JudgingEngine Engine(params ExpectedNote[] notes) => new(notes, JudgingSettings.Normal);

    private static OrnamentOutcome Outcome(JudgingEngine engine, double nowMs) =>
        engine.Advance(nowMs).Single(j => j.Rating == Rating.Ornament).Ornament!;

    [Fact]
    public void A_flam_takes_its_grace_note_as_a_stroke_and_rates_the_main_hit()
    {
        var engine = Engine(Snare(1, 1000, Articulation.Flam));
        engine.Hit(Hit(970)).Rating.ShouldBe(Rating.Stroke); // 30 ms before: the grace note, not an early main hit
        var main = engine.Hit(Hit(1004));
        (main.Rating, main.OffsetMs).ShouldBe((Rating.Perfect, 4.0));
        Outcome(engine, 1005).ShouldBe(new OrnamentOutcome(OrnamentKind.Flam, true, 1, 1, 34));
    }

    [Theory]
    [InlineData(-10, false)] // too close: no grace note (the hit is the main one, early)
    [InlineData(-80, false)] // too far before
    [InlineData(-40, true)]
    public void The_flam_grace_note_must_come_15_to_60_ms_before(double graceOffset, bool correct)
    {
        var engine = Engine(Snare(1, 1000, Articulation.Flam));
        engine.Hit(Hit(1000 + graceOffset));
        engine.Hit(Hit(1000));
        var judgements = engine.Advance(1200);
        judgements.Single(j => j.Rating == Rating.Ornament).Ornament!.IsCorrect.ShouldBe(correct);
        judgements.Where(j => j.IsNoteRating).ShouldAllBe(j => j.Note!.Id == 1);
    }

    [Fact]
    public void A_flam_without_its_grace_note_keeps_the_main_rating()
    {
        var engine = Engine(Snare(1, 1000, Articulation.Flam));
        engine.Hit(Hit(1005)).Rating.ShouldBe(Rating.Perfect); // the main note is not affected
        Outcome(engine, 1010).ShouldBe(new OrnamentOutcome(OrnamentKind.Flam, false, 0, 1));
    }

    [Fact]
    public void An_early_hit_without_a_main_hit_after_it_becomes_the_main_hit()
    {
        // The player hit only once, 50 ms early: first taken as a grace note, then, when no main hit came, as the early main hit.
        var engine = Engine(Snare(1, 1000, Articulation.Flam));
        engine.Hit(Hit(950)).Rating.ShouldBe(Rating.Stroke);
        var judgements = engine.Advance(1200);
        var main = judgements.Single(j => j.IsNoteRating);
        (main.Rating, main.OffsetMs).ShouldBe((Rating.Early, -50.0));
        judgements.Single(j => j.Rating == Rating.Ornament).Ornament!.ShouldBe(new OrnamentOutcome(OrnamentKind.Flam, false, 0, 1));
    }

    [Fact]
    public void A_drag_needs_two_grace_notes_within_90_ms()
    {
        var engine = Engine(Snare(1, 1000, Articulation.Drag));
        engine.Hit(Hit(930)).Rating.ShouldBe(Rating.Stroke);
        engine.Hit(Hit(965)).Rating.ShouldBe(Rating.Stroke);
        engine.Hit(Hit(1002)).Rating.ShouldBe(Rating.Perfect);
        Outcome(engine, 1003).ShouldBe(new OrnamentOutcome(OrnamentKind.Drag, true, 2, 2, 72));

        var single = Engine(Snare(1, 1000, Articulation.Drag));
        single.Hit(Hit(960));
        single.Hit(Hit(1000));
        Outcome(single, 1001).IsCorrect.ShouldBeFalse(); // one grace note is a flam, not a drag
    }

    [Fact]
    public void A_buzz_roll_counts_its_strokes_over_its_span()
    {
        // A buzz quarter (500 ms = two 8ths of 250 ms) before the next snare: 6 strokes needed, the main hit included.
        var engine = Engine(Snare(1, 1000, Articulation.Buzz), Snare(2, 1500));
        engine.Hit(Hit(1000)).Rating.ShouldBe(Rating.Perfect);
        foreach (var t in new[] { 1080, 1160, 1240, 1320, 1400 })
            engine.Hit(Hit(t)).Rating.ShouldBe(Rating.Stroke); // not wrong, and not the next note (1400 is in its missed-beyond window)
        engine.Hit(Hit(1500)).Note!.Id.ShouldBe(2);
        Outcome(engine, 1500).ShouldBe(new OrnamentOutcome(OrnamentKind.Buzz, true, 6, 6));

        var thin = Engine(Snare(1, 1000, Articulation.Buzz), Snare(2, 1500));
        thin.Hit(Hit(1000));
        thin.Hit(Hit(1200));
        Outcome(thin, 1500).ShouldBe(new OrnamentOutcome(OrnamentKind.Buzz, false, 2, 6));
    }

    [Fact]
    public void A_missed_ornament_note_has_no_ornament_outcome_and_the_tally_scores_ornaments_apart()
    {
        var engine = Engine(Snare(1, 1000, Articulation.Flam), Snare(2, 2000, Articulation.Flam));
        var tally = new JudgingTally();
        tally.Add(engine.Hit(Hit(1960))); // the grace note of the second
        tally.Add(engine.Hit(Hit(2000)));
        tally.AddRange(engine.Finish());
        (tally.Missed, tally.Perfect, tally.Notes, tally.Played).ShouldBe((1, 1, 2, 1)); // the stroke is no note and no extra hit
        tally[Rating.Stroke].ShouldBe(1);
        tally.Ornaments.ShouldHaveSingleItem().IsCorrect.ShouldBeTrue(); // the first, not played, has no ornament outcome
        tally.OrnamentScore.ShouldBe(100);
        tally.Groups.ShouldHaveSingleItem().Notes.ShouldBe(2);
    }

    [Fact]
    public void Ornaments_from_the_timeline_know_the_8th_at_the_practice_tempo()
    {
        var song = new Song { Metadata = new SongMetadata("buzz"), InitialTempoBpm = 120, Measures = [new Measure { Notes = [new Note(0, DrumInstrument.Snare, Articulation: Articulation.Buzz)] }] };
        var timeline = new Timeline(song);
        ExpectedNote.From(timeline, timeline.TempoMap).Single().EighthMs.ShouldBe(250, 1e-9);
        ExpectedNote.From(timeline, timeline.TempoMap.Scaled(0.5)).Single().EighthMs.ShouldBe(500, 1e-9);
    }
}

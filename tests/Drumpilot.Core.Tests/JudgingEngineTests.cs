using System.Globalization;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#27: judging engine v1 against docs/judging.md.</summary>
public class JudgingEngineTests
{
    private static JudgingEngine Engine(JudgingSettings? settings = null, params ExpectedNote[] notes) => new(notes, settings ?? JudgingSettings.Normal);

    private static ExpectedNote Note(int id, double ms, DrumInstrument instrument = DrumInstrument.Snare, Zone zone = Zone.Default) =>
        new(id, ms, instrument, zone);

    private static PlayedHit Hit(double ms, DrumInstrument? instrument = DrumInstrument.Snare, Zone zone = Zone.Default) => new(ms, instrument, zone);

    [Theory]
    [InlineData(0, Rating.Perfect)]
    [InlineData(-40, Rating.Perfect)] // window edges belong to the better rating (Normal: ±40 / ±65 / 125, #113)
    [InlineData(40, Rating.Perfect)]
    [InlineData(-41, Rating.Early)]
    [InlineData(65, Rating.Late)]
    [InlineData(-65, Rating.Early)]
    [InlineData(66, Rating.Missed)] // beyond the hit window, but still this note's hit
    [InlineData(-125, Rating.Missed)]
    public void Offsets_are_rated_with_the_preset_windows(double offset, Rating rating)
    {
        var judgement = Engine(null, Note(1, 1000)).Hit(Hit(1000 + offset));
        judgement.Rating.ShouldBe(rating);
        judgement.OffsetMs.ShouldBe(offset); // the signed offset is kept whatever the rating
        judgement.Note!.Id.ShouldBe(1);
    }

    [Fact]
    public void Extending_adds_the_next_round_keeps_decisions_and_caps_the_windows_again()
    {
        // #41: a loop judges round after round in one engine.
        var engine = Engine(null, Note(1, 1000), Note(2, 2000));
        engine.Hit(Hit(1000)).Rating.ShouldBe(Rating.Perfect);
        engine.Extend([Note(3, 2100), Note(4, 3100)], forgetBeforeMs: 1500);
        engine.Notes.Select(n => n.Id).ShouldBe([2, 3, 4]); // the decided note 1 is forgotten
        engine.Hit(Hit(2040)).Note!.Id.ShouldBe(2); // capped at 45 % of the 100 ms to note 3: still note 2
        engine.Hit(Hit(2060)).Note!.Id.ShouldBe(3); // note 2 is decided: an early hit for note 3
        engine.Advance(3500).ShouldHaveSingleItem().Note!.Id.ShouldBe(4);
        engine.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public void A_very_late_hit_misses_the_note_but_is_no_extra_hit()
    {
        var engine = Engine(null, Note(1, 1000));
        var judgement = engine.Hit(Hit(1100));
        (judgement.Rating, judgement.Reason).ShouldBe((Rating.Missed, JudgementReason.TooFar));
        engine.Finish().ShouldBeEmpty(); // not missed a second time
    }

    [Fact]
    public void A_hit_beyond_missed_beyond_is_an_extra_hit_and_the_note_is_missed_later()
    {
        var engine = Engine(null, Note(1, 1000));
        var judgement = engine.Hit(Hit(1130));
        (judgement.Rating, judgement.Reason, judgement.Note).ShouldBe((Rating.Wrong, JudgementReason.Extra, null));
        engine.Advance(1124).ShouldBeEmpty();
        var missed = engine.Advance(1126).ShouldHaveSingleItem();
        (missed.Rating, missed.Reason, missed.Note!.Id).ShouldBe((Rating.Missed, JudgementReason.NotPlayed, 1));
        engine.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public void A_wrong_pad_leaves_the_note_open_for_the_right_one()
    {
        var engine = Engine(null, Note(1, 1000));
        var wrong = engine.Hit(Hit(1000, DrumInstrument.Tom1));
        (wrong.Rating, wrong.Reason).ShouldBe((Rating.Wrong, JudgementReason.WrongPad));
        engine.Hit(Hit(1012)).Rating.ShouldBe(Rating.Perfect);
    }

    [Fact]
    public void A_pad_the_mapping_does_not_know_is_wrong() =>
        Engine(null, Note(1, 1000)).Hit(Hit(1000, instrument: null)).Rating.ShouldBe(Rating.Wrong);

    [Fact]
    public void Extra_hits_between_notes_are_wrong()
    {
        var engine = Engine(null, Note(1, 1000), Note(2, 2000));
        engine.Hit(Hit(1000)).Rating.ShouldBe(Rating.Perfect);
        engine.Hit(Hit(1003)).ShouldSatisfyAllConditions( // a double hit
            j => j.Rating.ShouldBe(Rating.Wrong),
            j => j.Reason.ShouldBe(JudgementReason.Extra));
        engine.Hit(Hit(1500)).Rating.ShouldBe(Rating.Wrong);
        engine.Hit(Hit(2001)).Rating.ShouldBe(Rating.Perfect);
    }

    [Fact]
    public void Fast_16ths_never_compete_for_one_hit()
    {
        // 200 BPM 16ths: 75 ms apart, so every window is capped at 33.75 ms on the side of a neighbour.
        var notes = Enumerable.Range(0, 16).Select(i => Note(i, 1000 + i * 75)).ToArray();
        var engine = Engine(null, notes);
        engine.Hit(Hit(1000 + 33)).ShouldSatisfyAllConditions( // nearer to note 0 than its cap
            j => j.Note!.Id.ShouldBe(0),
            j => j.Rating.ShouldBe(Rating.Perfect)); // the cap limits the Perfect window too: 33.75 ms, below Normal's 40 ms
        engine.Hit(Hit(1075 + 36)).ShouldSatisfyAllConditions( // between note 1 (36 late) and note 2 (39 early): beyond both caps
            j => j.Rating.ShouldBe(Rating.Wrong),
            j => j.Reason.ShouldBe(JudgementReason.Extra));
        engine.Hit(Hit(1150 - 20)).Note!.Id.ShouldBe(2); // 20 ms early for note 2, not late for note 1
        engine.Advance(1180).Select(j => j.Note!.Id).ShouldBe([1]); // note 1 had no hit of its own (note 3 at 1225 is still open)
    }

    [Fact]
    public void The_cap_also_limits_perfect_and_hit_windows()
    {
        // Notes 50 ms apart on the same group: caps of 22.5 ms make a 25 ms late hit too far for note 0 and too early for note 1.
        var engine = Engine(null, Note(0, 1000), Note(1, 1050));
        var judgement = engine.Hit(Hit(1025));
        judgement.Rating.ShouldBe(Rating.Wrong);
        engine.Hit(Hit(1020)).ShouldSatisfyAllConditions(j => j.Note!.Id.ShouldBe(0), j => j.Rating.ShouldBe(Rating.Perfect));
    }

    [Fact]
    public void Chord_notes_are_judged_per_instrument_and_the_module_spread_is_just_offset()
    {
        // The Crimson sends the notes of one chord up to 2.5 ms apart (spike #6).
        var engine = Engine(null, Note(1, 1000, DrumInstrument.Kick), Note(2, 1000, DrumInstrument.Crash1), Note(3, 1000, DrumInstrument.HiHatPedal));
        engine.Hit(Hit(1000.4, DrumInstrument.Crash1)).Note!.Id.ShouldBe(2);
        var kick = engine.Hit(Hit(1002.5, DrumInstrument.Kick));
        (kick.Note!.Id, kick.Rating, kick.OffsetMs).ShouldBe((1, Rating.Perfect, 2.5));
        engine.Hit(Hit(1001.2, DrumInstrument.HiHatPedal)).Note!.Id.ShouldBe(3);
        engine.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public void Simultaneous_notes_of_one_group_do_not_cap_each_other()
    {
        var engine = Engine(null, Note(1, 1000, DrumInstrument.Crash1), Note(2, 1000, DrumInstrument.Crash2));
        engine.Hit(Hit(1050, DrumInstrument.Crash2)).ShouldSatisfyAllConditions(
            j => j.Note!.Id.ShouldBe(2), // the exact instrument wins over the nearer crash
            j => j.Rating.ShouldBe(Rating.Late));
        engine.Hit(Hit(1020, DrumInstrument.Crash2)).Note!.Id.ShouldBe(1); // lenient: any crash
    }

    [Theory]
    [InlineData(Strictness.Lenient, DrumInstrument.Snare, Zone.Rim, Rating.Perfect)]
    [InlineData(Strictness.Strict, DrumInstrument.Snare, Zone.Rim, Rating.Wrong)]
    [InlineData(Strictness.Lenient, DrumInstrument.Tom1, Zone.Default, Rating.Wrong)]
    [InlineData(Strictness.Strict, DrumInstrument.Snare, Zone.Default, Rating.Perfect)]
    public void Strictness_decides_what_counts_as_the_right_pad(Strictness strictness, DrumInstrument instrument, Zone zone, Rating rating) =>
        Engine(JudgingSettings.Normal with { Strictness = strictness }, Note(1, 1000)).Hit(Hit(1005, instrument, zone)).Rating.ShouldBe(rating);

    [Fact]
    public void The_second_kick_is_the_same_pad_also_when_strict()
    {
        // #56 refinement: a double pedal plays the one kick trigger with both feet.
        var strict = JudgingSettings.Normal with { Strictness = Strictness.Strict };
        var engine = Engine(strict, Note(1, 1000, DrumInstrument.Kick2), Note(2, 2000, DrumInstrument.Kick));
        engine.Hit(Hit(1000, DrumInstrument.Kick)).Rating.ShouldBe(Rating.Perfect);
        engine.Hit(Hit(2000, DrumInstrument.Kick2)).Rating.ShouldBe(Rating.Perfect);
        DrumInstrument.Kick2.Group().ShouldBe(InstrumentGroup.Kick);
        DrumInstrument.Kick2.IsFoot().ShouldBeTrue();
    }

    [Fact]
    public void Strict_judging_tells_a_wrong_zone_from_a_wrong_pad_and_leaves_the_note_open()
    {
        // #47: crash 2 on a crash 1 note, the rim on a head note: the right group, so strict calls it a wrong zone.
        var strict = JudgingSettings.Normal with { Strictness = Strictness.Strict };
        var engine = Engine(strict, Note(1, 1000, DrumInstrument.Crash1), Note(2, 2000), Note(3, 3000, DrumInstrument.Tom1));
        engine.Hit(Hit(1000, DrumInstrument.Crash2)).Reason.ShouldBe(JudgementReason.WrongZone);
        engine.Hit(Hit(1010, DrumInstrument.Crash1)).Rating.ShouldBe(Rating.Perfect); // the note was still open
        engine.Hit(Hit(2000, DrumInstrument.Snare, Zone.Rim)).Reason.ShouldBe(JudgementReason.WrongZone);
        engine.Hit(Hit(3000, DrumInstrument.Tom2)).Reason.ShouldBe(JudgementReason.WrongZone); // toms are one group
        engine.Hit(Hit(3005, DrumInstrument.Kick)).Reason.ShouldBe(JudgementReason.WrongPad);
        engine.Advance(4000).ShouldAllBe(j => j.Rating == Rating.Missed); // snare and tom 1 were never hit right
    }

    [Theory]
    [InlineData(Strictness.Lenient, Articulation.Open, Articulation.None, Rating.Perfect, JudgementReason.HiHatOpenClosed)] // played closed
    [InlineData(Strictness.Lenient, Articulation.None, Articulation.Open, Rating.Perfect, JudgementReason.HiHatOpenClosed)] // played open
    [InlineData(Strictness.Lenient, Articulation.Open, Articulation.Open, Rating.Perfect, JudgementReason.None)]
    [InlineData(Strictness.Strict, Articulation.Open, Articulation.None, Rating.Wrong, JudgementReason.HiHatOpenClosed)]
    [InlineData(Strictness.Strict, Articulation.None, Articulation.Open, Rating.Wrong, JudgementReason.HiHatOpenClosed)]
    [InlineData(Strictness.Strict, Articulation.HalfOpen, Articulation.Open, Rating.Perfect, JudgementReason.None)] // half-open counts as open
    [InlineData(Strictness.Strict, Articulation.Closed, Articulation.None, Rating.Perfect, JudgementReason.None)] // "+" is closed
    public void The_hi_hat_pedal_decides_open_or_closed(Strictness strictness, Articulation notated, Articulation played, Rating rating, JudgementReason reason)
    {
        // #48: the pedal position at the hit (open below the profile's threshold) against the notated o / + .
        var note = new ExpectedNote(1, 1000, DrumInstrument.HiHat, Articulation: notated);
        var judgement = Engine(JudgingSettings.Normal with { Strictness = strictness }, note)
            .Hit(new PlayedHit(1005, DrumInstrument.HiHat, Articulation: played));
        (judgement.Rating, judgement.Reason).ShouldBe((rating, reason));
        var tally = new JudgingTally();
        tally.Add(judgement);
        tally.HiHatOpenClosed.ShouldBe(rating != Rating.Wrong && reason == JudgementReason.HiHatOpenClosed ? 1 : 0); // the lenient warning
    }

    [Theory]
    [InlineData(Articulation.HalfOpen, Articulation.HalfOpen, Rating.Perfect)]
    [InlineData(Articulation.HalfOpen, Articulation.Open, Rating.Wrong)] // fully open where half-open is notated
    [InlineData(Articulation.HalfOpen, Articulation.None, Rating.Wrong)]
    [InlineData(Articulation.Open, Articulation.HalfOpen, Rating.Wrong)]
    [InlineData(Articulation.None, Articulation.HalfOpen, Rating.Wrong)]
    [InlineData(Articulation.Closed, Articulation.None, Rating.Perfect)]
    [InlineData(Articulation.Open, Articulation.Open, Rating.Perfect)]
    public void A_pedal_calibrated_for_half_open_judges_three_levels(Articulation notated, Articulation played, Rating rating)
    {
        // #77: from a calibrated pedal, half-open is a level of its own (strict: another level is a wrong hit).
        var note = new ExpectedNote(1, 1000, DrumInstrument.HiHat, Articulation: notated);
        var judgement = Engine(JudgingSettings.Normal with { Strictness = Strictness.Strict }, note)
            .Hit(new PlayedHit(1005, DrumInstrument.HiHat, Articulation: played) { HiHatThreeLevels = true });
        judgement.Rating.ShouldBe(rating);
        if (rating == Rating.Wrong)
            judgement.Reason.ShouldBe(JudgementReason.HiHatOpenClosed);
    }

    [Fact]
    public void The_pedal_note_and_other_cymbals_ignore_the_pedal_position()
    {
        var strict = JudgingSettings.Normal with { Strictness = Strictness.Strict };
        var engine = Engine(strict, new ExpectedNote(1, 1000, DrumInstrument.HiHatPedal), new ExpectedNote(2, 2000, DrumInstrument.Ride));
        engine.Hit(new PlayedHit(1000, DrumInstrument.HiHatPedal, Articulation: Articulation.Open)).Rating.ShouldBe(Rating.Perfect);
        engine.Hit(new PlayedHit(2000, DrumInstrument.Ride, Articulation: Articulation.Open)).Rating.ShouldBe(Rating.Perfect);
    }

    [Fact]
    public void Wait_mode_warns_about_open_or_closed_like_the_engine()
    {
        var wait = new WaitJudge([new ExpectedNote(1, 0, DrumInstrument.HiHat, Articulation: Articulation.Open)], Strictness.Lenient);
        wait.Hit(new PlayedHit(0, DrumInstrument.HiHat)).Reason.ShouldBe(JudgementReason.HiHatOpenClosed);
        var strictWait = new WaitJudge([new ExpectedNote(1, 0, DrumInstrument.HiHat, Articulation: Articulation.Open)], Strictness.Strict);
        strictWait.Hit(new PlayedHit(0, DrumInstrument.HiHat)).Rating.ShouldBe(Rating.Wrong);
        strictWait.Hit(new PlayedHit(0, DrumInstrument.HiHat, Articulation: Articulation.Open)).Rating.ShouldBe(Rating.Perfect);
    }

    [Theory]
    [InlineData(nameof(JudgingSettings.Easy), 50, Rating.Perfect)]
    [InlineData(nameof(JudgingSettings.Normal), 50, Rating.Late)]
    [InlineData(nameof(JudgingSettings.Hard), 40, Rating.Late)]
    [InlineData(nameof(JudgingSettings.Pro), 40, Rating.Missed)]
    [InlineData(nameof(JudgingSettings.Pro), 12, Rating.Perfect)]
    [InlineData(nameof(JudgingSettings.Pro), 20, Rating.Late)]
    public void Presets_have_the_windows_of_judging_md(string preset, double offset, Rating rating)
    {
        var settings = (JudgingSettings)typeof(JudgingSettings).GetProperty(preset)!.GetValue(null)!;
        Engine(settings, Note(1, 1000)).Hit(Hit(1000 + offset)).Rating.ShouldBe(rating);
    }

    [Fact]
    public void Expected_notes_come_from_the_timeline_at_the_practice_tempo()
    {
        var song = SampleSongs.RockGrooveWithFill();
        var timeline = new Timeline(song);
        var notes = ExpectedNote.From(timeline, timeline.TempoMap.Scaled(0.5), fromTick: Ticks.PerQuarter, untilTick: 2 * Ticks.PerQuarter, firstId: 100);
        notes.ShouldNotBeEmpty();
        notes[0].Id.ShouldBe(100);
        notes.ShouldAllBe(n => n.Tick >= Ticks.PerQuarter && n.Tick < 2 * Ticks.PerQuarter);
        var bpm = timeline.TempoMap.TempoAt(0) * 0.5;
        notes[0].TimeMs.ShouldBe(60_000 / bpm, 0.001); // beat 2 at half tempo
    }

    [Fact]
    public void Tally_counts_and_scores_a_run()
    {
        var engine = Engine(null, Note(1, 1000), Note(2, 1500), Note(3, 2000, DrumInstrument.Kick), Note(4, 2500));
        var tally = new JudgingTally();
        tally.Add(engine.Hit(Hit(1010))); // Perfect +10
        tally.Add(engine.Hit(Hit(1450))); // Early −50
        tally.Add(engine.Hit(Hit(2020, DrumInstrument.Kick))); // Perfect +20
        tally.Add(engine.Hit(Hit(2200, DrumInstrument.Tom1))); // Wrong
        tally.AddRange(engine.Finish()); // note 4 Missed
        (tally.Perfect, tally.Early, tally.Late, tally.Missed, tally.Wrong, tally.Notes).ShouldBe((2, 1, 0, 1, 1, 4));
        tally.Accuracy.ShouldBe(0.75);
        tally.Score.ShouldBe((200 + 50 - 25) / 4.0);
        tally.Offsets!.MeanMs.ShouldBe(-20.0 / 3, 0.001);
        tally.OffsetsByGroup[InstrumentGroup.Snare].Count.ShouldBe(2);
        tally.OffsetsByGroup[InstrumentGroup.Kick].MeanMs.ShouldBe(20);
    }

    [Fact]
    public void Tally_per_group_and_all_offsets()
    {
        // The run summary (#30): notes, hits and offsets per instrument group, and every offset for the histogram.
        var engine = Engine(null, Note(1, 1000), Note(2, 1500), Note(3, 2000, DrumInstrument.Kick));
        var tally = new JudgingTally();
        tally.Add(engine.Hit(Hit(1010)));
        tally.Add(engine.Hit(Hit(1200, DrumInstrument.Tom1))); // Wrong: counts as played, no group note
        tally.AddRange(engine.Finish()); // note 2 and the kick Missed
        tally.Played.ShouldBe(2);
        tally.AllOffsets.ShouldBe([10.0]);
        tally.Groups.Select(g => (g.Group, g.Notes, g.Hits)).ShouldBe([(InstrumentGroup.Kick, 1, 0), (InstrumentGroup.Snare, 2, 1)]);
        tally.Groups[1].Accuracy.ShouldBe(0.5);
        tally.Groups[1].Offsets!.MeanMs.ShouldBe(10);
        tally.Groups[0].Offsets.ShouldBeNull();
    }

    [Fact]
    public void Score_does_not_go_below_zero()
    {
        var tally = new JudgingTally();
        tally.Add(new Judgement(Rating.Missed, Note(1, 0), null, null, JudgementReason.NotPlayed));
        tally.Add(new Judgement(Rating.Wrong, null, Hit(0), null, JudgementReason.Extra));
        tally.Score.ShouldBe(0);
    }

    /// <summary>
    /// The owner's steady run of snare hits (WinRT capture, spike #6) against a beat grid fitted to it: real human timing,
    /// about ±10 ms around the grid. Normal rates it as played in time; Pro is clearly stricter.
    /// </summary>
    [Fact]
    public void A_recorded_snare_run_against_its_fitted_grid()
    {
        var hits = SteadySnareRun(26);
        var notes = FittedGrid(hits);
        var normal = Judge(notes, hits, JudgingSettings.Normal);
        (normal.Missed, normal.Wrong).ShouldBe((0, 0));
        normal.Accuracy.ShouldBe(1);
        normal.Perfect.ShouldBeGreaterThanOrEqualTo(22);
        normal.Offsets!.MeanMs.ShouldBe(0, 0.5); // a fitted grid has no mean offset
        normal.Offsets.StandardDeviationMs.ShouldBeInRange(3, 20);
        var pro = Judge(notes, hits, JudgingSettings.Pro);
        pro.Perfect.ShouldBeLessThan(normal.Perfect);
    }

    private static JudgingTally Judge(List<ExpectedNote> notes, List<double> hits, JudgingSettings settings)
    {
        var engine = new JudgingEngine(notes, settings);
        var tally = new JudgingTally();
        foreach (var time in hits)
            tally.Add(engine.Hit(Hit(time)));
        tally.AddRange(engine.Finish());
        return tally;
    }

    // Least-squares line through the hit times: the tempo the player kept.
    private static List<ExpectedNote> FittedGrid(List<double> hits)
    {
        var n = hits.Count;
        var meanI = (n - 1) / 2.0;
        var meanT = hits.Average();
        var slope = Enumerable.Range(0, n).Sum(i => (i - meanI) * (hits[i] - meanT)) / Enumerable.Range(0, n).Sum(i => (i - meanI) * (i - meanI));
        return Enumerable.Range(0, n).Select(i => Note(i, meanT + (i - meanI) * slope)).ToList();
    }

    // The window of `count` consecutive snare hits (note 38) with the most even intervals.
    private static List<double> SteadySnareRun(int count)
    {
        var times = File.ReadLines(TestData("midi-captures/crimson2-winrt-2026-10-29.csv")).Skip(1)
            .Select(l => l.Split(','))
            .Where(c => c[3].StartsWith('9') && c[4] == "38" && c[5] != "0")
            .Select(c => double.Parse(c[1], CultureInfo.InvariantCulture)).ToList();
        var best = Enumerable.Range(0, times.Count - count + 1)
            .Select(start => times.GetRange(start, count))
            .Where(w => w.Zip(w.Skip(1), (a, b) => b - a).All(d => d is > 100 and < 220))
            .MinBy(w =>
            {
                var intervals = w.Zip(w.Skip(1), (a, b) => b - a).ToList();
                var mean = intervals.Average();
                return intervals.Sum(d => (d - mean) * (d - mean));
            });
        return best ?? throw new InvalidOperationException("No steady snare run in the capture.");
    }

    private static string TestData(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Drumpilot.slnx")))
            dir = dir.Parent;
        return Path.Combine(dir!.FullName, "testdata", "public", relative);
    }
}

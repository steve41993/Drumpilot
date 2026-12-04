using System.Globalization;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Judging;
using Drumpilot.Core.Music;
using Drumpilot.Midi;
using Drumpilot.Notation;

namespace Drumpilot.App.Tests;

/// <summary>#29: live judging in the play view, the counters and what the page shows.</summary>
public class LiveFeedbackTests
{
    // Two bars of the sample groove at 120 BPM: 8th hi-hats every 250 ms, snare on 2 and 4, kick on 1, 3 and 3+.
    private static readonly MappedPad HiHat = new(DrumInstrument.HiHat);
    private readonly Song _song = new() { Metadata = new SongMetadata("groove"), Measures = [SampleSongs.Groove(), SampleSongs.Groove()] };
    private readonly Timeline _timeline;
    private readonly LiveFeedbackViewModel _feedback = new();

    public LiveFeedbackTests()
    {
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        _timeline = new Timeline(_song);
    }

    private void Start(long fromTick = 0) => _feedback.Start(_song, _timeline, _timeline.TempoMap, fromTick);

    private static NoteRef HiHatAt(int measure, int eighth) => new(measure, new Note(eighth * 480, DrumInstrument.HiHat));

    [Fact]
    public void Hits_are_judged_and_counted_and_passed_notes_are_missed()
    {
        Start();
        for (var i = 0; i < 8; i++)
            _feedback.Hit(i * 250 + 5, HiHat);
        _feedback.Advance(2000);

        _feedback.Perfect.ShouldBe(8);
        _feedback.Missed.ShouldBe(5); // the snares and kicks of bar 1
        _feedback.AccuracyText.ShouldBe("Accuracy 62 %");
        _feedback.OffsetText.ShouldBe("+5 ms, dragging");
        _feedback.StreakText.ShouldBe("Perfect streak 0"); // the missed notes ended it
        _feedback.Notes[HiHatAt(0, 1)].Rating.ShouldBe(Rating.Perfect);
        _feedback.Notes[new NoteRef(0, new Note(960, DrumInstrument.Snare))].Rating.ShouldBe(Rating.Missed);
        _feedback.Notes.ContainsKey(HiHatAt(1, 0)).ShouldBeFalse(); // bar 2 is still ahead
    }

    [Fact]
    public void Every_hit_is_kept_with_its_strength_and_rating_for_the_strength_bars()
    {
        // #162: right, early and wrong hits with their velocity, in the order played; a run started again clears what it plays again.
        Start();
        _feedback.Hit(0, HiHat, velocity: 120);
        _feedback.Hit(250 - 50, HiHat, velocity: 40); // early
        _feedback.Hit(300, new MappedPad(DrumInstrument.Ride), velocity: 90); // wrong
        _feedback.Strokes.Select(s => (s.Instrument, s.Velocity, s.Rating)).ShouldBe(
            [(DrumInstrument.HiHat, 120, Rating.Perfect), (DrumInstrument.HiHat, 40, Rating.Early), (DrumInstrument.Ride, 90, Rating.Wrong)]);
        _feedback.Strokes[1].Tick.ShouldBe(384, 0.01); // 200 ms at 120 BPM
        _feedback.Strokes[1].OffsetMs.ShouldBe(-50, 0.01);

        Start(fromTick: 300); // played again from a little after the first hit
        _feedback.Strokes.ShouldHaveSingleItem().Velocity.ShouldBe(120);
        _feedback.ResetCommand.Execute(null);
        _feedback.Strokes.ShouldBeEmpty();
    }

    [Fact]
    public void Hits_while_nothing_is_judged_keep_their_strength_for_the_bars() // #205
    {
        // Before playing (the pads checked in the open play view), with a pad the mapping does not know, and in the count-in.
        _feedback.FreeHit(HiHat, 90);
        _feedback.FreeHit(null, 50);
        Start();
        _feedback.Hit(-1000, HiHat, velocity: 70); // a second before the start: not part of the run
        _feedback.FreeHits.Select(h => (h.Instrument, h.Velocity)).ShouldBe([(DrumInstrument.HiHat, 90), (null, 50), (DrumInstrument.HiHat, 70)]);
        _feedback.FreeHits.ShouldAllBe(h => h.At > 0);
        _feedback.FreeVersion.ShouldBe(3);
        _feedback.Strokes.ShouldBeEmpty(); // nothing judged

        Controls.StrengthLane.FallTime.ShouldBe(TimeSpan.FromSeconds(1.5)); // owner: a little slower than the first 1 s
    }

    [Fact]
    public void A_strength_bar_falls_back_from_its_hit_like_a_vu_meter()
    {
        // #204: each hit knows when it was judged; its bar shrinks at a steady rate from there until it is gone.
        var before = System.Diagnostics.Stopwatch.GetTimestamp();
        Start();
        _feedback.Hit(0, HiHat, velocity: 127);
        _feedback.Strokes.Single().At.ShouldBeGreaterThanOrEqualTo(before);

        Controls.StrengthLane.LengthAfter(127, TimeSpan.Zero).ShouldBe(Controls.StrengthLane.MaxLength);
        Controls.StrengthLane.LengthAfter(127, Controls.StrengthLane.FallTime / 2).ShouldBe(Controls.StrengthLane.MaxLength / 2, 0.001);
        Controls.StrengthLane.LengthAfter(127, Controls.StrengthLane.FallTime).ShouldBe(0);
        Controls.StrengthLane.LengthAfter(60, Controls.StrengthLane.FallTime / 2).ShouldBe(0); // a softer hit (under half length) is gone sooner
        Controls.StrengthLane.LengthAfter(64, TimeSpan.FromSeconds(-1)).ShouldBe(Controls.StrengthLane.LengthOf(64)); // never longer
        Controls.StrengthLane.LengthAfter(1, TimeSpan.Zero).ShouldBe(3); // a soft hit still starts as a stub
    }

    [Fact]
    public void Early_late_and_the_mean_offset()
    {
        Start();
        _feedback.Hit(250 - 50, HiHat); // early (Normal: Perfect ±40 ms)
        _feedback.Hit(500 - 10, HiHat); // perfect
        _feedback.Hit(750 - 22, HiHat); // perfect
        _feedback.Early.ShouldBe(1);
        _feedback.Perfect.ShouldBe(2);
        _feedback.Streak.ShouldBe(2);
        _feedback.OffsetText.ShouldBe("−27 ms, rushing");
    }

    [Fact]
    public void A_tooltip_tells_rating_offset_instrument_and_position()
    {
        Start();
        _feedback.Hit(1250 + 41, HiHat); // bar 1, beat 3 +: late on Normal (±30 ms Perfect)
        _feedback.TipFor(HiHatAt(0, 5)).ShouldBe("Late · +41 ms\nHi-hat · bar 1, beat 3 +\nVelocity 100 · normal ✓"); // the velocity line: #49
        _feedback.Advance(2000);
        _feedback.TipFor(new NoteRef(0, new Note(960, DrumInstrument.Snare))).ShouldBe("Missed\nSnare · bar 1, beat 2");
        _feedback.TipFor(HiHatAt(1, 0)).ShouldBeNull();
    }

    [Fact]
    public void The_hi_hat_pedal_at_the_hit_is_judged_against_the_notes()
    {
        // #48: the groove's hi-hats are notated closed. Through the kit input as in the app: pedal up (CC 4 below the threshold) = open.
        var kit = new KitInput(MappingProfile.GeneralMidi);
        kit.Read(new MidiMessage(0, 0xB9, 4, 10)); // the pedal opens
        var open = kit.Read(MidiMessage.NoteOnMessage(42, 100, 0))!.Played;
        open!.Articulation.ShouldBe(Articulation.Open);

        Start(); // lenient: counted, with the warning
        _feedback.Hit(0, open);
        _feedback.Notes[HiHatAt(0, 0)].Rating.ShouldBe(Rating.Perfect);
        _feedback.TipFor(HiHatAt(0, 0))!.ShouldEndWith("\nPlayed open, notated closed (pedal)");
        _feedback.RunTally.HiHatOpenClosed.ShouldBe(1);

        _feedback.Settings = JudgingSettings.Normal with { Strictness = Strictness.Strict };
        Start(); // strict: wrong, and the note waits for the right hit
        _feedback.Hit(0, open);
        _feedback.Wrong.ShouldBe(1);
        kit.Read(new MidiMessage(0, 0xB9, 4, 127)); // the pedal closes
        _feedback.Hit(5, kit.Read(MidiMessage.NoteOnMessage(42, 100, 0))!.Played);
        _feedback.Notes[HiHatAt(0, 0)].Rating.ShouldBe(Rating.Perfect);
    }

    [Fact]
    public void The_velocity_indicator_shows_the_dynamic_of_the_last_hit()
    {
        // #49: a bar of 8th hi-hats, the one on beat 3 accented.
        var bar = new Measure
        {
            Notes = [.. Enumerable.Range(0, 8).Select(i => new Note(i * 480, DrumInstrument.HiHat, Dynamic: i == 4 ? Dynamic.Accent : Dynamic.Normal))],
        };
        var song = new Song { Metadata = new SongMetadata("accents"), Measures = [bar] };
        var timeline = new Timeline(song);
        _feedback.Start(song, timeline, timeline.TempoMap, 0);
        for (var i = 0; i < 4; i++)
            _feedback.Hit(i * 250, HiHat, 80);
        _feedback.VelocityText.ShouldBe("Velocity 80 · normal ✓");
        _feedback.Hit(1000, HiHat, 90); // only +12 %: not an accent
        (_feedback.VelocityText, _feedback.VelocityOff).ShouldBe(("Velocity 90 · normal, notated accent", true));
        _feedback.VelocityLevel.ShouldBe(90 / 127.0, 1e-9);
        _feedback.TipFor(new NoteRef(0, bar.Notes[4]))!.ShouldEndWith("\nVelocity 90 · normal, notated accent");
        _feedback.Hit(1250, HiHat, 40); // a ghost where a normal note is notated
        _feedback.VelocityText.ShouldBe("Velocity 40 · ghost, notated normal");
    }

    [Fact]
    public void A_flam_is_judged_with_its_grace_note_and_shown_in_the_tooltip()
    {
        // #50: snare flams on 2 and 4 at 120 BPM (500 and 1500 ms).
        var snare = new MappedPad(DrumInstrument.Snare);
        var bar = new Measure { Notes = [new Note(960, DrumInstrument.Snare, Articulation: Articulation.Flam), new Note(2880, DrumInstrument.Snare, Articulation: Articulation.Flam)] };
        var song = new Song { Metadata = new SongMetadata("flams"), Measures = [bar] };
        var timeline = new Timeline(song);
        _feedback.Start(song, timeline, timeline.TempoMap, 0);
        _feedback.Hit(465, snare); // grace note 35 ms before
        _feedback.Hit(500, snare);
        _feedback.Hit(1500, snare); // no grace note
        _feedback.Advance(2000);

        (_feedback.Perfect, _feedback.Wrong, _feedback.Streak).ShouldBe((2, 0, 2)); // the grace note is neither wrong nor a note
        _feedback.TipFor(new NoteRef(0, bar.Notes[0]))!.ShouldEndWith("\nFlam ✓ · grace note 35 ms before");
        _feedback.TipFor(new NoteRef(0, bar.Notes[1]))!.ShouldEndWith("\nFlam: 0 of 1 grace note(s)");
        _feedback.RunTally.Ornaments.Count.ShouldBe(2);
        _feedback.RunTally.OrnamentScore.ShouldBe(50);
    }

    [Fact]
    public void Wrong_pads_and_unknown_pads_are_wrong_hits_on_the_page()
    {
        Start();
        _feedback.Hit(1000, new MappedPad(DrumInstrument.Ride));
        _feedback.Hit(1100, null);
        _feedback.Wrong.ShouldBe(2);
        _feedback.WrongHits.Select(w => w.Instrument).ShouldBe([DrumInstrument.Ride, null]);
        _feedback.WrongHits[0].Tick.ShouldBe(1920, 0.01); // 1000 ms at 120 BPM
    }

    [Fact]
    public void Hits_during_the_count_in_are_ignored()
    {
        Start(fromTick: 3840); // bar 2 starts at 2000 ms; the count-in plays before it
        _feedback.Hit(1500, HiHat);
        _feedback.Hit(2000 - 20, HiHat); // just early for the first note: judged
        _feedback.Wrong.ShouldBe(0);
        _feedback.Perfect.ShouldBe(1);
    }

    [Fact]
    public void Playing_a_bar_again_clears_its_colours_and_reset_clears_everything()
    {
        Start();
        _feedback.Hit(0, HiHat);
        _feedback.Hit(2000, HiHat);
        _feedback.Stop();
        _feedback.IsActive.ShouldBeFalse();
        var version = _feedback.Version;

        Start(fromTick: 3840); // bar 2 again
        _feedback.Version.ShouldNotBe(version);
        _feedback.Notes.ContainsKey(HiHatAt(0, 0)).ShouldBeTrue();
        _feedback.Notes.ContainsKey(HiHatAt(1, 0)).ShouldBeFalse();
        _feedback.Perfect.ShouldBe(2); // the counters run on until Reset

        _feedback.ResetCommand.Execute(null);
        _feedback.Notes.ShouldBeEmpty();
        _feedback.Perfect.ShouldBe(0);
        _feedback.AccuracyText.ShouldBe("");
    }

    [Fact]
    public void What_the_page_draws_is_kept_with_the_judgements() // #225
    {
        // The page draws from these at every hit, so they are kept up to date instead of copied from Notes each time.
        void ShouldMatchNotes()
        {
            _feedback.HeadRatings.ShouldBe(_feedback.Notes.ToDictionary(n => n.Key, n => (int)n.Value.Rating), ignoreOrder: true);
            _feedback.OffTimeNotes.ShouldBe(OffTimeHeads.Of(_feedback.Notes), ignoreOrder: true);
        }
        var snare = new NoteRef(0, new Note(960, DrumInstrument.Snare));
        var kick = new NoteRef(0, new Note(1920, DrumInstrument.Kick));
        Start();
        _feedback.Hit(5, HiHat); // Perfect
        _feedback.Hit(500 + 90, new MappedPad(DrumInstrument.Snare)); // too late for the hit window: missed, ▶
        _feedback.Hit(1000 - 80, new MappedPad(DrumInstrument.Kick)); // too early: missed, ◀
        _feedback.Hit(1100, new MappedPad(DrumInstrument.Ride)); // wrong
        ShouldMatchNotes();
        _feedback.OffTimeNotes.ShouldBe(new Dictionary<NoteRef, bool> { [snare] = false, [kick] = true }, ignoreOrder: true);
        var cleared = _feedback.WrongHitsCleared;
        _feedback.Hit(1150, new MappedPad(DrumInstrument.Ride));
        _feedback.WrongHits.Count.ShouldBe(2);
        _feedback.WrongHitsCleared.ShouldBe(cleared); // only added: the page places just the new one

        Start(fromTick: 961); // played again from after the snare: the kick and the wrong hits go
        ShouldMatchNotes();
        _feedback.OffTimeNotes.Keys.ShouldBe([snare]);
        _feedback.WrongHits.ShouldBeEmpty();
        _feedback.WrongHitsCleared.ShouldNotBe(cleared);

        _feedback.ResetCommand.Execute(null);
        _feedback.HeadRatings.ShouldBeEmpty();
        _feedback.OffTimeNotes.ShouldBeEmpty();
    }

    [Fact]
    public void Stopped_judging_ignores_hits()
    {
        _feedback.Hit(0, HiHat);
        _feedback.Perfect.ShouldBe(0);
    }

    [Fact]
    public void A_seamless_loop_is_judged_round_after_round_across_the_jump_back()
    {
        // #41: bar 2 (2000–4000 ms) loops; song time jumps back from 4000 to 2000 ms at its end.
        var rounds = new List<JudgingTally>();
        _feedback.RoundCompleted += rounds.Add;
        _feedback.Start(_song, _timeline, _timeline.TempoMap, 3840, new LoopRange(3840, 7680, Seamless: true));
        var bar = ExpectedNote.From(_timeline, _timeline.TempoMap, 3840, 7680);
        foreach (var n in bar)
        {
            _feedback.Advance(n.TimeMs - 30);
            _feedback.Hit(n.TimeMs, new MappedPad(n.Instrument));
        }
        _feedback.Advance(3950);
        _feedback.Hit(3950, HiHat); // 50 ms early for the hi-hat on 1 of the next round, before the jump back
        rounds.ShouldHaveSingleItem().Perfect.ShouldBe(13);

        foreach (var n in bar.Where(n => n.Instrument != DrumInstrument.Snare && !(n.TimeMs == 2000 && n.Instrument == DrumInstrument.HiHat)))
        {
            _feedback.Advance(n.TimeMs - 30); // after the jump back: the transport says 2000 ms again
            if (n.TimeMs == 2750)
                _feedback.Hit(2600, new MappedPad(DrumInstrument.Tom1)); // wrong, drawn in the loop's bar
            _feedback.Hit(n.TimeMs, new MappedPad(n.Instrument));
        }
        _feedback.Advance(3960);

        rounds.Count.ShouldBe(2);
        (rounds[1].Perfect, rounds[1].Early, rounds[1].Missed, rounds[1].Wrong).ShouldBe((10, 1, 2, 1)); // the snares not played
        rounds[1].IsClean().ShouldBeFalse();
        _feedback.Notes[new NoteRef(1, new Note(960, DrumInstrument.Snare))].Rating.ShouldBe(Rating.Missed);
        _feedback.WrongHits.ShouldHaveSingleItem().Tick.ShouldBe(4992, 1);
    }

    [Fact]
    public void Rounds_that_miss_their_last_note_are_reported_with_the_miss()
    {
        // #130: round after round of a seamless loop, every note but the last one hit, as the transport plays it.
        var rounds = new List<JudgingTally>();
        _feedback.RoundCompleted += rounds.Add;
        _feedback.Start(_song, _timeline, _timeline.TempoMap, 3840, new LoopRange(3840, 7680, Seamless: true));
        var bar = ExpectedNote.From(_timeline, _timeline.TempoMap, 3840, 7680);
        var last = bar.Max(n => n.TimeMs);
        for (var r = 0; r < 4; r++)
            for (var t = 2000.0; t < 4000; t += 16)
            {
                _feedback.Advance(t - 30);
                foreach (var n in bar.Where(n => n.TimeMs >= t && n.TimeMs < t + 16 && n.TimeMs != last))
                    _feedback.Hit(n.TimeMs, new MappedPad(n.Instrument));
            }
        rounds.Count.ShouldBe(4);
        rounds.ShouldAllBe(r => r.Missed == 1 && r.Perfect == 12);
    }

    [Fact]
    public void A_tempo_change_keeps_the_notes_already_decided()
    {
        // #130: the last note of a clean round is hit 20 ms early; the tempo trainer raises the tempo at once, and judging goes on
        // from where the transport is, still before that note. It stays Perfect: it is not judged again (and missed).
        var rounds = new List<JudgingTally>();
        var loop = new LoopRange(3840, 7680, Seamless: true);
        _feedback.RoundCompleted += rounds.Add;
        _feedback.Start(_song, _timeline, _timeline.TempoMap, 3840, loop);
        var bar = ExpectedNote.From(_timeline, _timeline.TempoMap, 3840, 7680);
        foreach (var n in bar)
        {
            _feedback.Advance(n.TimeMs - 30);
            _feedback.Hit(n.TimeMs - (n.TimeMs == 3750 ? 20 : 0), new MappedPad(n.Instrument));
        }
        rounds.ShouldHaveSingleItem().Perfect.ShouldBe(13);
        var lastHiHat = new NoteRef(1, new Note(7 * 480, DrumInstrument.HiHat));
        _feedback.Notes[lastHiHat].Rating.ShouldBe(Rating.Perfect);

        var faster = _timeline.TempoMap.Scaled(1.1);
        _feedback.Start(_song, _timeline, faster, (long)Math.Ceiling(faster.ToTicks(3.735 / 1.1)), loop, resume: true); // 15 ms before it
        _feedback.Advance(4000 / 1.1 - 30);
        _feedback.Notes[lastHiHat].Rating.ShouldBe(Rating.Perfect);
        _feedback.Missed.ShouldBe(0);
    }

    [Fact]
    public void Rounds_after_a_tempo_change_in_the_middle_of_a_loop_are_judged_at_the_new_tempo()
    {
        // #130: the tempo goes up in the middle of the second round; the transport goes on at the new tempo and jumps back at the
        // loop end as before. The rounds after it are judged like the first one.
        var rounds = new List<JudgingTally>();
        var loop = new LoopRange(3840, 7680, Seamless: true);
        _feedback.RoundCompleted += rounds.Add;
        _feedback.Start(_song, _timeline, _timeline.TempoMap, 3840, loop);
        void Play(TempoMap map, double fromMs, double untilMs)
        {
            var bar = ExpectedNote.From(_timeline, map, 3840, 7680);
            for (var t = fromMs; t < untilMs; t += 5)
            {
                _feedback.Advance(t - 30);
                foreach (var n in bar.Where(n => n.TimeMs >= t && n.TimeMs < t + 5))
                    _feedback.Hit(n.TimeMs, new MappedPad(n.Instrument));
            }
        }
        Play(_timeline.TempoMap, 2000, 4000);
        Play(_timeline.TempoMap, 2000, 3000);
        var faster = _timeline.TempoMap.Scaled(1.1);
        _feedback.Start(_song, _timeline, faster, (long)Math.Ceiling(faster.ToTicks(3.0 / 1.1)), loop, resume: true);
        Play(faster, 3000 / 1.1, 4000 / 1.1);
        Play(faster, 2000 / 1.1, 4000 / 1.1);
        Play(faster, 2000 / 1.1, 4000 / 1.1);

        rounds.Count.ShouldBe(3); // the first, and two at the new tempo; the one the change came in is not complete
        rounds.ShouldAllBe(r => r.Perfect == 13 && r.Missed == 0 && r.Wrong == 0);
        _feedback.Missed.ShouldBe(0);
        _feedback.Wrong.ShouldBe(0);
    }

    [Fact]
    public void After_a_tempo_change_a_note_still_open_just_behind_can_be_hit()
    {
        // #130: a note the transport just passed (a late hit is still on its way) stays open across the tempo change.
        _feedback.Start(_song, _timeline, _timeline.TempoMap, 0);
        _feedback.Advance(500 - 30); // the hi-hat at 500 ms is not decided yet
        var faster = _timeline.TempoMap.Scaled(1.1);
        _feedback.Start(_song, _timeline, faster, (long)Math.Ceiling(faster.ToTicks(0.51 / 1.1)), resume: true);
        _feedback.Hit(500 / 1.1 + 25, HiHat);
        _feedback.Notes[new NoteRef(0, new Note(960, DrumInstrument.HiHat))].Rating.ShouldBe(Rating.Perfect);
        _feedback.Notes[new NoteRef(0, new Note(480, DrumInstrument.HiHat))].Rating.ShouldBe(Rating.Missed); // decided before: stays
        _feedback.Missed.ShouldBe(3); // the hi-hat and kick on 1 and the hi-hat at 250 ms, each once
    }

    [Fact]
    public void A_loop_round_started_inside_is_not_reported()
    {
        var rounds = new List<JudgingTally>();
        _feedback.RoundCompleted += rounds.Add;
        _feedback.Start(_song, _timeline, _timeline.TempoMap, 1920, new LoopRange(0, 3840, Seamless: false));
        _feedback.FinishRound();
        rounds.ShouldBeEmpty(); // judging began halfway through the bar
        _feedback.Start(_song, _timeline, _timeline.TempoMap, 0, new LoopRange(0, 3840, Seamless: false));
        _feedback.FinishRound();
        rounds.ShouldHaveSingleItem().Missed.ShouldBe(13);
    }
}

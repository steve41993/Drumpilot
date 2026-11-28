using Drumpilot.Core.Editing;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Editing;

/// <summary>#72: a take recorded from the kit, quantized into the bars it was played in.</summary>
public class KitTakeTests
{
    private const long Q = Ticks.PerQuarter, Bar = 4 * Q;

    private static Song Song(params Measure[] measures) => new() { Metadata = new SongMetadata("t"), Measures = measures };

    private static TakeHit Hit(double tick, DrumInstrument instrument, int velocity = 90, Dynamic dynamic = Dynamic.Normal) =>
        new(tick, new Note(0, instrument, Dynamic: dynamic), velocity);

    private static IEnumerable<(long Offset, DrumInstrument Instrument)> Notes(Measure m) => m.Notes.Select(n => (n.Offset, n.Instrument));

    [Fact]
    public void Hits_snap_to_the_grid_and_an_early_hit_lands_on_the_next_downbeat()
    {
        var take = KitTake.Apply(Song(new Measure(), new Measure()),
        [
            Hit(12, DrumInstrument.Kick), Hit(250, DrumInstrument.HiHat), Hit(Q - 20, DrumInstrument.Snare), Hit(3 * Q + 700, DrumInstrument.HiHat),
            Hit(Bar - 25, DrumInstrument.Crash1), // played a little early: beat 1 of bar 2
        ], 0, 2 * Bar, GridResolution.Sixteenth, triplets: false, replace: true);

        Notes(take.Song.Measures[0]).ShouldBe([(0, DrumInstrument.Kick), (240, DrumInstrument.HiHat), (Q, DrumInstrument.Snare), (3 * Q + 720, DrumInstrument.HiHat)]);
        Notes(take.Song.Measures[1]).ShouldBe([(0, DrumInstrument.Crash1)]);
        (take.FirstBar, take.LastBar, take.Notes).ShouldBe((0, 1, 5));
    }

    [Fact]
    public void A_beat_whose_hits_fit_triplets_clearly_better_becomes_a_triplet_beat()
    {
        // Beat 1 shuffled (on the beat and on the third triplet), beat 2 straight sixteenths, both a little off.
        var take = KitTake.Apply(Song(new Measure()),
        [
            Hit(5, DrumInstrument.HiHat), Hit(650, DrumInstrument.HiHat),
            Hit(Q - 8, DrumInstrument.HiHat), Hit(Q + 250, DrumInstrument.HiHat), Hit(Q + 470, DrumInstrument.HiHat), Hit(Q + 730, DrumInstrument.HiHat),
        ], 0, Bar, GridResolution.Sixteenth, triplets: false, replace: true);

        take.Song.Measures[0].Notes.Select(n => n.Offset).ShouldBe([0, 640, Q, Q + 240, Q + 480, Q + 720]);
        var steps = StepGrid.Steps(take.Song.Measures[0], GridResolution.Sixteenth);
        steps.Where(s => s.Beat == 0).ShouldAllBe(s => s.IsTriplet);
        steps.Where(s => s.Beat == 1).ShouldAllBe(s => !s.IsTriplet);
    }

    [Fact]
    public void The_grid_resolution_sets_the_steps()
    {
        var take = KitTake.Apply(Song(new Measure()), [Hit(130, DrumInstrument.Snare), Hit(Q + 370, DrumInstrument.Snare)], 0, Bar,
            GridResolution.ThirtySecond, triplets: false, replace: true);
        take.Song.Measures[0].Notes.Select(n => n.Offset).ShouldBe([120, Q + 360]);
        var eighths = KitTake.Apply(Song(new Measure()), [Hit(130, DrumInstrument.Snare), Hit(Q + 430, DrumInstrument.Snare)], 0, Bar,
            GridResolution.Eighth, triplets: false, replace: true);
        eighths.Song.Measures[0].Notes.Select(n => n.Offset).ShouldBe([0, Q + 480]);
    }

    [Fact]
    public void Replace_clears_the_time_the_take_passed_and_Add_keeps_what_is_there()
    {
        var groove = SampleSongs.Groove();
        var song = Song(groove, groove);
        // Played from bar 1 to the middle of bar 2: a crash on beat 1 of bar 2.
        var hits = new[] { Hit(Bar + 3, DrumInstrument.Crash1) };

        var replaced = KitTake.Apply(song, hits, Bar, Bar + 2 * Q, GridResolution.Sixteenth, false, replace: true);
        replaced.Song.Measures[0].ShouldBe(groove); // before the take
        Notes(replaced.Song.Measures[1]).ShouldBe([(0, DrumInstrument.Crash1), .. Notes(groove).Where(n => n.Offset >= 2 * Q)]);

        var added = KitTake.Apply(song, hits, Bar, Bar + 2 * Q, GridResolution.Sixteenth, false, replace: false);
        Notes(added.Song.Measures[1]).ToList().ShouldBe([.. Notes(groove), (0L, DrumInstrument.Crash1)], ignoreOrder: true);
    }

    [Fact]
    public void Two_hits_of_one_pad_on_one_step_keep_the_louder_and_its_dynamic()
    {
        var take = KitTake.Apply(Song(new Measure()),
            [Hit(10, DrumInstrument.Snare, 40, Dynamic.Ghost), Hit(30, DrumInstrument.Snare, 120, Dynamic.Accent)], 0, Bar,
            GridResolution.Sixteenth, false, true);
        take.Song.Measures[0].Notes.ShouldHaveSingleItem().Dynamic.ShouldBe(Dynamic.Accent);
    }

    [Fact]
    public void The_count_in_is_left_out_and_a_take_past_the_end_adds_bars()
    {
        var song = Song(new Measure { TimeSignature = new TimeSignature(3, 4) });
        var take = KitTake.Apply(song,
            [Hit(-Q, DrumInstrument.Snare), Hit(-200, DrumInstrument.Snare), Hit(-60, DrumInstrument.Kick), Hit(3 * Q + 10, DrumInstrument.Snare), Hit(7 * Q, DrumInstrument.Kick)],
            0, 8 * Q, GridResolution.Sixteenth, false, true);

        take.Song.Measures.Count.ShouldBe(3); // up to the last hit's bar, not the empty rest
        take.Song.Measures.ShouldAllBe(m => m.TimeSignature == new TimeSignature(3, 4));
        Notes(take.Song.Measures[0]).ShouldBe([(0, DrumInstrument.Kick)]);
        Notes(take.Song.Measures[1]).ShouldBe([(0, DrumInstrument.Snare)]);
        Notes(take.Song.Measures[2]).ShouldBe([(Q, DrumInstrument.Kick)]);
        KitTake.ForPlayback(song, replace: true, extraBars: 4).Measures.Count.ShouldBe(5);
    }

    [Fact]
    public void A_repeated_bar_gets_the_hits_of_every_pass()
    {
        // Bar 1 repeated: played bars 1, 1, 2.
        var song = Song(new Measure { RepeatStart = true, RepeatCount = 2 }, new Measure());
        var take = KitTake.Apply(song, [Hit(0, DrumInstrument.Kick), Hit(Bar + Q, DrumInstrument.Snare), Hit(2 * Bar, DrumInstrument.Crash1)],
            0, 3 * Bar, GridResolution.Sixteenth, false, true);
        Notes(take.Song.Measures[0]).ShouldBe([(0, DrumInstrument.Kick), (Q, DrumInstrument.Snare)]);
        Notes(take.Song.Measures[1]).ShouldBe([(0, DrumInstrument.Crash1)]);
        take.Song.Measures.Count.ShouldBe(2);
    }

    [Fact]
    public void A_take_without_changes_leaves_the_song_and_the_editor_takes_a_take_as_one_undo_step()
    {
        var song = Song(SampleSongs.Groove());
        KitTake.Apply(song, [], 0, Bar, GridResolution.Sixteenth, false, replace: false).Song.ShouldBeSameAs(song);

        var editor = new SongEditor(song);
        var take = KitTake.Apply(song, [Hit(0, DrumInstrument.Crash1), Hit(Bar + 5, DrumInstrument.Crash1)], 0, 2 * Bar, GridResolution.Sixteenth, false, true);
        editor.Replace(take.Song, take.LastBar);
        (editor.Song.Measures.Count, editor.MeasureIndex).ShouldBe((2, 1));
        editor.Undo();
        editor.Song.ShouldBeSameAs(song);
    }
}

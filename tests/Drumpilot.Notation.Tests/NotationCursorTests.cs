using Drumpilot.Core.Music;
using Drumpilot.Notation;

namespace Drumpilot.Notation.Tests;

public class NotationCursorTests
{
    private const long Q = Ticks.PerQuarter;

    // Bar 1 repeated twice, then bar 2: played order 0, 0, 1.
    private static readonly Song Song = new()
    {
        Metadata = new SongMetadata("Cursor", "Test"),
        Measures =
        [
            new Measure { RepeatStart = true, RepeatCount = 2, Notes = [new Note(0, DrumInstrument.Kick), new Note(2 * Q, DrumInstrument.Snare)] },
            new Measure { Notes = [new Note(Q, DrumInstrument.Snare)] },
        ],
    };

    private static readonly LayoutRect Staff1 = new(100, 50, 300, 40);
    private static readonly LayoutRect Staff2 = new(400, 50, 300, 40);

    private static readonly NotationLayout Layout = new(800, 200, [],
        [new MeasureLayout(0, Staff1), new MeasureLayout(1, Staff2)],
        [new BeatLayout(0, 0, 130, Staff1), new BeatLayout(0, 2 * Q, 250, Staff1), new BeatLayout(1, Q, 480, Staff2)],
        [], []);

    private readonly Timeline _timeline = new(Song);

    [Fact]
    public void The_cursor_moves_linearly_between_the_drawn_beats()
    {
        Locate(0).X.ShouldBe(130);
        Locate(Q).X.ShouldBe(190); // halfway between beat 1 (130) and beat 3 (250)
        Locate(2 * Q).X.ShouldBe(250);
        Locate(4 * Q - 1).X.ShouldBe(392, 0.1); // towards the bar's right edge (400 − 8)
    }

    [Fact]
    public void Repeats_go_back_to_the_written_bar_and_count_on()
    {
        var second = Locate(4 * Q + Q);
        second.MeasureIndex.ShouldBe(0);
        second.PlayedIndex.ShouldBe(1);
        second.X.ShouldBe(190);
        var third = Locate(8 * Q);
        third.MeasureIndex.ShouldBe(1);
        third.PlayedIndex.ShouldBe(2);
        third.X.ShouldBe(412); // no beat on 1: from the bar's left edge (400 + 12) towards the beat on 2
        third.Staff.ShouldBe(Staff2);
    }

    [Fact]
    public void Before_the_song_the_cursor_waits_at_the_first_bar() =>
        NotationCursor.PlayedAt(_timeline, -2 * Q).ShouldBe(0);

    [Fact]
    public void The_last_stretch_of_a_bar_leads_to_the_first_beat_of_the_next_bar_in_the_system()
    {
        // The second pass of bar 1 is followed by bar 2 right of it: no jump at the barline. The first pass repeats: to the edge.
        Locate(8 * Q - 1).X.ShouldBe(412, 0.2); // from the beat on 3 (250) to bar 2's start (400 + 12)
        Locate(8 * Q).X.ShouldBe(412);
    }

    [Fact]
    public void Smoothing_evens_the_pace_but_not_across_a_repeat()
    {
        Smooth(Q).X.ShouldBe(190, 0.01); // where it moves evenly anyway
        Smooth(2 * Q).X.ShouldBe(Locate(2 * Q).X, 3); // close to the note at its time
        var afterRepeat = Smooth(4 * Q); // the second pass starts: earlier samples (the end of the first pass) do not count
        afterRepeat.X.ShouldBeInRange(130, 160);
        afterRepeat.PlayedIndex.ShouldBe(1);
    }

    [Theory]
    [InlineData(NotationLayoutMode.Page)]
    [InlineData(NotationLayoutMode.Horizontal)]
    public void On_a_rendered_song_the_smoothed_cursor_neither_jumps_nor_jerks(NotationLayoutMode mode)
    {
        // Owner feedback on #45: frame by frame (60 fps at 96 BPM), within a system and between repeats.
        var song = SampleSongs.RockGrooveWithFill();
        var timeline = new Timeline(song);
        var layout = NotationRenderer.Render(song, new NotationOptions(1200, Mode: mode));
        var perFrame = Q * 96.0 / 60 / 60;
        var steps = new List<double>();
        CursorPosition? last = null;
        for (var tick = 0.0; tick < timeline.TotalTicks; tick += perFrame)
        {
            var p = NotationCursor.LocateSmooth(layout, timeline, song, tick, Q)!;
            if (last is not null)
                steps.Add(p.Staff.Y == last.Staff.Y && p.MeasureIndex - last.MeasureIndex == p.PlayedIndex - last.PlayedIndex ? p.X - last.X : double.NaN); // NaN: a new system or a repeat
            last = p;
        }
        steps.Where(s => !double.IsNaN(s)).ShouldAllBe(s => s >= 0 && s < 8); // no jump and never back within a system
        var changes = steps.Zip(steps.Skip(1), (a, b) => Math.Abs(b - a)).Where(c => !double.IsNaN(c)).ToList();
        changes.Max().ShouldBeLessThan(0.6); // the speed changes gradually (px per frame, from frame to frame) // the speed changes gradually (px per frame, from frame to frame)
    }

    [Fact]
    public void At_the_start_of_a_run_the_smoothed_cursor_is_on_its_bar()
    {
        // Owner feedback on #129: no averaging over the time before the song or the start bar.
        NotationCursor.LocateSmooth(Layout, _timeline, Song, 0, Q)!.X.ShouldBe(130);
        NotationCursor.LocateSmooth(Layout, _timeline, Song, 8 * Q, Q, fromTick: 8 * Q)!.X.ShouldBe(412);
        NotationCursor.LocateSmooth(Layout, _timeline, Song, 8 * Q + Q / 8, Q, fromTick: 8 * Q)!.X.ShouldBe(Locate(8 * Q + Q / 8).X, 0.5); // builds up
    }

    [Fact]
    public void The_smoothed_cursor_of_a_frame_allocates_only_its_result()
    {
        // #206: it runs every frame (17 positions); the layout's index is built once, then a position allocates nothing but itself.
        Smooth(Q).X.ShouldBe(Smooth(Q).X);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            Smooth(Q + i);
        (GC.GetAllocatedBytesForCurrentThread() - before).ShouldBeLessThan(100 * 200); // a CursorPosition (≈ 70 bytes) each
    }

    private CursorPosition Smooth(double tick) => NotationCursor.LocateSmooth(Layout, _timeline, Song, tick, Q)!;

    private CursorPosition Locate(double tick) => NotationCursor.Locate(Layout, _timeline, Song, tick)!;
}

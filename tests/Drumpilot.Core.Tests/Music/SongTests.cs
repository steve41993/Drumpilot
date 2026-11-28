using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Music;

public class SongTests
{
    private const long Eighth = Ticks.PerQuarter / 2;

    /// <summary>8th hi-hat, snare on 2 and 4, kick on 1 and 3.</summary>
    private static Measure Groove() => new()
    {
        Notes = Enumerable.Range(0, 8).Select(i => new Note(i * Eighth, DrumInstrument.HiHat))
            .Concat([new Note(960, DrumInstrument.Snare), new Note(2880, DrumInstrument.Snare, Dynamic: Dynamic.Accent)])
            .Concat([new Note(0, DrumInstrument.Kick), new Note(1920, DrumInstrument.Kick)])
            .ToArray(),
    };

    private static Song SampleSong() => new()
    {
        Metadata = new SongMetadata("Spike Groove", "Test") { Tags = ["Rock", "Beginner"] },
        InitialTempoBpm = 80,
        Measures =
        [
            Groove() with { RepeatStart = true },
            Groove() with { RepeatCount = 2 },
            new Measure
            {
                TimeSignature = new TimeSignature(7, 8),
                TempoMarks = [new TempoMark(0, 100)],
                Notes =
                [
                    new Note(0, DrumInstrument.Crash1, Articulation: Articulation.Choke),
                    new Note(0, DrumInstrument.Kick),
                    new Note(480, DrumInstrument.Snare, Zone.Rim, Dynamic.Ghost, Articulation.Flam, Sticking.Left),
                    new Note(960, DrumInstrument.HiHat, Articulation: Articulation.Open),
                ],
            },
        ],
        Sections = [new Section("Verse", 0, 1), new Section("Fill", 2, 2)],
    };

    [Fact]
    public void Notes_are_kept_sorted_by_offset()
    {
        var m = new Measure { Notes = [new Note(960, DrumInstrument.Snare), new Note(0, DrumInstrument.Kick)] };
        m.Notes.Select(n => n.Offset).ShouldBe([0L, 960L]);
    }

    [Fact]
    public void Valid_song_has_no_problems() =>
        SampleSong().Validate().ShouldBeEmpty();

    [Fact]
    public void Note_outside_its_measure_is_reported()
    {
        var song = SampleSong() with { Sections = [], Measures = [new Measure { TimeSignature = new TimeSignature(3, 4), Notes = [new Note(2880, DrumInstrument.Kick)] }] };
        song.Validate().ShouldHaveSingleItem().ShouldContain("measure 1");
    }

    [Fact]
    public void Invalid_section_and_repeat_count_are_reported()
    {
        var song = SampleSong() with { Sections = [new Section("Broken", 2, 5)], Measures = [new Measure { RepeatCount = 1 }] };
        song.Validate().Count().ShouldBe(2);
    }

    [Fact]
    public void Written_start_ticks_ignore_repeats()
    {
        var song = SampleSong();
        song.WrittenStartTick(0).ShouldBe(0);
        song.WrittenStartTick(2).ShouldBe(2 * 3840);
    }

    [Fact]
    public void Timeline_resolves_repeats_and_tempo_changes()
    {
        var timeline = SampleSong().Timeline();

        // Played: 1 2 1 2 3 → 4 bars of 4/4 at 80 BPM (3 s each) + one 7/8 bar at 100 BPM.
        timeline.Measures.Select(m => m.WrittenIndex).ShouldBe([0, 1, 0, 1, 2]);
        timeline.TotalTicks.ShouldBe(4 * 3840 + 3360);
        timeline.DurationSeconds.ShouldBe(4 * 3.0 + 3.5 * 0.6, 1e-9);

        var notes = timeline.Notes().ToList();
        notes.Count.ShouldBe(4 * 12 + 4);
        notes.ShouldBeInOrder(SortDirection.Ascending, Comparer<TimedNote>.Create((a, b) => a.Tick.CompareTo(b.Tick)));

        // Snare on beat 2 of the third played bar (= bar 1, second time): 2 bars × 3 s + 0.75 s.
        var snare = notes.Single(n => n.Measure.PlayedIndex == 2 && n.Note.Instrument == DrumInstrument.Snare && n.Note.Offset == 960);
        snare.Measure.Occurrence.ShouldBe(2);
        snare.Seconds.ShouldBe(6.75, 1e-9);

        // Ghost flam in the 7/8 bar at 100 BPM: 12 s + one 8th (0.3 s).
        notes.Single(n => n.Note.Articulation.HasFlag(Articulation.Flam)).Seconds.ShouldBe(12.3, 1e-9);
    }

    [Theory]
    [InlineData(DrumInstrument.Kick, InstrumentGroup.Kick)]
    [InlineData(DrumInstrument.HiHatPedal, InstrumentGroup.HiHat)]
    [InlineData(DrumInstrument.FloorTom, InstrumentGroup.Toms)]
    [InlineData(DrumInstrument.China, InstrumentGroup.Crashes)]
    [InlineData(DrumInstrument.Ride, InstrumentGroup.Ride)]
    [InlineData(DrumInstrument.Cowbell, InstrumentGroup.Other)]
    public void Instruments_belong_to_groups(DrumInstrument instrument, InstrumentGroup group) =>
        instrument.Group().ShouldBe(group);

    [Fact]
    public void Only_kick_and_hi_hat_pedal_are_played_with_the_feet() =>
        Enum.GetValues<DrumInstrument>().Where(i => i.IsPlayedWithFeet()).ShouldBe([DrumInstrument.HiHatPedal, DrumInstrument.Kick], ignoreOrder: true);
}

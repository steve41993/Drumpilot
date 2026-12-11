using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests;

/// <summary>#142: the drumless intro plays again before an imported song.</summary>
public class SongIntroTests
{
    private static readonly Song Song = new()
    {
        Metadata = new SongMetadata("t"),
        InitialTempoBpm = 120,
        Measures = [SampleSongs.Groove(), SampleSongs.Groove()],
        Sections = [new Section("Verse", 0, 1)],
    };

    // Two bars at 60 BPM, the first one repeated: three played bars of 4 s.
    private static readonly Song Intro = new()
    {
        Metadata = new SongMetadata(""),
        InitialTempoBpm = 60,
        Measures = [new Measure { RepeatStart = true, RepeatCount = 2, Notes = [new Note(0, DrumInstrument.Kick)] }, new Measure()],
        Sections = [new Section("Intro", 0, 1)],
    };

    [Fact]
    public void The_intro_bars_come_first_empty_and_the_song_keeps_its_tempo()
    {
        var song = SongIntro.Prepend(Song, Intro);
        song.Measures.Count.ShouldBe(4);
        song.Measures[0].Notes.ShouldBeEmpty();
        song.Measures[0].RepeatCount.ShouldBe(2);
        song.InitialTempoBpm.ShouldBe(60);
        song.Measures[2].TempoMarks.ShouldBe([new TempoMark(0, 120)]);
        song.Measures[2].Notes.ShouldBe(Song.Measures[0].Notes);
        song.Sections.ShouldBe([new Section("Intro", 0, 1), new Section("Verse", 2, 3)]);

        var timeline = new Timeline(song);
        timeline.Measures.Count.ShouldBe(5);
        timeline.TempoMap.ToSeconds(timeline.Measures[3].StartTick).ShouldBe(12, 0.001);
        timeline.TempoMap.ToSeconds(timeline.Measures[4].StartTick).ShouldBe(14, 0.001);
    }

    [Fact]
    public void A_repeat_that_starts_in_the_intro_goes_back_into_it()
    {
        // #232, "Still Loving You": the repeat starts in the drumless intro (bar 2), its end and both endings are in the song.
        var intro = new Song { Metadata = new SongMetadata(""), InitialTempoBpm = 120, Measures = [new Measure(), new Measure { RepeatStart = true }] };
        var song = Song with
        {
            Measures = [SampleSongs.Groove(), SampleSongs.Groove() with { Volta = [1] }, SampleSongs.Groove() with { RepeatCount = 2 },
                SampleSongs.Groove() with { Volta = [2] }, SampleSongs.Groove()],
            Sections = [],
        };
        PlayOrder.Build(SongIntro.Prepend(song, intro).Measures).Select(m => m.WrittenIndex + 1)
            .ShouldBe([1, 2, 3, 4, 5, 2, 3, 6, 7]);
    }

    [Fact]
    public void The_length_of_the_intro_counts_its_repeats_and_the_speed()
    {
        SongIntro.Length(Intro).ShouldBe((3, 12000.0));
        SongIntro.Length(Intro, 2).ShouldBe((3, 6000.0));
        SongIntro.Prepend(Song, Intro with { Measures = [] }).ShouldBeSameAs(Song);
    }
}

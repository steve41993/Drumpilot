using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Music;

/// <summary>#55: a part of a song as an exercise of its own.</summary>
public class SongExcerptTests
{
    [Fact]
    public void The_bars_are_copied_and_played_straight()
    {
        // The sample: Groove (bars 1–2, repeated) and Fill (bars 3–4).
        var song = SampleSongs.RockGrooveWithFill();
        var fill = SongExcerpt.Of(song, 2, 3, "Fill exercise");
        fill.Metadata.Title.ShouldBe("Fill exercise");
        fill.Metadata.Artist.ShouldBe(song.Metadata.Artist);
        fill.Measures.Count.ShouldBe(2);
        fill.Measures[0].Notes.ShouldBe(song.Measures[2].Notes);
        fill.Sections.ShouldBe([new Section("Fill", 0, 1)]);
        fill.InitialTempoBpm.ShouldBe(96);

        var groove = SongExcerpt.Of(song, 0, 1, "Groove exercise");
        groove.Measures.ShouldAllBe(m => !m.RepeatStart && m.RepeatCount == 0); // no repeat: one pass of the two bars
        new Timeline(groove).Measures.Count.ShouldBe(2);
    }

    [Fact]
    public void The_tempo_is_the_one_at_the_first_bar()
    {
        var song = new Song
        {
            Metadata = new SongMetadata("t"), InitialTempoBpm = 90,
            Measures = [new Measure(), new Measure { TempoMarks = [new TempoMark(0, 120)] }, new Measure()],
        };
        SongExcerpt.Of(song, 2, 2, "x").InitialTempoBpm.ShouldBe(120);
        SongExcerpt.TempoAt(song, 0).ShouldBe(90);
        SongExcerpt.Of(song, 2, 9, "x").Measures.Count.ShouldBe(1); // clamped to the song
    }
}

using Drumpilot.Core.Music;

namespace Drumpilot.Notation.Tests;

/// <summary>Hi-hat "o"/"+" and sticking, drawn by Drumpilot on top of alphaTab (#92).</summary>
public class AnnotationTests
{
    private const long Q = Ticks.PerQuarter;
    private const long E = Q / 2;

    private static NotationLayout Render(Song song, StickingPlacement sticking = StickingPlacement.Below) =>
        NotationRenderer.Render(song, new NotationOptions(1300, BarsPerRow: 2, Sticking: sticking));

    private static Song SongOf(params Measure[] measures) => new() { Metadata = new SongMetadata("t"), Measures = measures };

    private static IEnumerable<(string Text, int Measure, long Offset)> Marks(NotationLayout layout, AnnotationKind kind) =>
        layout.Annotations.Where(a => a.Kind == kind).Select(a => (a.Text, a.MeasureIndex, a.Offset));

    [Fact]
    public void Open_hi_hat_gets_o_and_the_next_closed_hit_gets_plus()
    {
        var layout = Render(SongOf(new Measure
        {
            Notes = [new Note(0, DrumInstrument.HiHat), new Note(E, DrumInstrument.HiHat, Articulation: Articulation.Open),
                new Note(Q, DrumInstrument.HiHat), new Note(Q + E, DrumInstrument.HiHat)],
        }));
        Marks(layout, AnnotationKind.HiHatOpen).ShouldBe([("o", 0, E)]);
        Marks(layout, AnnotationKind.HiHatClose).ShouldBe([("+", 0, Q)]); // only the first closing hit
    }

    [Fact]
    public void Hi_hat_foot_closes_and_the_plus_works_across_measures()
    {
        var layout = Render(SongOf(
            new Measure { Notes = [new Note(3 * Q + E, DrumInstrument.HiHat, Articulation: Articulation.Open)] },
            new Measure { Notes = [new Note(Q, DrumInstrument.HiHatPedal), new Note(Q, DrumInstrument.Snare)] }));
        Marks(layout, AnnotationKind.HiHatClose).ShouldBe([("+", 1, Q)]);
    }

    [Fact]
    public void Half_open_needs_a_close_but_shows_no_o()
    {
        var layout = Render(SongOf(new Measure
        {
            Notes = [new Note(0, DrumInstrument.HiHat, Articulation: Articulation.HalfOpen), new Note(E, DrumInstrument.HiHat)],
        }));
        Marks(layout, AnnotationKind.HiHatOpen).ShouldBeEmpty();
        Marks(layout, AnnotationKind.HiHatClose).ShouldBe([("+", 0, E)]);
    }

    [Fact]
    public void Explicit_closed_flag_shows_plus_without_a_preceding_open() =>
        Marks(Render(SongOf(new Measure { Notes = [new Note(Q, DrumInstrument.HiHat, Articulation: Articulation.Closed)] })), AnnotationKind.HiHatClose)
            .ShouldBe([("+", 0, Q)]);

    [Fact]
    public void Closed_hi_hat_without_open_before_gets_no_plus() =>
        Render(SongOf(SampleSongs.Groove())).Annotations.ShouldBeEmpty();

    [Fact]
    public void Sticking_letters_follow_the_notes()
    {
        var layout = Render(SampleSongs.AllSymbols());
        var sticking = layout.Annotations.Where(a => a.Kind == AnnotationKind.Sticking).OrderBy(a => a.MeasureIndex).ThenBy(a => a.Offset).ToList();
        string.Concat(sticking.Select(a => a.Text)).ShouldBe("RLRRLRLLRLRRLRLL" + "RL");
    }

    [Theory]
    [InlineData(StickingPlacement.Below)]
    [InlineData(StickingPlacement.Above)]
    public void Sticking_row_never_overlaps_the_notes(StickingPlacement placement)
    {
        var layout = Render(SampleSongs.AllSymbols(), placement);
        foreach (var a in layout.Annotations.Where(a => a.Kind == AnnotationKind.Sticking))
        {
            var system = layout.Notes.Where(n => n.Note.MeasureIndex / 2 == a.MeasureIndex / 2).ToList(); // 2 bars per row
            if (placement == StickingPlacement.Below)
                a.Y.ShouldBeGreaterThan(system.Max(n => n.Head.Bottom));
            else
                a.Y.ShouldBeLessThan(system.Min(n => n.Head.Y));
        }
    }

    [Fact]
    public void Hi_hat_symbols_sit_above_the_sticking_when_sticking_is_above()
    {
        var song = SongOf(new Measure
        {
            Notes = [new Note(0, DrumInstrument.HiHat, Articulation: Articulation.Open, Sticking: Sticking.Right), new Note(E, DrumInstrument.HiHat, Sticking: Sticking.Left)],
        });
        var layout = Render(song, StickingPlacement.Above);
        var hiHatRow = layout.Annotations.Where(a => a.Kind != AnnotationKind.Sticking).Max(a => a.Y);
        var stickingRow = layout.Annotations.Where(a => a.Kind == AnnotationKind.Sticking).Min(a => a.Y);
        hiHatRow.ShouldBeLessThan(stickingRow);
    }

    [Fact]
    public void Layout_height_includes_the_sticking_row_below()
    {
        var layout = Render(SampleSongs.AllSymbols());
        layout.Height.ShouldBeGreaterThanOrEqualTo(layout.Annotations.Max(a => a.Y));
    }
}

/// <summary>Rows reserved above the staff, so alphaTab's section and tempo texts stay clear of the annotations (#92).</summary>
public class AnnotationRowTests
{
    private const long E = Ticks.PerQuarter / 2;

    private static readonly Song Song = new()
    {
        Metadata = new SongMetadata("t"),
        Measures =
        [
            new Measure { Notes = [new Note(0, DrumInstrument.HiHat, Articulation: Articulation.Open), new Note(E, DrumInstrument.HiHat)] },
            new Measure { Notes = [new Note(0, DrumInstrument.Snare, Sticking: Sticking.Right), new Note(E, DrumInstrument.Snare, Sticking: Sticking.Left)] },
            new Measure { Notes = [new Note(0, DrumInstrument.HiHat, Articulation: Articulation.Open, Sticking: Sticking.Right), new Note(E, DrumInstrument.HiHat)] },
            new Measure { Notes = [new Note(0, DrumInstrument.Kick)] },
        ],
        Sections = [new Section("A", 0, 2), new Section("B", 3, 3)],
    };

    // A section name above annotation rows gets one more line (A on bar 1); a bar without rows needs none (B on bar 4).
    [Theory]
    [InlineData(StickingPlacement.Below, new[] { 2, 0, 1, 0 })]
    [InlineData(StickingPlacement.Above, new[] { 2, 2, 3, 0 })] // the sticking row takes two text lines
    public void Each_measure_reserves_one_row_per_annotation_row(StickingPlacement placement, int[] expected) =>
        AnnotationBuilder.RowsAbove(Song, placement).ShouldBe(expected);

    [Fact]
    public void Rows_are_reserved_with_invisible_text_off_the_first_beat()
    {
        var result = ScoreConverter.Convert(Song, DrumKitLayout.Weinberg, NotationRenderer.CreateSettings(new NotationOptions(1000)), [1, 0, 2, 0]);
        var hands = result.Score.Tracks[0].Staves[0].Bars.Select(b => b.Voices[0].Beats).ToList();

        // The first beat carries the section and tempo texts, which would turn invisible with it.
        hands.ShouldAllBe(beats => beats[0].Text == null);
        hands[0].Count(b => b.Text != null).ShouldBe(1);
        hands[1].ShouldAllBe(b => b.Text == null);
        hands[2].Single(b => b.Text != null).Text!.Split('\n').Length.ShouldBe(2);
    }
}

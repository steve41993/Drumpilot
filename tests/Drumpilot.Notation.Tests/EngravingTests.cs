using Drumpilot.Core.Music;

namespace Drumpilot.Notation.Tests;

/// <summary>Drum-book engraving (#93, #94): one voice with stems up, horizontal beams, number-only triplets, accents above.</summary>
public class EngravingTests
{
    private const long T = Ticks.PerQuarter / 3; // triplet eighth

    private static NotationLayout Render(Song song, StickingPlacement sticking = StickingPlacement.Below) =>
        NotationRenderer.Render(song, new NotationOptions(1300, BarsPerRow: 1, Sticking: sticking));

    private static Song SongOf(params Measure[] measures) => new() { Metadata = new SongMetadata("t"), Measures = measures };

    /// <summary>Fill 3 of the owner's reference: low note first, beamed triplets, hands only.</summary>
    private static Measure TripletFill() => new()
    {
        Notes = new[] { DrumInstrument.FloorTom, DrumInstrument.Snare, DrumInstrument.Snare, DrumInstrument.FloorTom, DrumInstrument.Tom1,
                DrumInstrument.Tom1, DrumInstrument.FloorTom, DrumInstrument.Tom2, DrumInstrument.Tom1, DrumInstrument.FloorTom,
                DrumInstrument.Tom2, DrumInstrument.Snare }
            .Select((instrument, k) => new Note(k * T, instrument)).ToList(),
    };

    private static List<NoteLayout> Beat(NotationLayout layout, int measure, int quarter) =>
        layout.Notes.Where(n => n.Note.MeasureIndex == measure && n.Note.Note.Offset / Ticks.PerQuarter == quarter)
            .OrderBy(n => n.Note.Note.Offset).ToList();

    [Fact]
    public void All_stems_point_up_including_kick_and_hi_hat_foot()
    {
        Render(SongOf(TripletFill())).Notes.ShouldAllBe(n => n.StemEnd < n.Head.Y);
        // One voice (#94): nothing hangs below the staff; feet notes share the stems of the hands.
        Render(SongOf(SampleSongs.Groove())).Notes.ShouldAllBe(n => n.StemEnd < n.Head.Y);
    }

    [Fact]
    public void Beams_are_horizontal_and_every_stem_starts_at_its_own_note()
    {
        var layout = Render(SongOf(TripletFill()));
        for (var quarter = 0; quarter < 4; quarter++)
        {
            var (first, middle, last) = Beat(layout, 0, quarter) switch { var b => (b[0], b[1], b[2]) };
            // The middle beat also carries the "3", so the beam is compared at the outer stems.
            first.StemEnd!.Value.ShouldBe(last.StemEnd!.Value, 0.01);
            // The floor tom sits lower than the rest of its group, so its stem is the longest one.
            (first.Head.Y - first.StemEnd.Value).ShouldBeGreaterThan(last.Head.Y - last.StemEnd.Value);
            middle.StemEnd!.Value.ShouldBeLessThan(first.StemEnd.Value);
        }
    }

    [Fact]
    public void Beamed_triplets_show_only_the_number_over_the_middle_beat()
    {
        var beat = Beat(Render(SongOf(TripletFill())), 0, 0);
        var raise = beat[0].StemEnd!.Value - beat[1].StemEnd!.Value;
        raise.ShouldBeGreaterThan(5); // the "3" above the middle stem
        // Without a bracket the outer columns stay at the beam.
        beat[0].StemEnd!.Value.ShouldBe(beat[2].StemEnd!.Value, 0.01);
    }

    [Fact]
    public void Accents_sit_above_the_stem_end_once_per_chord()
    {
        var song = SongOf(new Measure
        {
            Notes = [new Note(0, DrumInstrument.Snare, Dynamic: Dynamic.Accent), new Note(0, DrumInstrument.Kick, Dynamic: Dynamic.Accent),
                new Note(Ticks.PerQuarter / 2, DrumInstrument.Snare), new Note(Ticks.PerQuarter, DrumInstrument.Kick, Dynamic: Dynamic.Accent)],
        });
        var layout = Render(song);
        var accents = layout.Annotations.Where(a => a.Kind == AnnotationKind.Accent).ToList();
        accents.Select(a => a.Offset).ShouldBe([0, Ticks.PerQuarter]); // snare + kick on 1 is one stroke
        foreach (var accent in accents)
        {
            var stemEnd = layout.Notes.Where(n => n.Note.Note.Offset == accent.Offset).Min(n => n.StemEnd!.Value);
            (accent.Y + accent.Size / 2).ShouldBeLessThan(stemEnd);
        }
    }

    [Fact]
    public void Choke_dot_sits_between_the_stem_and_the_accent()
    {
        var song = SongOf(new Measure
        {
            Notes = [new Note(0, DrumInstrument.Crash1, Articulation: Articulation.Choke, Dynamic: Dynamic.Accent), new Note(0, DrumInstrument.Kick),
                new Note(Ticks.PerQuarter, DrumInstrument.Crash1, Dynamic: Dynamic.Accent)],
        });
        var layout = Render(song);
        double StemEnd(long offset) => layout.Notes.Where(n => n.Note.Note.Offset == offset).Min(n => n.StemEnd!.Value);
        double HeadY(long offset) => layout.Notes.Where(n => n.Note.Note.Offset == offset).Min(n => n.Head.Y);
        // Same crash and stem length; the choked one reports extra room above its stem for the dot.
        (HeadY(0) - StemEnd(0)).ShouldBeGreaterThan(HeadY(Ticks.PerQuarter) - StemEnd(Ticks.PerQuarter) + 3);
    }

    [Fact]
    public void Sticking_above_goes_beyond_the_accents()
    {
        var song = SongOf(new Measure
        {
            Notes = [new Note(0, DrumInstrument.Snare, Dynamic: Dynamic.Accent, Sticking: Sticking.Right),
                new Note(Ticks.PerQuarter / 2, DrumInstrument.Snare, Sticking: Sticking.Left)],
        });
        var layout = Render(song, StickingPlacement.Above);
        var accent = layout.Annotations.Single(a => a.Kind == AnnotationKind.Accent);
        layout.Annotations.Where(a => a.Kind == AnnotationKind.Sticking).ShouldAllBe(s => s.Y < accent.Y - accent.Size);
    }
}

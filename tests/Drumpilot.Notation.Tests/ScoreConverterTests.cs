using Drumpilot.Core.Music;
using AtDuration = AlphaTab.Model.Duration;

namespace Drumpilot.Notation.Tests;

public class ScoreConverterTests
{
    private const long Q = Ticks.PerQuarter;
    private const long E = Q / 2;
    private const long S = Q / 4;

    private static string Describe(IEnumerable<Note> notes, TimeSignature? signature = null) =>
        string.Join(" ", ScoreConverter.Events(notes.ToList(), signature ?? TimeSignature.FourFour).Select(e =>
            (e.IsNote ? "N" : "r") + (int)e.Value.Duration + new string('.', e.Value.Dots) + (e.Tuplet ? "t" : "")));

    private static Note Kick(long offset) => new(offset, DrumInstrument.Kick);
    private static Note Snare(long offset) => new(offset, DrumInstrument.Snare);

    // alphaTab Duration values: Whole=1, Half=2, Quarter=4, Eighth=8, Sixteenth=16, ThirtySecond=32.

    [Fact]
    public void Eighth_hi_hats_become_eighth_notes() =>
        Describe(Enumerable.Range(0, 8).Select(i => new Note(i * E, DrumInstrument.HiHat))).ShouldBe("N8 N8 N8 N8 N8 N8 N8 N8");

    [Fact]
    public void Notes_last_until_the_next_onset_within_the_beat_then_rests_fill() =>
        Describe([Kick(0), Kick(2 * Q), Kick(2 * Q + E)]).ShouldBe("N4 r4 N8 N8 r4");

    [Fact]
    public void Offbeat_sixteenth_gets_rests_around_it() =>
        Describe([Snare(S)]).ShouldBe("r16 N16 r8 r4 r4 r4");

    [Fact]
    public void Dotted_eighth_plus_sixteenth() =>
        Describe([Snare(0), Snare(3 * S)]).ShouldBe("N8. N16 r4 r4 r4");

    [Fact]
    public void Triplet_eighths_are_detected_per_beat() =>
        Describe([Snare(Q), Snare(Q + Q / 3), Snare(Q + 2 * Q / 3)]).ShouldBe("r4 N8t N8t N8t r4 r4");

    [Fact]
    public void Shuffle_is_written_as_quarter_and_eighth_triplet() =>
        Describe([Snare(0), Snare(2 * Q / 3)]).ShouldBe("N4t N8t r4 r4 r4");

    [Fact]
    public void Sixty_fourths_are_written_not_snapped_to_thirty_seconds()
    {
        // #80: a 32nd run a 64th late (Twisted Transistor's rimshots) used to collapse onto 32nds, losing notes on screen and in the export.
        var run = Enumerable.Range(0, 4).Select(i => Snare(Q + Q / 16 + i * Q / 8)).ToList();
        Describe(run).ShouldBe("r4 r64 N64 r64 N64 r64 N64 r64 N64 r8 r4 r4"); // values aligned to their own length, as everywhere
        ScoreConverter.Events(run, TimeSignature.FourFour).Count(e => e.IsNote).ShouldBe(4);
    }

    [Fact]
    public void Empty_measure_is_four_quarter_rests() =>
        Describe([]).ShouldBe("r4 r4 r4 r4");

    [Fact]
    public void Compound_time_uses_eighth_beats() =>
        Describe([Kick(0), Snare(3 * E)], new TimeSignature(6, 8)).ShouldBe("N8 r8 r8 N8 r8 r8");

    [Fact]
    public void Chords_are_kept_together() =>
        ScoreConverter.Events([Kick(0), new Note(0, DrumInstrument.HiHat)], TimeSignature.FourFour).First().Chord.Count.ShouldBe(2);

    [Fact]
    public void Decompose_prefers_aligned_values() =>
        ScoreConverter.Decompose(240, 720).Select(w => (w.Duration, w.Dots)).ShouldBe([(AtDuration.Sixteenth, 0), (AtDuration.Eighth, 0)]);

    [Fact]
    public void Song_structure_is_converted()
    {
        var song = SampleSongs.RockGrooveWithFill() with
        {
            Measures =
            [
                .. SampleSongs.RockGrooveWithFill().Measures.Take(2),
                new Measure { Volta = [1], Marker = Marker.Segno },
                new Measure { Volta = [2], Jump = Jump.DalSegnoAlFine },
            ],
        };
        var result = ScoreConverter.Convert(song, DrumKitLayout.Weinberg, NotationRenderer.CreateSettings(new NotationOptions(1000)));
        var bars = result.Score.MasterBars;

        bars.Count.ShouldBe(4);
        bars[0].IsRepeatStart.ShouldBeTrue();
        bars[1].RepeatCount.ShouldBe(2);
        bars[2].AlternateEndings.ShouldBe(1);
        bars[3].AlternateEndings.ShouldBe(2);
        bars[0].Section!.Text.ShouldBe("Groove");
        bars[2].Directions!.Has(AlphaTab.Model.Direction.TargetSegno).ShouldBeTrue();
        bars[3].Directions!.Has(AlphaTab.Model.Direction.JumpDalSegnoAlFine).ShouldBeTrue();
        result.Score.Tempo.ShouldBe(96);
    }

    [Fact]
    public void Hands_and_feet_share_one_voice_and_every_note_is_mapped()
    {
        var song = SampleSongs.RockGrooveWithFill();
        var result = ScoreConverter.Convert(song, DrumKitLayout.Weinberg, NotationRenderer.CreateSettings(new NotationOptions(1000)));
        var staff = result.Score.Tracks[0].Staves[0];

        staff.IsPercussion.ShouldBeTrue();
        staff.Bars.ShouldAllBe(b => b.Voices.Count == 1 && b.Clef == AlphaTab.Model.Clef.Neutral);
        result.Notes.Count.ShouldBe(song.Measures.Sum(m => m.Notes.Count));

        // Kick and hi-hat on beat 1 are one chord (one stem, #94).
        staff.Bars[0].Voices[0].Beats[0].Notes.Select(n => result.Notes[n].Note.Instrument).ShouldBe([DrumInstrument.HiHat, DrumInstrument.Kick], ignoreOrder: true);
    }

    [Fact]
    public void Every_instrument_and_zone_has_a_glyph()
    {
        var kit = DrumKitLayout.Weinberg;
        foreach (var instrument in Enum.GetValues<DrumInstrument>())
            foreach (var zone in Enum.GetValues<Zone>())
                kit.ArticulationIndex(new Note(0, instrument, zone)).ShouldBeInRange(0, kit.Glyphs.Count - 1);
        kit.Glyphs[kit.ArticulationIndex(new Note(0, DrumInstrument.HiHat, Articulation: Articulation.Open))].Name.ShouldContain("Open");
        kit.Glyphs[kit.ArticulationIndex(new Note(0, DrumInstrument.Snare))].StaffLine.ShouldBe(3);
        kit.Glyphs[kit.ArticulationIndex(new Note(0, DrumInstrument.Kick))].StaffLine.ShouldBe(7);
        kit.Glyphs[kit.ArticulationIndex(new Note(0, DrumInstrument.Kick2))].StaffLine.ShouldBe(8); // the left foot one step below (#56)
    }
}

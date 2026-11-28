using AlphaTab.Model;
using Drumpilot.Core.Music;
using AtBeat = AlphaTab.Model.Beat;
using CoreNote = Drumpilot.Core.Music.Note;

namespace Drumpilot.Notation.Tests;

/// <summary>Every notation symbol of #12, checked on the converted alphaTab score and in a rendered preview.</summary>
public class SymbolTests
{
    private static readonly Song Song = SampleSongs.AllSymbols();
    private static readonly ScoreConverter.Result Converted =
        ScoreConverter.Convert(Song, DrumKitLayout.Weinberg, NotationRenderer.CreateSettings(new NotationOptions(1200)));

    private static IList<AtBeat> HandBeats(int measure) => Converted.Score.Tracks[0].Staves[0].Bars[measure].Voices[0].Beats;

    private static CoreNote Core(AlphaTab.Model.Note n) => Converted.Notes[n].Note;

    private static DrumGlyph GlyphOf(AlphaTab.Model.Note n) => DrumKitLayout.Weinberg.Glyphs[(int)n.PercussionArticulation];

    [Fact]
    public void Ghost_notes_are_marked_and_accents_are_left_to_Drumpilot()
    {
        var notes = HandBeats(0).SelectMany(b => b.Notes).ToList();
        notes.Where(n => Core(n).Dynamic == Dynamic.Ghost).ShouldAllBe(n => n.IsGhost);
        notes.Where(n => Core(n).Dynamic == Dynamic.Accent).ShouldAllBe(n => !n.IsGhost);
        // alphaTab would put accents on the notehead side; Drumpilot draws them beyond the stems (#93, EngravingTests).
        notes.ShouldAllBe(n => n.Accentuated == AccentuationType.None);
    }

    [Fact]
    public void Flam_has_one_slashed_grace_note_and_drag_two()
    {
        var beats = HandBeats(1);
        var flamIndex = beats.ToList().FindIndex(b => b.Notes.Any(n => Converted.Notes.TryGetValue(n, out var r) && r.Note.Articulation.HasFlag(Articulation.Flam)));
        var dragIndex = beats.ToList().FindIndex(b => b.Notes.Any(n => Converted.Notes.TryGetValue(n, out var r) && r.Note.Articulation.HasFlag(Articulation.Drag)));

        var flamGraces = beats.Take(flamIndex).Where(b => b.GraceType == GraceType.BeforeBeat).ToList();
        flamGraces.Count.ShouldBe(1);
        flamGraces[0].Slashed.ShouldBeTrue();

        beats.Skip(flamIndex + 1).Take(dragIndex - flamIndex - 1).Count(b => b.GraceType == GraceType.BeforeBeat).ShouldBe(2);
    }

    [Fact]
    public void Grace_notes_are_not_linked_to_core_notes()
    {
        var graceNotes = HandBeats(1).Where(b => b.GraceType != GraceType.None).SelectMany(b => b.Notes);
        graceNotes.ShouldAllBe(n => !Converted.Notes.ContainsKey(n));
    }

    [Fact]
    public void Buzz_roll_uses_the_buzz_tremolo_style()
    {
        var buzz = HandBeats(1).Single(b => b.Notes.Any(n => Converted.Notes.TryGetValue(n, out var r) && r.Note.Articulation.HasFlag(Articulation.Buzz)));
        buzz.TremoloPicking!.Style.ShouldBe(TremoloPickingStyle.BuzzRoll);
    }

    [Fact]
    public void Hi_hat_techniques_and_cymbal_chokes_have_their_own_glyphs()
    {
        var all = Converted.Notes.Keys.ToList();
        GlyphOf(all.Single(n => Core(n).Articulation.HasFlag(Articulation.Open))).NoteHead.ShouldBe(MusicFontSymbol.NoteheadXBlack); // "o" is an annotation
        GlyphOf(all.Single(n => Core(n).Articulation.HasFlag(Articulation.HalfOpen))).NoteHead.ShouldBe(MusicFontSymbol.NoteheadCircleSlash);
        GlyphOf(all.Single(n => Core(n).Articulation.HasFlag(Articulation.Choke))).Technique.ShouldBe(MusicFontSymbol.ArticStaccatoAbove);
        GlyphOf(all.First(n => Core(n).Instrument == DrumInstrument.HiHat && Core(n).Articulation == Articulation.None)).Technique.ShouldBe(MusicFontSymbol.None);
    }

    [Theory]
    [InlineData(DrumInstrument.Snare, Zone.Rim, MusicFontSymbol.NoteheadSlashedBlack1)]
    [InlineData(DrumInstrument.Snare, Zone.CrossStick, MusicFontSymbol.NoteheadCircleX)]
    [InlineData(DrumInstrument.Ride, Zone.Bell, MusicFontSymbol.NoteheadDiamondBlack)]
    [InlineData(DrumInstrument.Splash, Zone.Default, MusicFontSymbol.NoteheadXOrnate)]
    public void Zones_have_their_noteheads(DrumInstrument instrument, Zone zone, MusicFontSymbol head) =>
        DrumKitLayout.Weinberg.Glyphs[DrumKitLayout.Weinberg.ArticulationIndex(new CoreNote(0, instrument, zone))].NoteHead.ShouldBe(head);

    [Fact]
    public void Choke_on_a_drum_is_ignored()
    {
        var kit = DrumKitLayout.Weinberg;
        kit.ArticulationIndex(new CoreNote(0, DrumInstrument.Snare, Articulation: Articulation.Choke))
            .ShouldBe(kit.ArticulationIndex(new CoreNote(0, DrumInstrument.Snare)));
    }

    [Fact]
    public void All_symbols_render_and_every_note_is_drawn()
    {
        var layout = NotationRenderer.Render(Song, new NotationOptions(1300, Scale: 1.2, BarsPerRow: 2));
        layout.Notes.Count.ShouldBe(Song.Measures.Sum(m => m.Notes.Count));
        PreviewImage.Write(layout, Path.Combine(AppContext.BaseDirectory, "all-symbols.png"));
    }
}

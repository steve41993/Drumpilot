using Drumpilot.Core.Editing;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Editing;

public class NoteTypeTests
{
    private const long S = StepGrid.DefaultStepTicks;

    [Theory]
    [InlineData(NoteType.OpenHiHat, DrumInstrument.HiHat, true)]
    [InlineData(NoteType.OpenHiHat, DrumInstrument.Snare, false)]
    [InlineData(NoteType.ClosedHiHat, DrumInstrument.HiHatPedal, true)]
    [InlineData(NoteType.Flam, DrumInstrument.Kick, false)]
    [InlineData(NoteType.Rimshot, DrumInstrument.Tom1, true)]
    [InlineData(NoteType.CrossStick, DrumInstrument.Tom1, false)]
    [InlineData(NoteType.Bell, DrumInstrument.Ride, true)]
    [InlineData(NoteType.Choke, DrumInstrument.Splash, true)]
    [InlineData(NoteType.Choke, DrumInstrument.HiHat, false)]
    [InlineData(NoteType.Accent, DrumInstrument.Kick, true)]
    public void Types_apply_only_where_they_make_sense(NoteType type, DrumInstrument instrument, bool applies) =>
        type.AppliesTo(instrument).ShouldBe(applies);

    [Fact]
    public void Types_of_one_group_exclude_each_other()
    {
        var note = NoteType.Flam.Create(0, DrumInstrument.Snare);
        note = NoteType.Drag.Toggle(note);
        note.Articulation.ShouldBe(Articulation.Drag);
        note = NoteType.Accent.Toggle(NoteType.Ghost.Toggle(note));
        note.Dynamic.ShouldBe(Dynamic.Accent);
        note = NoteType.CrossStick.Toggle(NoteType.Rimshot.Toggle(note));
        note.Zone.ShouldBe(Zone.CrossStick);
        note.Articulation.ShouldBe(Articulation.Drag); // other groups are kept
    }

    [Fact]
    public void Toggling_twice_restores_the_note_and_unsupported_types_are_ignored()
    {
        var open = NoteType.OpenHiHat.Create(0, DrumInstrument.HiHat);
        open.Articulation.ShouldBe(Articulation.Open);
        NoteType.ClosedHiHat.Toggle(open).Articulation.ShouldBe(Articulation.Closed);
        NoteType.OpenHiHat.Toggle(open).Articulation.ShouldBe(Articulation.None);

        var snare = new Note(0, DrumInstrument.Snare);
        NoteType.OpenHiHat.Toggle(snare).ShouldBe(snare);
        NoteType.OpenHiHat.Create(S, DrumInstrument.Snare).ShouldBe(new Note(S, DrumInstrument.Snare));
    }

    [Fact]
    public void Applying_a_type_adds_a_note_or_toggles_the_existing_one()
    {
        var editor = new SongEditor(new Song { Metadata = new SongMetadata("t"), Measures = [new Measure()] });
        editor.ApplyNoteType(DrumInstrument.Snare, S, NoteType.Ghost);
        editor.Measure.Notes.ShouldBe([new Note(S, DrumInstrument.Snare, Dynamic: Dynamic.Ghost)]);
        editor.ApplyNoteType(DrumInstrument.Snare, S, NoteType.Accent);
        editor.Measure.Notes[0].Dynamic.ShouldBe(Dynamic.Accent);
        editor.ApplyNoteType(DrumInstrument.Snare, S, NoteType.Accent);
        editor.Measure.Notes[0].Dynamic.ShouldBe(Dynamic.Normal);
        editor.Undo();
        editor.Measure.Notes[0].Dynamic.ShouldBe(Dynamic.Accent);
    }

    [Fact]
    public void Sticking_is_set_per_note()
    {
        var editor = new SongEditor(new Song { Metadata = new SongMetadata("t"), Measures = [SampleSongs.Groove()] });
        editor.SetSticking(DrumInstrument.HiHat, 0, Sticking.Right);
        editor.Measure.Notes.Single(n => n.Instrument == DrumInstrument.HiHat && n.Offset == 0).Sticking.ShouldBe(Sticking.Right);
        editor.Measure.Notes.Single(n => n.Instrument == DrumInstrument.Kick && n.Offset == 0).Sticking.ShouldBe(Sticking.None);
        editor.SetSticking(DrumInstrument.Snare, 0, Sticking.Left); // no snare there: nothing changes
        editor.CanUndo.ShouldBeTrue();
        editor.Undo();
        editor.CanUndo.ShouldBeFalse();
    }

    [Fact]
    public void Applying_switches_on_without_toggling_and_clear_removes_all_sticking()
    {
        var accent = NoteType.Accent.Create(0, DrumInstrument.Snare);
        NoteType.Accent.Apply(accent).ShouldBe(accent); // already on: stays
        NoteType.Ghost.Apply(accent).Dynamic.ShouldBe(Dynamic.Ghost);
        NoteType.OpenHiHat.Apply(accent).ShouldBe(accent); // does not apply to the snare

        // Normal is a plain hit: it also removes zones and ornaments (#98).
        var bell = NoteType.Choke.Apply(NoteType.Bell.Create(0, DrumInstrument.Ride));
        NoteType.Normal.Apply(bell).ShouldBe(new Note(0, DrumInstrument.Ride));
        NoteType.Normal.Toggle(NoteType.Rimshot.Create(0, DrumInstrument.Snare) with { Sticking = Sticking.Left })
            .ShouldBe(new Note(0, DrumInstrument.Snare, Sticking: Sticking.Left)); // the sticking stays

        var editor = new SongEditor(new Song { Metadata = new SongMetadata("t"), Measures = [SampleSongs.Groove()] });
        editor.SetNoteType(DrumInstrument.Snare, Ticks.PerQuarter, NoteType.Rimshot);
        editor.Measure.Notes.Single(n => n.Instrument == DrumInstrument.Snare && n.Offset == Ticks.PerQuarter).Zone.ShouldBe(Zone.Rim);
        editor.AutoSticking();
        editor.ClearSticking();
        editor.Measure.Notes.ShouldAllBe(n => n.Sticking == Sticking.None);
    }

    [Fact]
    public void Auto_sticking_alternates_the_hands_and_leaves_the_feet_alone()
    {
        var editor = new SongEditor(new Song { Metadata = new SongMetadata("t"), Measures = [SampleSongs.Groove()] });
        editor.AutoSticking();
        var hats = editor.Measure.Notes.Where(n => n.Instrument == DrumInstrument.HiHat).Select(n => n.Sticking).ToList();
        hats.ShouldBe([Sticking.Right, Sticking.Left, Sticking.Right, Sticking.Left, Sticking.Right, Sticking.Left, Sticking.Right, Sticking.Left]);
        // The snare on 2 joins a hi-hat struck with the right hand, so it takes the left.
        editor.Measure.Notes.Single(n => n.Instrument == DrumInstrument.Snare && n.Offset == Ticks.PerQuarter).Sticking.ShouldBe(Sticking.Left);
        editor.Measure.Notes.Where(n => n.Instrument.IsPlayedWithFeet()).ShouldAllBe(n => n.Sticking == Sticking.None);
    }
}

using Drumpilot.Core.Editing;
using Drumpilot.Core.Music;

namespace Drumpilot.Core.Tests.Editing;

public class SongEditorTests
{
    private const long S = StepGrid.DefaultStepTicks;

    private static Song Song(params Measure[] measures) => new()
    {
        Metadata = new SongMetadata("t"),
        Measures = measures,
        Sections = [new Section("A", 0, 1), new Section("B", 2, 2)],
    };

    private static SongEditor ThreeBars() => new(Song(SampleSongs.Groove(), new Measure(), new Measure { TimeSignature = new TimeSignature(3, 4) }));

    [Fact]
    public void Repeats_and_alternative_endings_are_set_per_bar_and_follow_the_play_order()
    {
        // #160: |: A B1 :| B2 C — B1 on the 1st pass, B2 on the 2nd.
        var editor = new SongEditor(Song(new Measure(), new Measure(), new Measure(), new Measure()));
        editor.SetRepeatStart(true);
        editor.GoTo(1);
        editor.SetVolta([1]);
        editor.SetRepeatEnd(2);
        editor.GoTo(2);
        editor.SetVolta([2, 2, 0]); // duplicates and nonsense are dropped
        editor.Song.Measures.Select(m => (m.RepeatStart, m.RepeatCount, m.Volta is null ? "" : string.Join(",", m.Volta))).ShouldBe(
            [(true, 0, ""), (false, 2, "1"), (false, 0, "2"), (false, 0, "")]);
        PlayOrder.Build(editor.Song.Measures).Select(p => p.WrittenIndex).ShouldBe([0, 1, 0, 2, 3]);

        editor.SetRepeatEnd(1); // fewer than 2 passes: no repeat end
        editor.Measure.RepeatCount.ShouldBe(0);
        editor.GoTo(1);
        editor.SetRepeatEnd(12);
        editor.Measure.RepeatCount.ShouldBe(8);
        editor.SetRepeatEnd(0);
        editor.SetVolta([]);
        (editor.Measure.RepeatCount, editor.Measure.Volta).ShouldBe((0, (IReadOnlyList<int>?)null));
        editor.Undo();
        editor.Measure.Volta.ShouldBe([1]);
        editor.Song.Measures.SelectMany(m => m.Validate()).ShouldBeEmpty();
    }

    [Fact]
    public void Toggling_a_cell_adds_and_removes_the_note_with_undo_and_redo()
    {
        var editor = ThreeBars();
        editor.GoTo(1);
        editor.ToggleNote(DrumInstrument.Snare, 4 * S);
        editor.Measure.Notes.ShouldBe([new Note(4 * S, DrumInstrument.Snare)]);
        editor.IsDirty.ShouldBeTrue();

        editor.ToggleNote(DrumInstrument.Snare, 4 * S);
        editor.Measure.Notes.ShouldBeEmpty();

        editor.Undo();
        editor.Measure.Notes.Count.ShouldBe(1);
        editor.Undo();
        editor.Measure.Notes.ShouldBeEmpty();
        editor.IsDirty.ShouldBeFalse(); // back at the loaded song
        editor.Redo();
        editor.Measure.Notes.Count.ShouldBe(1);
        editor.CanRedo.ShouldBeTrue();
    }

    [Fact]
    public void A_drag_stroke_is_one_undo_step()
    {
        var editor = ThreeBars();
        editor.GoTo(1);
        using (editor.BeginStroke())
            for (var step = 0; step < 8; step += 2)
                editor.SetNote(DrumInstrument.HiHat, step * S, on: true);
        editor.Measure.Notes.Count.ShouldBe(4);
        editor.Undo();
        editor.Measure.Notes.ShouldBeEmpty();
        editor.CanUndo.ShouldBeFalse();
    }

    [Fact]
    public void Setting_an_existing_state_or_a_position_outside_the_bar_changes_nothing()
    {
        var editor = ThreeBars();
        editor.SetNote(DrumInstrument.Kick, 0, on: true); // the groove already has a kick on 1
        editor.SetNote(DrumInstrument.Snare, editor.Measure.Length, on: true);
        editor.CanUndo.ShouldBeFalse();
    }

    [Fact]
    public void Navigation_is_clamped_and_not_an_undo_step()
    {
        var editor = ThreeBars();
        editor.PreviousMeasure();
        editor.MeasureIndex.ShouldBe(0);
        editor.GoTo(99);
        editor.MeasureIndex.ShouldBe(2);
        editor.CanUndo.ShouldBeFalse();
    }

    [Fact]
    public void Adding_inserts_an_empty_bar_with_the_same_time_signature_inside_the_section()
    {
        var editor = ThreeBars();
        editor.GoTo(1);
        editor.AddMeasure();
        editor.MeasureIndex.ShouldBe(2);
        editor.Song.Measures.Count.ShouldBe(4);
        editor.Measure.ShouldBe(new Measure());
        editor.Song.Sections.ShouldBe([new Section("A", 0, 2), new Section("B", 3, 3)]);
    }

    [Fact]
    public void Duplicating_copies_the_notes_but_not_the_repeat_marks()
    {
        var editor = new SongEditor(Song(SampleSongs.Groove() with { RepeatStart = true, RepeatCount = 2 }, new Measure(), new Measure()));
        editor.DuplicateMeasure();
        editor.MeasureIndex.ShouldBe(1);
        editor.Measure.Notes.ShouldBe(SampleSongs.Groove().Notes);
        editor.Measure.RepeatStart.ShouldBeFalse();
        editor.Measure.RepeatCount.ShouldBe(0);
    }

    [Fact]
    public void Deleting_removes_the_bar_and_fixes_the_sections()
    {
        var editor = ThreeBars();
        editor.GoTo(2);
        editor.DeleteMeasure();
        editor.Song.Measures.Count.ShouldBe(2);
        editor.MeasureIndex.ShouldBe(1);
        editor.Song.Sections.ShouldBe([new Section("A", 0, 1)]); // "B" covered only the deleted bar

        editor.GoTo(0);
        editor.DeleteMeasure();
        editor.Song.Sections.ShouldBe([new Section("A", 0, 0)]);
        editor.Song.Validate().ShouldBeEmpty();
    }

    [Fact]
    public void The_last_bar_is_cleared_instead_of_deleted()
    {
        var editor = new SongEditor(new Song { Metadata = new SongMetadata("t"), Measures = [SampleSongs.Groove()] });
        editor.DeleteMeasure();
        editor.Song.Measures.ShouldBe([new Measure()]);
    }

    [Fact]
    public void Pasting_replaces_the_content_of_the_current_bar()
    {
        var editor = ThreeBars();
        var copied = SongEditor.Content(editor.Measure);
        editor.GoTo(2);
        editor.PasteMeasure(copied);
        editor.Measure.TimeSignature.ShouldBe(TimeSignature.FourFour);
        editor.Measure.Notes.ShouldBe(SampleSongs.Groove().Notes);
    }

    [Fact]
    public void Undo_restores_the_bar_that_was_being_edited()
    {
        var editor = ThreeBars();
        editor.GoTo(2);
        editor.DeleteMeasure();
        editor.GoTo(0);
        editor.Undo();
        editor.MeasureIndex.ShouldBe(2);
        editor.Song.Measures.Count.ShouldBe(3);
    }

    [Fact]
    public void Saving_and_loading_reset_the_dirty_state_and_the_history()
    {
        var editor = ThreeBars();
        editor.SetTitle("New");
        editor.IsDirty.ShouldBeTrue();
        editor.MarkSaved();
        editor.IsDirty.ShouldBeFalse();
        editor.CanUndo.ShouldBeTrue();

        editor.Load(new Song { Metadata = new SongMetadata("Empty") });
        editor.Song.Measures.Count.ShouldBe(1); // an editable song always has a bar
        editor.CanUndo.ShouldBeFalse();
    }
}

public class StepGridTests
{
    private const long S = StepGrid.DefaultStepTicks;

    [Fact]
    public void Steps_are_counted_e_and_a()
    {
        var labels = Enumerable.Range(0, 16).Select(k => StepGrid.StepLabel(k * S, TimeSignature.FourFour, S));
        string.Join(" ", labels).ShouldBe("1 e & a 2 e & a 3 e & a 4 e & a");
        StepGrid.StepCount(new Measure { TimeSignature = new TimeSignature(3, 4) }, S).ShouldBe(12);
        StepGrid.StepLabel(Ticks.PerQuarter, TimeSignature.FourFour, Ticks.PerQuarter / 2).ShouldBe("2");
        StepGrid.StepLabel(Ticks.PerQuarter / 2, TimeSignature.FourFour, Ticks.PerQuarter / 2).ShouldBe("&");
    }

    [Fact]
    public void Rows_are_the_default_kit_plus_used_instruments_in_kit_order()
    {
        StepGrid.RowsFor(new Song { Metadata = new SongMetadata("t") }).ShouldBe(StepGrid.DefaultRows);
        var rows = StepGrid.RowsFor(SampleSongs.AllSymbols()).ToList();
        rows.ShouldContain(DrumInstrument.Splash);
        rows.IndexOf(DrumInstrument.Splash).ShouldBeLessThan(rows.IndexOf(DrumInstrument.Ride));
        rows.IndexOf(DrumInstrument.Snare).ShouldBeLessThan(rows.IndexOf(DrumInstrument.Tom1));
    }

    [Fact]
    public void Cells_show_on_grid_notes_and_flag_off_grid_ones()
    {
        var measure = new Measure { Notes = [new Note(0, DrumInstrument.Snare), new Note(Ticks.PerQuarter / 3, DrumInstrument.Snare)] };
        StepGrid.Cell(measure, DrumInstrument.Snare, 0, S).IsSet.ShouldBeTrue();
        StepGrid.Cell(measure, DrumInstrument.Snare, S, S).ShouldSatisfyAllConditions(c => c.IsSet.ShouldBeFalse(), c => c.HasOffGridNotes.ShouldBeTrue());
    }

    [Fact]
    public void Sticking_of_a_step_combines_both_hands()
    {
        var measure = new Measure { Notes = [new Note(0, DrumInstrument.HiHat, Sticking: Sticking.Right), new Note(0, DrumInstrument.Snare, Sticking: Sticking.Left)] };
        StepGrid.StickingAt(measure, 0).ShouldBe("RL");
        StepGrid.StickingAt(measure, S).ShouldBe("");
    }
}

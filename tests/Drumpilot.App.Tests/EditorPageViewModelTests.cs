using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Editing;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Tests;

/// <summary>Step-grid editor (#13): strokes, cursor, bar commands, as driven by the grid control and the shortcuts.</summary>
public sealed class EditorPageViewModelTests : IDisposable
{
    private const int HiHat = 2; // default rows: crash, ride, hi-hat, HH foot, snare, …
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly CommandRegistry _commands = new();

    public void Dispose()
    {
        TempDirectory.Delete(_dir);
    }

    private EditorPageViewModel Create(Song? song = null)
    {
        var vm = new EditorPageViewModel(_commands, new NotationPreferences(new SettingsStore(Path.Combine(_dir, "settings.json"))),
            TestLibrary.Create(_dir), new StubDialogs());
        vm.Load(song ?? new Song { Metadata = new SongMetadata("t"), Measures = [new Measure(), new Measure()] });
        return vm;
    }

    private void Run(string id) => _commands.Get($"editor.{id}").Execute();

    [Fact]
    public void Repeats_and_endings_are_set_for_the_bar_at_the_cursor()
    {
        // #160: |: 1 2(1st) :|x2 3(2nd) 4
        var vm = Create(new Song { Metadata = new SongMetadata("t"), Measures = [new Measure(), new Measure(), new Measure(), new Measure()] });
        vm.ToggleRepeatStartCommand.Execute(null);
        vm.RepeatStart.ShouldBeTrue();
        Run("nextBar");
        vm.RepeatStart.ShouldBeFalse(); // the fields show the bar at the cursor
        vm.SelectedRepeatEnd = vm.RepeatEndOptions.Single(o => o.Value == 2);
        vm.ToggleEndingCommand.Execute("1");
        Run("nextBar");
        vm.ToggleEndingCommand.Execute("2");
        (vm.Ending1, vm.Ending2, vm.SelectedRepeatEnd.Label).ShouldBe((false, true, "—"));
        vm.Song.Measures.Select(m => (m.RepeatStart, m.RepeatCount, string.Join(",", m.Volta ?? []))).ShouldBe(
            [(true, 0, ""), (false, 2, "1"), (false, 0, "2"), (false, 0, "")]);
        new Timeline(vm.Song).Measures.Select(m => m.WrittenIndex).ShouldBe([0, 1, 0, 2, 3]); // what playback and the play view follow

        Run("previousBar");
        (vm.Ending1, vm.SelectedRepeatEnd.Label).ShouldBe((true, ":| 2×"));
        vm.ToggleEndingCommand.Execute("1"); // off again
        vm.Ending1.ShouldBeFalse();
        Run("undo");
        vm.Ending1.ShouldBeTrue();
    }

    [Fact]
    public void Left_adds_and_selects_right_removes_each_stroke_one_undo_step()
    {
        var vm = Create();
        vm.BeginStroke(HiHat, 0);
        vm.ContinueStroke(HiHat, 1);
        vm.ContinueStroke(HiHat, 2);
        vm.EndStroke();
        vm.Grid!.Rows[HiHat].Cells.Take(4).Select(c => c.IsSet).ShouldBe([true, true, true, false]);

        // Left on a note selects it and applies the brush; it does not remove it (#96).
        vm.Brush = NoteType.Accent;
        vm.BeginStroke(HiHat, 1);
        vm.EndStroke();
        vm.CursorStep.ShouldBe(1);
        vm.Grid.Rows[HiHat].Cells[1].Notes[0].Dynamic.ShouldBe(Dynamic.Accent);
        vm.Brush = NoteType.Ghost;
        vm.BeginStroke(HiHat, 1); // already selected: the brush applies as well (#98)
        vm.EndStroke();
        vm.Grid.Rows[HiHat].Cells[1].Notes[0].Dynamic.ShouldBe(Dynamic.Ghost);

        // Right removes, also while dragging.
        vm.BeginStroke(HiHat, 1, erase: true);
        vm.ContinueStroke(HiHat, 2);
        vm.EndStroke();
        vm.Grid.Rows[HiHat].Cells.Take(3).Select(c => c.IsSet).ShouldBe([true, false, false]);

        Run("undo");
        vm.Grid.Rows[HiHat].Cells.Take(3).Select(c => c.IsSet).ShouldBe([true, true, true]);
        Run("undo"); // the ghost brush
        Run("undo"); // the accent brush
        Run("undo");
        vm.Grid.Rows[HiHat].Cells.ShouldAllBe(c => !c.IsSet);
        vm.IsDirty.ShouldBeFalse();
    }

    [Fact]
    public void Keyboard_toggles_at_the_cursor_and_moves_across_bar_lines()
    {
        var vm = Create();
        vm.CursorRow.ShouldBe(4); // starts on the snare
        Run("toggleNote");
        vm.Song.Measures[0].Notes.ShouldBe([new Note(0, DrumInstrument.Snare)]);

        Run("cursorLeft"); // already at the first step of the first bar
        vm.CursorStep.ShouldBe(0);
        Run("cursorLastStep");
        Run("cursorRight"); // past the last step: first step of the next bar
        vm.MeasureIndex.ShouldBe(1);
        vm.CursorStep.ShouldBe(0);
        Run("cursorLeft");
        vm.MeasureIndex.ShouldBe(0);
        vm.CursorStep.ShouldBe(15);

        Run("cursorUp");
        Run("clearNote"); // nothing there: no change
        vm.CanUndo.ShouldBeTrue();
        vm.SelectionText.ShouldContain("HH foot"); // the row above the snare
        vm.SelectionText.ShouldContain("“a” of 4");
    }

    [Fact]
    public void Bar_commands_add_copy_paste_and_delete()
    {
        var vm = Create(new Song { Metadata = new SongMetadata("t"), Measures = [SampleSongs.Groove()] });
        Run("duplicateBar");
        vm.BarText.ShouldBe("2 / 2");
        vm.Song.Measures[1].Notes.ShouldBe(SampleSongs.Groove().Notes);

        Run("addBar");
        vm.BarText.ShouldBe("3 / 3");
        Run("previousBar");
        Run("copyBar");
        Run("nextBar");
        Run("pasteBar");
        vm.Song.Measures[2].Notes.ShouldBe(SampleSongs.Groove().Notes);

        Run("deleteBar");
        vm.BarText.ShouldBe("2 / 2");
        vm.CanGoForward.ShouldBeFalse();
        vm.CanGoBack.ShouldBeTrue();
    }

    [Fact]
    public void The_title_is_an_undoable_edit_and_blank_titles_are_ignored()
    {
        var vm = Create();
        vm.SongTitle = "  Linear Funk Groove ";
        vm.Song.Metadata.Title.ShouldBe("Linear Funk Groove");
        vm.SongTitle = "   ";
        vm.Song.Metadata.Title.ShouldBe("Linear Funk Groove");
        Run("undo");
        vm.SongTitle.ShouldBe("t");
    }

    [Fact]
    public void Grid_shows_counting_labels_and_extra_rows_for_used_instruments()
    {
        var vm = Create(SampleSongs.AllSymbols());
        string.Join(" ", vm.Grid!.Steps.Select(s => s.Label)).ShouldBe("1 e & a 2 e & a 3 e & a 4 e & a");
        vm.Grid.Rows.Select(r => r.Label).ShouldContain("Splash");
        vm.Grid.Rows.Count.ShouldBe(StepGrid.RowsFor(SampleSongs.AllSymbols()).Count);
        vm.Grid.Sticking[0].ShouldBe("R");
    }

    [Fact]
    public void The_cursor_stays_on_its_instrument_when_rows_are_added()
    {
        var vm = Create(SampleSongs.AllSymbols()); // has extra rows (china, splash) above the snare
        vm.SelectionText.ShouldContain("Snare");
        vm.Grid!.Rows[vm.CursorRow].Label.ShouldBe("Snare");
    }

    [Fact]
    public void Type_keys_only_switch_the_brush_and_clicks_apply_or_remove_it()
    {
        var vm = Create();
        vm.Brush.ShouldBeNull(); // no brush at the start: clicks add plain notes and select
        Run("type.ghost");
        vm.Brush.ShouldBe(NoteType.Ghost);
        vm.Song.Measures[0].Notes.ShouldBeEmpty(); // keys never change notes (#99)
        vm.NoteTypes.Single(o => o.IsSelected).Type.ShouldBe(NoteType.Ghost);

        vm.BeginStroke(4, 2); // an empty cell: a ghost note
        vm.EndStroke();
        vm.Song.Measures[0].Notes.ShouldBe([new Note(2 * StepGrid.DefaultStepTicks, DrumInstrument.Snare, Dynamic: Dynamic.Ghost)]);
        vm.BeginStroke(4, 2); // the same type again: off
        vm.EndStroke();
        vm.Song.Measures[0].Notes[0].Dynamic.ShouldBe(Dynamic.Normal);

        Run("type.ghost"); // the same key again: no brush
        vm.Brush.ShouldBeNull();
        vm.NoteTypes.ShouldAllBe(o => !o.IsSelected);
        vm.BeginStroke(4, 2); // without a brush a click only selects
        vm.EndStroke();
        vm.Song.Measures[0].Notes[0].Dynamic.ShouldBe(Dynamic.Normal);

        Run("type.rimshot");
        vm.BeginStroke(4, 2);
        vm.EndStroke();
        vm.Song.Measures[0].Notes[0].Zone.ShouldBe(Zone.Rim);
        Run("brushOff"); // Esc
        vm.Brush.ShouldBeNull();
        Run("type.clear"); // 0: the Clear brush (#100)
        vm.Brush.ShouldBe(NoteType.Normal);
        Run("toggleNote"); // Enter applies it like a click (#23: Space went to playback): a plain hit again
        vm.Song.Measures[0].Notes[0].ShouldBe(new Note(2 * StepGrid.DefaultStepTicks, DrumInstrument.Snare));
        Run("toggleNote"); // the Clear brush stays plain
        vm.Song.Measures[0].Notes[0].ShouldBe(new Note(2 * StepGrid.DefaultStepTicks, DrumInstrument.Snare));

        Run("type.accent");
        Run("cursorRight");
        Run("toggleNote"); // an empty cell: a note with the brush
        vm.Song.Measures[0].Notes[1].Dynamic.ShouldBe(Dynamic.Accent);
    }

    [Fact]
    public void Sticking_keys_toggle_the_hand_of_the_cursor_note()
    {
        var vm = Create();
        Run("toggleNote");
        vm.CursorSticking.ShouldBe(Sticking.None);
        Run("stickingRight");
        vm.CursorSticking.ShouldBe(Sticking.Right);
        vm.Grid!.Sticking[0].ShouldBe("R");
        Run("stickingRight"); // the same hand again clears it
        vm.CursorSticking.ShouldBe(Sticking.None);
        Run("cursorRight");
        vm.CursorSticking.ShouldBeNull(); // empty cell
        Run("stickingLeft"); // nothing to set
        vm.Song.Measures[0].Notes.ShouldAllBe(n => n.Sticking == Sticking.None);

        vm.Load(new Song { Metadata = new SongMetadata("t"), Measures = [SampleSongs.Groove()] });
        Run("stickingAuto");
        string.Concat(vm.Grid!.Sticking.Where(s => s.Length > 0)).ShouldBe("RLRLRLRL".Insert(3, "L").Insert(9, "L"));
    }

    [Fact]
    public void Grid_resolution_and_triplet_beats_change_the_steps()
    {
        var vm = Create();
        vm.Resolution = GridResolution.Eighth;
        string.Join(" ", vm.Grid!.Steps.Select(s => s.Label)).ShouldBe("1 & 2 & 3 & 4 &");
        vm.ToggleTripletBeat(1);
        string.Join(" ", vm.Grid!.Steps.Select(s => s.Label)).ShouldBe("1 & 2 trip let 3 & 4 &");

        // Painting the middle triplet step writes a triplet note, which the notation shows as a triplet.
        vm.BeginStroke(4, 3);
        vm.EndStroke();
        vm.Song.Measures[0].Notes.ShouldBe([new Note(Ticks.PerQuarter + Ticks.PerQuarter / 3, DrumInstrument.Snare)]);

        Run("cursorRight");
        Run("toggleTriplet"); // T on the cursor beat switches it back
        vm.Grid!.Steps.Count(s => s.Beat == 1).ShouldBe(3); // the triplet note keeps the beat in triplets

        // The triplet switch is independent of the resolution (#97): 1/16 with triplets has six steps per beat.
        vm.Resolution = GridResolution.Sixteenth;
        vm.ToggleTripletsCommand.Execute(null);
        vm.Triplets.ShouldBeTrue();
        vm.Resolution.ShouldBe(GridResolution.Sixteenth);
        vm.Grid!.Steps.Count(s => s.Beat == 0).ShouldBe(6);
    }

    [Fact]
    public void Time_signature_tempo_and_section_fields_edit_the_song()
    {
        var vm = Create(new Song { Metadata = new SongMetadata("t"), InitialTempoBpm = 100, Measures = [new Measure(), new Measure(), new Measure()] });
        Run("nextBar");
        vm.TimeSignatureNumerator = 6;
        vm.TimeSignatureDenominator = 8;
        vm.Song.Measures.Select(m => m.TimeSignature.ToString()).ShouldBe(["4/4", "6/8", "6/8"]);
        vm.Grid!.Steps.Count.ShouldBe(12); // six eighth beats in 1/16

        vm.TempoInput = "120 BPM";
        vm.Song.Measures[1].TempoMarks.ShouldBe([new TempoMark(0, 120)]);
        vm.TempoInput = "fast";
        vm.TempoInput.ShouldBe("120");

        vm.SectionInput = "Chorus";
        vm.Song.Sections.ShouldBe([new Section("Chorus", 1, 2)]);
        vm.SectionNames.ShouldBe(["—", "Chorus"]);
        vm.SectionInput = "—";
        vm.Song.Sections.ShouldBeEmpty();
    }

    [Fact]
    public void The_palette_is_a_brush_and_notes_can_be_selected_from_the_notation()
    {
        var vm = Create(new Song { Metadata = new SongMetadata("t"), Measures = [new Measure(), SampleSongs.Groove()] });
        vm.SelectedNoteType = vm.NoteTypes.Single(o => o.Type == NoteType.Ghost); // palette click
        vm.Brush.ShouldBe(NoteType.Ghost);
        vm.SelectedNoteType!.Type.ShouldBe(NoteType.Ghost);
        vm.Song.Measures[0].Notes.ShouldBeEmpty(); // the selected cell is not changed

        // A click on the snare on 2 in bar 2 of the preview.
        vm.SelectNote(1, DrumInstrument.Snare, Ticks.PerQuarter);
        vm.MeasureIndex.ShouldBe(1);
        vm.Grid!.Rows[vm.CursorRow].Label.ShouldBe("Snare");
        vm.Grid.Steps[vm.CursorStep].Offset.ShouldBe(Ticks.PerQuarter);
        vm.SelectedNote.ShouldBe(new Notation.NoteRef(1, new Note(Ticks.PerQuarter, DrumInstrument.Snare)));

        Run("stickingAuto");
        Run("stickingClear");
        vm.Song.Measures[1].Notes.ShouldAllBe(n => n.Sticking == Sticking.None);
    }

    [Fact]
    public void Editing_shortcuts_leave_text_boxes_alone()
    {
        Create();
        _commands.TryExecute(Avalonia.Input.Key.Z, Avalonia.Input.KeyModifiers.Control, CommandScope.Editor, textInputFocused: true).ShouldBeFalse();
        _commands.TryExecute(Avalonia.Input.Key.V, Avalonia.Input.KeyModifiers.Control, CommandScope.Editor, textInputFocused: true).ShouldBeFalse();
        _commands.Conflicts().ShouldBeEmpty();
    }
}

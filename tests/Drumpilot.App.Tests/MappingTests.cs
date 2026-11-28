using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.Tests;

/// <summary>#25: the mapping profile card (the in-memory store completes at once, so the async calls finish synchronously).</summary>
public sealed class MappingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly FakeMidiInput _input = new() { Ports = { "Alesis 3" } };
    private readonly MemoryDeviceStore _store = new();
    private readonly MidiService _midi;
    private readonly MappingViewModel _vm;

    public MappingTests()
    {
        _midi = new MidiService(_input, new SettingsStore(Path.Combine(_dir, "settings.json")), _store);
        _vm = new MappingViewModel(_midi, action => action());
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private PadRowViewModel Row(DrumInstrument instrument, Zone zone = Zone.Default) =>
        _vm.Rows.First(r => r.Pad.Instrument == instrument && r.Pad.Zone == zone && !r.Pad.Articulation.HasFlag(Articulation.Open));

    private async Task OpenAsync()
    {
        await _midi.OpenAsync("Alesis 3");
        await _vm.LoadAsync();
    }

    [Fact]
    public async Task An_input_starts_with_general_midi()
    {
        await OpenAsync();
        _vm.SelectedProfile!.Label.ShouldBe("General MIDI (built-in)");
        _vm.IsCustom.ShouldBeFalse();
        Row(DrumInstrument.Kick).Notes.ShouldBe("35 36");
        Row(DrumInstrument.Snare, Zone.Rim).Zone.ShouldBe("Rim");
        Row(DrumInstrument.Kick).Zone.ShouldBe("—");
        Row(DrumInstrument.HiHat).Notes.ShouldBe("42 46 22 26"); // one row; open / closed from the pedal (#118)
        _vm.Rows.Count(r => r.IsShown).ShouldBe(MappingProfile.StandardPads.Count + 3); // + cowbell, tambourine, clap
        _vm.Rows.Where(r => r.IsOptional).ShouldAllBe(r => r.IsShown == r.NoteList.Count > 0);
        _vm.DeleteCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public async Task Editing_general_midi_stores_a_copy_for_this_input()
    {
        await OpenAsync();
        Row(DrumInstrument.Snare).Notes = "38 8";
        _vm.SelectedProfile!.Label.ShouldBe("Alesis 3 (custom)");
        _vm.IsCustom.ShouldBeTrue();
        _store.Devices["Alesis 3"].ShouldBe(_midi.ProfileId);
        _midi.Profile.Map(8).ShouldBe(new MappedPad(DrumInstrument.Snare));
        MappingProfile.GeneralMidi.Map(8).ShouldBeNull(); // the built-in profile is untouched
    }

    [Fact]
    public async Task A_note_taken_from_another_pad_is_reported()
    {
        await OpenAsync();
        Row(DrumInstrument.Snare, Zone.Rim).Notes = "40 38";
        _vm.Status.ShouldBe("Note 38 moved here from Snare.");
        Row(DrumInstrument.Snare).Notes.ShouldBe("");
        _vm.HasError.ShouldBeFalse();
    }

    [Theory]
    [InlineData("38 x", "1", "127")]
    [InlineData("200", "1", "127")]
    [InlineData("38", "127", "127")] // min must be below max
    [InlineData("38", "0", "127")]
    public async Task Invalid_rows_are_not_saved(string notes, string min, string max)
    {
        await OpenAsync();
        var row = Row(DrumInstrument.Snare);
        row.VelocityMin = min;
        row.VelocityMax = max;
        row.Notes = notes;
        _vm.HasError.ShouldBeTrue();
        _midi.ProfileId.ShouldBeNull(); // nothing stored
    }

    [Fact]
    public async Task Velocity_range_is_saved_per_pad()
    {
        await OpenAsync();
        var kick = Row(DrumInstrument.Kick);
        kick.VelocityMin = "8";
        _midi.Profile.Find(36)!.VelocityMin.ShouldBe(8);
        _midi.Kit.Read(MidiMessage.NoteOnMessage(36, 8, 0))!.Velocity.ShouldBe(1);
    }

    [Fact]
    public async Task Each_input_remembers_its_profile()
    {
        await OpenAsync();
        Row(DrumInstrument.Snare).Notes = "38 8";
        var custom = _midi.ProfileId;
        _vm.SelectedProfile = _vm.Profiles[0]; // back to General MIDI
        _midi.ProfileId.ShouldBeNull();
        _store.Devices["Alesis 3"].ShouldBeNull();
        _vm.SelectedProfile = _vm.Profiles.Single(p => p.Id == custom);
        _midi.Profile.Map(8).ShouldNotBeNull();
        Row(DrumInstrument.Snare).Notes.ShouldBe("38 8");
    }

    [Fact]
    public async Task Copy_rename_reset_and_delete()
    {
        _vm.Dialogs = new StubDialogs { Answer = DialogChoice.Primary };
        await OpenAsync();
        await _vm.DuplicateCommand.ExecuteAsync(null);
        _vm.SelectedProfile!.Label.ShouldBe("General MIDI (built-in) copy");

        _vm.RenameCommand.Execute(null);
        _vm.IsRenaming.ShouldBeTrue();
        _vm.RenameText = "Crimson II";
        await _vm.CommitRenameCommand.ExecuteAsync(null);
        _vm.SelectedProfile!.Label.ShouldBe("Crimson II");

        Row(DrumInstrument.Snare).Notes = "8";
        await _vm.ResetToGeneralMidiCommand.ExecuteAsync(null);
        Row(DrumInstrument.Snare).Notes.ShouldBe("38");
        _vm.SelectedProfile!.Label.ShouldBe("Crimson II");

        await _vm.DeleteCommand.ExecuteAsync(null);
        _vm.SelectedProfile!.Id.ShouldBeNull();
        _vm.Profiles.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Delete_asks_first()
    {
        var dialogs = new StubDialogs { Answer = DialogChoice.Cancel };
        _vm.Dialogs = dialogs;
        await OpenAsync();
        Row(DrumInstrument.Snare).Notes = "38 8";
        await _vm.DeleteCommand.ExecuteAsync(null);
        dialogs.Asked.ShouldHaveSingleItem().Message.ShouldContain("Alesis 3 (custom)");
        _vm.IsCustom.ShouldBeTrue();
    }

    [Fact]
    public async Task Export_and_import_round_trip()
    {
        await OpenAsync();
        Row(DrumInstrument.Snare).Notes = "38 8";
        var json = _vm.ExportJson();
        _vm.ExportFileName.ShouldBe("Alesis 3 (custom).json");

        await _vm.ImportJsonAsync(json);
        _vm.SelectedProfile!.Label.ShouldBe("Alesis 3 (custom) 2"); // names stay unique
        _vm.Status.ShouldContain("Imported");
        _midi.Profile.Map(8).ShouldBe(new MappedPad(DrumInstrument.Snare));

        await _vm.ImportJsonAsync("{ nonsense");
        _vm.HasError.ShouldBeTrue();
        _vm.Status.ShouldStartWith("Import failed");
    }

    [Fact]
    public async Task Hits_and_the_pedal_show_live()
    {
        await OpenAsync();
        _input.Send(MidiMessage.NoteOnMessage(38, 96, 0));
        _input.Send(new MidiMessage(0, 0xB9, 4, 112));
        Row(DrumInstrument.Snare).LastVelocity.ShouldBe(96);
        Row(DrumInstrument.Kick).HasLastHit.ShouldBeFalse();
        _vm.PedalValue.ShouldBe(112);
        _vm.PedalText.ShouldBe("CC 4 · live value 112");
        _vm.PedalOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task The_pedal_threshold_is_saved()
    {
        await OpenAsync();
        _vm.HiHatOpenBelow = 60;
        _midi.Profile.HiHatOpenBelow.ShouldBe(60);
        _vm.ThresholdText.ShouldBe("threshold 60: below = open");
        _vm.IsCustom.ShouldBeTrue();
    }

    [Fact]
    public async Task A_preset_becomes_an_editable_profile_for_this_input()
    {
        // #76: the Roland V-Drums map (TD-07/17/27, V71), from Roland's published default notes.
        await OpenAsync();
        var roland = _vm.Presets.Single(p => p.Name == "Roland V-Drums");
        roland.Tip.ShouldContain("TD-27");
        await roland.Command.ExecuteAsync(null);
        _vm.SelectedProfile!.Label.ShouldBe("Roland V-Drums");
        _vm.IsCustom.ShouldBeTrue();
        _store.Devices["Alesis 3"].ShouldBe(_midi.ProfileId);
        _midi.Profile.Map(58).ShouldBe(new MappedPad(DrumInstrument.FloorTom)); // tom 3 rim
        _midi.Profile.Find(26)!.IsOpenNote(26).ShouldBeTrue(); // open hi-hat edge
        _vm.Status.ShouldContain("not tested on the module");
        // A second time makes a second profile rather than changing the first.
        await roland.Command.ExecuteAsync(null);
        _vm.SelectedProfile!.Label.ShouldNotBe("Roland V-Drums");
    }
}

/// <summary>#26: the learn wizard on the mapping card.</summary>
public sealed class LearnWizardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly FakeMidiInput _input = new() { Ports = { "Alesis 3" } };
    private readonly MidiService _midi;
    private readonly MappingViewModel _vm;

    public LearnWizardTests()
    {
        _midi = new MidiService(_input, new SettingsStore(Path.Combine(_dir, "settings.json")), new MemoryDeviceStore());
        _vm = new MappingViewModel(_midi, action => action());
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private PadRowViewModel Row(DrumInstrument instrument, Zone zone = Zone.Default, Articulation articulation = Articulation.None) =>
        _vm.Rows.First(r => r.Pad == new MappedPad(instrument, zone, articulation));

    private void Hit(int note, int velocity) => _input.Send(MidiMessage.NoteOnMessage(note, velocity, 0));

    private async Task OpenAsync()
    {
        await _midi.OpenAsync("Alesis 3");
        await _vm.LoadAsync();
    }

    [Fact]
    public async Task Learning_needs_an_open_input()
    {
        await _vm.LoadAsync();
        _vm.LearnAllCommand.Execute(null);
        _vm.IsLearning.ShouldBeFalse();
        _vm.HasError.ShouldBeTrue();
        _vm.Status.ShouldContain("MIDI input");
    }

    [Fact]
    public async Task Learning_one_row_takes_its_notes_and_velocity_range()
    {
        await OpenAsync();
        var snare = Row(DrumInstrument.Snare);
        _vm.LearnRowCommand.Execute(snare);
        _vm.IsLearning.ShouldBeTrue();
        snare.IsLearning.ShouldBeTrue();
        snare.ShowNoHit.ShouldBeFalse(); // "waiting…" instead
        _vm.LearnTitle.ShouldBe("Learn mode: hit SNARE now");
        _vm.LearnDetail.ShouldBe("Step 1 of 1 · hit every zone you want counted here, softly and hard, then Next (Enter)");
        _vm.LearnNextLabel.ShouldBe("Skip");

        Hit(8, 15);
        _vm.LearnDetail.ShouldEndWith("heard 8 · more zones, or Next (Enter)");
        _vm.LearnNextLabel.ShouldBe("Next");
        Hit(8, 118);
        _vm.IsLearning.ShouldBeTrue(); // a step collects until Next (#118)
        await _vm.SkipLearnCommand.ExecuteAsync(null);
        _vm.IsLearning.ShouldBeFalse();
        snare.IsLearning.ShouldBeFalse();
        snare.Notes.ShouldBe("8");
        (snare.VelocityMin, snare.VelocityMax).ShouldBe(("15", "118"));
        _vm.Status.ShouldBe("Snare: MIDI 8, velocity 15–118.");
        _vm.SelectedProfile!.Label.ShouldBe("Alesis 3 (custom)"); // learning on GM stores a copy
        Row(DrumInstrument.Snare).Notes.ShouldBe("8"); // GM's 38 replaced
    }

    [Fact]
    public async Task Learn_all_walks_through_the_pads_with_skip_and_stop()
    {
        await OpenAsync();
        _vm.LearnAllCommand.Execute(null);
        Row(DrumInstrument.Kick).IsLearning.ShouldBeTrue();
        _vm.LearnDetail.ShouldStartWith($"Step 1 of {MappingProfile.StandardPads.Count + 1}");
        Hit(36, 20);
        Hit(36, 120);
        await _vm.SkipLearnCommand.ExecuteAsync(null); // Next
        Row(DrumInstrument.Snare).IsLearning.ShouldBeTrue();
        await _vm.SkipLearnCommand.ExecuteAsync(null); // nothing hit: skip
        Row(DrumInstrument.Snare, Zone.Rim).IsLearning.ShouldBeTrue();
        Row(DrumInstrument.Snare).Notes.ShouldBe("38"); // skipped: unchanged
        _vm.StopLearnCommand.Execute(null);
        _vm.IsLearning.ShouldBeFalse();
        _vm.Rows.ShouldAllBe(r => !r.IsLearning);
        Row(DrumInstrument.Kick).Notes.ShouldBe("36"); // learned so far is kept
    }

    [Fact]
    public async Task Notes_are_chips_that_can_be_removed_and_added()
    {
        await OpenAsync();
        var crash = Row(DrumInstrument.Crash1);
        crash.NoteList.ShouldBe([49, 57, 55, 52]);
        crash.RemoveNoteCommand.Execute(55);
        crash.NewNote = "77";
        crash.AddNoteCommand.Execute(null);
        crash.NoteList.ShouldBe([49, 57, 52, 77]);
        crash.NewNote.ShouldBe("");
        _midi.Profile.Map(77)!.Instrument.ShouldBe(DrumInstrument.Crash1);
        crash.NewNote = "300";
        crash.AddNoteCommand.Execute(null);
        crash.NoteList.Count.ShouldBe(4); // not a MIDI note
    }

    [Fact]
    public async Task One_step_learns_all_zones_of_a_pad()
    {
        // #118: a single-zone hi-hat, or bow and edge, go into one row; open / closed comes from the pedal.
        await OpenAsync();
        _vm.LearnAllCommand.Execute(null);
        for (var i = 0; i < 4; i++) // kick, snare, rimshot, cross-stick
            await _vm.SkipLearnCommand.ExecuteAsync(null);
        Row(DrumInstrument.HiHat).IsLearning.ShouldBeTrue();
        Hit(8, 20);
        Hit(22, 120);
        Hit(8, 70);
        await _vm.SkipLearnCommand.ExecuteAsync(null);
        Row(DrumInstrument.HiHat).NoteList.ShouldBe([8, 22]);
        _vm.Status.ShouldBe("Hi-hat: MIDI 8 22, velocity 20–120.");
    }

    [Fact]
    public async Task Calibrating_the_pedal_finds_its_controller_and_threshold()
    {
        await OpenAsync();
        _vm.CalibratePedalCommand.Execute(null);
        _vm.IsPedalStep.ShouldBeTrue();
        _vm.LearnTitle.ShouldBe("Learn mode: move the hi-hat pedal");
        _vm.FinishPedalCommand.CanExecute(null).ShouldBeFalse();
        foreach (var value in new[] { 10, 0, 60, 127, 90 })
            _input.Send(new MidiMessage(0, 0xB9, 11, (byte)value)); // a module with the pedal on CC 11
        _vm.LearnDetail.ShouldStartWith("CC 11: 0–127");
        _vm.FinishPedalCommand.CanExecute(null).ShouldBeTrue();
        await _vm.FinishPedalCommand.ExecuteAsync(null);
        (_midi.Profile.HiHatController, _midi.Profile.HiHatOpenBelow).ShouldBe((11, 64));
        _vm.HiHatOpenBelow.ShouldBe(64);
        _vm.Status.ShouldBe("Hi-hat pedal: CC 11, threshold 64.");
        _vm.HalfOpenText.ShouldBe("half-open not calibrated: counts as open");

        // #77: then the hi-hat played closed, then half-open: the thresholds go around the pedal values at the hits.
        _vm.LearnTitle.ShouldBe("Learn mode: the closed hi-hat");
        foreach (var value in new[] { 110, 118, 114 })
        {
            _input.Send(new MidiMessage(0, 0xB9, 11, (byte)value));
            _input.Send(new MidiMessage(0, 0x99, 42, 90));
        }
        await _vm.FinishPedalCommand.ExecuteAsync(null);
        _vm.Status.ShouldBe("Hi-hat played closed at pedal 114. Now half-open.");
        _vm.IsPedalStep.ShouldBeTrue();
        _vm.LearnTitle.ShouldBe("Learn mode: the half-open hi-hat");
        _vm.FinishPedalCommand.CanExecute(null).ShouldBeFalse();
        foreach (var value in new[] { 58, 64, 70 })
        {
            _input.Send(new MidiMessage(0, 0xB9, 11, (byte)value));
            _input.Send(new MidiMessage(0, 0x99, 42, 90));
        }
        _vm.LearnDetail.ShouldContain("3 hit(s), pedal at 70");
        _vm.FinishPedalCommand.CanExecute(null).ShouldBeTrue();
        await _vm.FinishPedalCommand.ExecuteAsync(null);
        _vm.IsLearning.ShouldBeFalse();
        (_midi.Profile.HiHatOpenBelow, _midi.Profile.HiHatClosedFrom).ShouldBe((32, (int?)89));
        _vm.Status.ShouldBe("Hi-hat: open below 32, half-open 32–89, closed from 89.");
        _vm.HalfOpenText.ShouldBe("half-open 32–89, closed from 89");
    }
}

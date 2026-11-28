using System.Diagnostics;
using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.Tests;

/// <summary>#84: step input from the kit in the editor (General MIDI mapping, 1/16 grid).</summary>
public sealed class EditorKitInputTests : IDisposable
{
    private const long Sixteenth = Ticks.PerQuarter / 4;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly CommandRegistry _commands = new();
    private readonly MidiService _midi;
    private readonly EditorPageViewModel _vm;

    public EditorKitInputTests()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _midi = new MidiService(new FakeMidiInput(), store, new MemoryDeviceStore());
        _vm = new EditorPageViewModel(_commands, new NotationPreferences(store), TestLibrary.Create(_dir), new StubDialogs());
        _vm.Load(new Song { Metadata = new SongMetadata("t"), Measures = [new Measure()] });
        _vm.UseKit(_midi, a => a());
        _vm.IsKitInput = true;
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private void Hit(int note, double atMs, int velocity = 100) =>
        _midi.Inject(MidiMessage.NoteOnMessage(note, velocity, (long)(atMs / 1000 * Stopwatch.Frequency)));

    private List<Note> Notes(int measure = 0) => _vm.Song.Measures[measure].Notes.OrderBy(n => n.Offset).ThenBy(n => n.Instrument).ToList();

    [Fact]
    public void A_hit_sets_its_note_at_the_cursor_and_the_cursor_moves_on()
    {
        Hit(38, 0);
        Hit(36, 1000); // the next step
        Hit(42, 1010); // 10 ms later: a chord with the kick
        Notes().ShouldBe([new Note(0, DrumInstrument.Snare), new Note(Sixteenth, DrumInstrument.HiHat), new Note(Sixteenth, DrumInstrument.Kick)]);
        _vm.CursorStep.ShouldBe(2);
        _vm.KitInputStatus.ShouldBe("Last: Hi-hat (normal)");
    }

    [Fact]
    public void Velocity_zone_and_open_hi_hat_come_from_the_mapping()
    {
        Hit(38, 0, velocity: 20);
        Hit(38, 1000, velocity: 120);
        Hit(40, 2000); // snare rim
        Hit(46, 3000); // open hi-hat
        Hit(53, 4000); // ride bell
        Notes().Select(n => (n.Instrument, n.Dynamic, n.Zone, n.Articulation)).ShouldBe([
            (DrumInstrument.Snare, Dynamic.Ghost, Zone.Default, Articulation.None),
            (DrumInstrument.Snare, Dynamic.Accent, Zone.Default, Articulation.None),
            (DrumInstrument.Snare, Dynamic.Normal, Zone.Rim, Articulation.None),
            (DrumInstrument.HiHat, Dynamic.Normal, Zone.Default, Articulation.Open),
            (DrumInstrument.Ride, Dynamic.Normal, Zone.Bell, Articulation.None),
        ]);
    }

    [Fact]
    public void Each_step_is_one_undo_step()
    {
        Hit(36, 0);
        Hit(42, 5); // chord
        Hit(38, 1000);
        _commands.Get("editor.undo").Execute();
        Notes().Select(n => n.Instrument).ShouldBe([DrumInstrument.HiHat, DrumInstrument.Kick]);
        _commands.Get("editor.undo").Execute();
        Notes().ShouldBeEmpty();
    }

    [Fact]
    public void Past_the_last_step_a_new_bar_is_added()
    {
        _commands.Get("editor.cursorLastStep").Execute();
        Hit(38, 0);
        _vm.Song.Measures.Count.ShouldBe(2);
        _vm.MeasureIndex.ShouldBe(1);
        _vm.CursorStep.ShouldBe(0);
        Hit(36, 1000); // goes to the new bar
        Notes(1).ShouldBe([new Note(0, DrumInstrument.Kick)]);
        _commands.Get("editor.undo").Execute();
        _commands.Get("editor.undo").Execute();
        _vm.Song.Measures.Count.ShouldBe(1); // the added bar was part of its step
    }

    [Fact]
    public void Ignored_when_off_or_not_on_screen_and_unmapped_notes_are_reported()
    {
        _commands.Get("editor.kitInput").Execute(); // Ctrl+Shift+K: off
        _vm.IsKitInput.ShouldBeFalse();
        Hit(38, 0);
        Notes().ShouldBeEmpty();

        _vm.IsKitInput = true;
        _vm.IsCurrent = () => false;
        Hit(38, 1000);
        Notes().ShouldBeEmpty();

        _vm.IsCurrent = () => true;
        Hit(20, 2000);
        Notes().ShouldBeEmpty();
        _vm.KitInputStatus.ShouldStartWith("Note 20 is not in the mapping");
    }

    [Fact]
    public void Dynamics_use_the_pads_learned_velocity_range()
    {
        var pad = new PadMapping(new MappedPad(DrumInstrument.Snare), [38], VelocityMin: 20, VelocityMax: 90);
        pad.DynamicOf(25).ShouldBe(Dynamic.Ghost); // normalized ≈ 10
        pad.DynamicOf(55).ShouldBe(Dynamic.Normal);
        pad.DynamicOf(85).ShouldBe(Dynamic.Accent); // normalized ≈ 118
    }
}

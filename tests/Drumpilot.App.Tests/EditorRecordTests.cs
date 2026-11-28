using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Music;
using Drumpilot.Midi;

namespace Drumpilot.App.Tests;

/// <summary>#72: a take recorded from the kit into the editor (General MIDI mapping, 1/16 grid).</summary>
public sealed class EditorRecordTests : IDisposable
{
    private const long Q = Ticks.PerQuarter, Bar = 4 * Q;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly CommandRegistry _commands = new();
    private readonly EditorPageViewModel _vm;
    private readonly Song _song = new() { Metadata = new SongMetadata("t"), Measures = [SampleSongs.Groove(), SampleSongs.Groove()] };

    public EditorRecordTests()
    {
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _vm = new EditorPageViewModel(_commands, new NotationPreferences(store), TestLibrary.Create(_dir), new StubDialogs());
        _vm.UseKit(new MidiService(new FakeMidiInput(), store, new MemoryDeviceStore()), a => a());
        _vm.Load(_song);
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    private void Hit(double tick, DrumInstrument instrument, int note, int velocity = 100, Zone zone = Zone.Default) =>
        _vm.RecordHit(tick, new MappedPad(instrument, zone), note, velocity);

    [Fact]
    public void Replace_rewrites_the_bars_the_take_passed_as_one_undo_step()
    {
        _vm.GoToBar(1);
        _commands.Get("editor.record").TitleWithGesture.ShouldContain("Ctrl+R");
        _vm.RecordLabel.ShouldBe("Record");
        _vm.BeginTakeForTest();
        Hit(Bar - 300, DrumInstrument.Snare, 38); // the count-in: left out
        Hit(Bar + 10, DrumInstrument.Kick, 36);
        Hit(Bar + Q - 15, DrumInstrument.Snare, 38, velocity: 20);
        Hit(Bar + 2 * Q + 5, DrumInstrument.Snare, 40, zone: Zone.Rim);
        _vm.RecordStatus.ShouldBe("Recording · Replace · hits: 4");
        _vm.EndTakeForTest(2 * Bar);

        _vm.Song.Measures[0].ShouldBe(_song.Measures[0]);
        _vm.Song.Measures[1].Notes.Select(n => (n.Offset, n.Instrument, n.Dynamic, n.Zone)).ShouldBe([
            (0, DrumInstrument.Kick, Dynamic.Normal, Zone.Default),
            (Q, DrumInstrument.Snare, Dynamic.Ghost, Zone.Default),
            (2 * Q, DrumInstrument.Snare, Dynamic.Normal, Zone.Rim),
        ]);
        _vm.MeasureIndex.ShouldBe(1); // the take's bars are shown
        _vm.RecordStatus.ShouldBe("Recorded 3 notes into bar 2.");
        _vm.UndoCommand.Execute(null);
        _vm.Song.ShouldBe(_song);
    }

    [Fact]
    public void Add_keeps_the_notes_and_a_take_past_the_end_adds_bars()
    {
        _vm.RecordAddCommand.Execute(null);
        _vm.RecordLabel.ShouldBe("Overdub");
        _vm.BeginTakeForTest();
        Hit(Q / 2 + 4, DrumInstrument.Crash1, 49);
        Hit(2 * Bar + Q, DrumInstrument.Crash1, 49);
        _vm.EndTakeForTest(2 * Bar + 2 * Q);

        _vm.Song.Measures.Count.ShouldBe(3);
        _vm.Song.Measures[0].Notes.Count.ShouldBe(_song.Measures[0].Notes.Count + 1);
        _vm.Song.Measures[0].Notes.ShouldContain(new Note(Q / 2, DrumInstrument.Crash1));
        _vm.Song.Measures[2].Notes.ShouldBe([new Note(Q, DrumInstrument.Crash1)]);
        _vm.RecordStatus.ShouldBe("Recorded 2 notes into bars 1–3.");
    }

    [Fact]
    public void A_take_without_hits_in_Add_changes_nothing()
    {
        _vm.RecordAdds = true;
        _vm.BeginTakeForTest();
        _vm.EndTakeForTest(Bar);
        _vm.Song.ShouldBeSameAs(_song);
        _vm.CanUndo.ShouldBeFalse();
        _vm.RecordStatus.ShouldBe("Nothing recorded.");
    }

    [Fact]
    public void A_take_without_hits_in_Replace_clears_the_time_it_passed()
    {
        _vm.BeginTakeForTest();
        _vm.EndTakeForTest(2 * Q);
        _vm.Song.Measures[0].Notes.ShouldAllBe(n => n.Offset >= 2 * Q);
        _vm.Song.Measures[1].ShouldBe(_song.Measures[1]);
        _vm.RecordStatus.ShouldBe("Nothing recorded: bar 1 cleared.");
    }
}

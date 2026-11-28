using Drumpilot.App.Commands;
using Drumpilot.App.Services;
using Drumpilot.App.ViewModels;
using Drumpilot.Core.Editing;
using Drumpilot.Core.Music;

namespace Drumpilot.App.Tests;

/// <summary>#119: the kit's optional voices, shared by the editor and the mapping.</summary>
public sealed class KitVoicesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "DrumpilotTests", Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly KitVoicesViewModel _voices;

    public KitVoicesTests()
    {
        _store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _voices = new KitVoicesViewModel(_store);
    }

    public void Dispose() => TempDirectory.Delete(_dir);

    [Fact]
    public void A_voice_is_saved_and_shown_in_the_editor_and_the_mapping()
    {
        var editor = new EditorPageViewModel(new CommandRegistry(), new NotationPreferences(_store), TestLibrary.Create(_dir), new StubDialogs())
        {
            Voices = _voices,
        };
        editor.Load(new Song { Metadata = new SongMetadata("t"), Measures = [new Measure()] });
        var mapping = new MappingViewModel(new MidiService(new FakeMidiInput(), _store, new MemoryDeviceStore()), a => a(), _voices);
        var crash2Row = mapping.Rows.Single(r => r.Pad.Instrument == DrumInstrument.Crash2);
        editor.Grid!.Rows.Count.ShouldBe(StepGrid.DefaultRows.Count);
        crash2Row.IsShown.ShouldBeFalse();

        _voices.Options.Single(o => o.Instrument == DrumInstrument.Crash2).IsChecked = true; // the menu checks it
        editor.Grid!.Rows.Select(r => r.Label).ShouldContain("Crash 2");
        editor.Grid.Rows.Count.ShouldBe(StepGrid.DefaultRows.Count + 1);
        crash2Row.IsShown.ShouldBeTrue();
        _store.Load().KitVoices.ShouldBe("crash2");
        new KitVoicesViewModel(_store).Contains(DrumInstrument.Crash2).ShouldBeTrue();

        _voices.ToggleCommand.Execute(DrumInstrument.Crash2);
        editor.Grid.Rows.Count.ShouldBe(StepGrid.DefaultRows.Count);
        crash2Row.IsShown.ShouldBeFalse();
    }

    [Fact]
    public void A_voice_the_song_uses_stays_without_the_kit_having_it()
    {
        var song = new Song { Metadata = new SongMetadata("t"), Measures = [new Measure { Notes = [new Note(0, DrumInstrument.China)] }] };
        StepGrid.RowsFor(song).ShouldContain(DrumInstrument.China);
        StepGrid.RowsFor(song, [DrumInstrument.Tom3]).ShouldContain(DrumInstrument.Tom3);
    }
}

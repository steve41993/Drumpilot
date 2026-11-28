using Drumpilot.Core.Music;

namespace Drumpilot.Midi.Tests;

public class MidiMessageTests
{
    [Theory]
    [InlineData(0x00602699, MidiMessageKind.NoteOn, 38, 96)] // note on, channel 10
    [InlineData(0x00002699, MidiMessageKind.NoteOff, 38, 0)] // velocity 0 = note off (drum modules)
    [InlineData(0x00402689, MidiMessageKind.NoteOff, 38, 64)]
    [InlineData(0x007F31A9, MidiMessageKind.PolyAftertouch, 49, 127)] // choke
    [InlineData(0x007004B9, MidiMessageKind.ControlChange, 4, 112)] // hi-hat pedal
    [InlineData(0x000000F8, MidiMessageKind.System, 0, 0)] // clock
    public void Decodes_winmm_messages(int raw, MidiMessageKind kind, int note, int value)
    {
        var message = MidiMessage.FromRaw(raw, 1234);
        message.Kind.ShouldBe(kind);
        message.Note.ShouldBe(note);
        message.Value.ShouldBe(value);
        message.Timestamp.ShouldBe(1234);
    }

    [Fact]
    public void Channel_is_one_based() => MidiMessage.FromRaw(0x00602699, 0).Channel.ShouldBe(10);

    [Fact]
    public void Note_on_helper_round_trips()
    {
        var message = MidiMessage.NoteOnMessage(36, 100, 5);
        (message.Kind, message.Note, message.Value, message.Channel).ShouldBe((MidiMessageKind.NoteOn, 36, 100, 10));
    }
}

public class GeneralMidiTests
{
    [Theory]
    [InlineData(36, DrumInstrument.Kick, Zone.Default, Articulation.None)]
    [InlineData(38, DrumInstrument.Snare, Zone.Default, Articulation.None)]
    [InlineData(40, DrumInstrument.Snare, Zone.Rim, Articulation.None)]
    [InlineData(37, DrumInstrument.Snare, Zone.CrossStick, Articulation.None)]
    [InlineData(42, DrumInstrument.HiHat, Zone.Default, Articulation.None)]
    [InlineData(46, DrumInstrument.HiHat, Zone.Default, Articulation.None)] // open by the pedal; 46 is only the fallback (#118)
    [InlineData(44, DrumInstrument.HiHatPedal, Zone.Default, Articulation.None)]
    [InlineData(53, DrumInstrument.Ride, Zone.Bell, Articulation.None)]
    [InlineData(43, DrumInstrument.FloorTom, Zone.Default, Articulation.None)]
    public void General_midi_maps_the_kit(int note, DrumInstrument instrument, Zone zone, Articulation articulation) =>
        MappingProfile.GeneralMidi.Map(note).ShouldBe(new MappedPad(instrument, zone, articulation));

    [Fact]
    public void Unknown_notes_are_unmapped() => MappingProfile.GeneralMidi.Map(61).ShouldBeNull();
}

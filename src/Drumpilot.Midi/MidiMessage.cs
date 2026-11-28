namespace Drumpilot.Midi;

public enum MidiMessageKind
{
    NoteOn,

    /// <summary>A note-off, or a note-on with velocity 0 (what drum modules send).</summary>
    NoteOff,

    /// <summary>Poly aftertouch: a grabbed cymbal (choke) on drum modules.</summary>
    PolyAftertouch,

    /// <summary>A controller, e.g. CC 4 = hi-hat pedal position.</summary>
    ControlChange,

    /// <summary>MIDI clock, active sensing and other system messages (ignored).</summary>
    System,
    Other,
}

/// <summary>
/// One short MIDI message with the time it arrived: <see cref="System.Diagnostics.Stopwatch"/> ticks (QPC), taken in the driver
/// callback (spike #6), which the audio clock maps onto song time (ADR-0005).
/// </summary>
public readonly record struct MidiMessage(long Timestamp, byte Status, byte Data1, byte Data2)
{
    public MidiMessageKind Kind => (Status & 0xF0) switch
    {
        0x90 when Data2 > 0 => MidiMessageKind.NoteOn,
        0x90 or 0x80 => MidiMessageKind.NoteOff,
        0xA0 => MidiMessageKind.PolyAftertouch,
        0xB0 => MidiMessageKind.ControlChange,
        0xF0 => MidiMessageKind.System,
        _ => MidiMessageKind.Other,
    };

    /// <summary>MIDI channel 1–16 (drum modules usually send on 10).</summary>
    public int Channel => (Status & 0x0F) + 1;

    /// <summary>Note number, or the controller number of a CC.</summary>
    public int Note => Data1;

    /// <summary>Velocity, aftertouch pressure or controller value.</summary>
    public int Value => Data2;

    /// <summary>Decodes WinMM's packed message (status in the low byte).</summary>
    public static MidiMessage FromRaw(int raw, long timestamp) =>
        new(timestamp, (byte)(raw & 0xFF), (byte)((raw >> 8) & 0x7F), (byte)((raw >> 16) & 0x7F));

    public static MidiMessage NoteOnMessage(int note, int velocity, long timestamp, int channel = 10) =>
        new(timestamp, (byte)(0x90 | (channel - 1)), (byte)note, (byte)velocity);
}

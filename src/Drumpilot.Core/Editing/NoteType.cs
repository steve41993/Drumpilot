using Drumpilot.Core.Music;

namespace Drumpilot.Core.Editing;

/// <summary>The note types of the editor palette (#14, mockup 10). Each maps to a dynamic, an articulation flag or a zone.</summary>
public enum NoteType
{
    Normal,
    Accent,
    Ghost,
    Flam,
    Drag,
    Buzz,
    OpenHiHat,
    ClosedHiHat,
    Rimshot,
    CrossStick,
    Bell,
    Choke,
}

/// <summary>
/// Rules of the note types: where they apply and how they combine. Types of one group exclude each other: the dynamic
/// (normal/accent/ghost), the ornament (flam/drag/buzz), the hi-hat state (open/closed) and the zone (rimshot/cross-stick/bell).
/// </summary>
public static class NoteTypes
{
    private const Articulation Ornaments = Articulation.Flam | Articulation.Drag | Articulation.Buzz;
    private const Articulation HiHatStates = Articulation.Open | Articulation.HalfOpen | Articulation.Closed;

    public static bool AppliesTo(this NoteType type, DrumInstrument instrument) => type switch
    {
        NoteType.Normal or NoteType.Accent or NoteType.Ghost => true,
        NoteType.Flam or NoteType.Drag or NoteType.Buzz => !instrument.IsPlayedWithFeet(),
        NoteType.OpenHiHat => instrument == DrumInstrument.HiHat,
        NoteType.ClosedHiHat => instrument is DrumInstrument.HiHat or DrumInstrument.HiHatPedal,
        NoteType.Rimshot => instrument.Group() is InstrumentGroup.Snare or InstrumentGroup.Toms,
        NoteType.CrossStick => instrument == DrumInstrument.Snare,
        NoteType.Bell => instrument.Group() is InstrumentGroup.Ride or InstrumentGroup.Crashes,
        NoteType.Choke => instrument.Group() is InstrumentGroup.Crashes or InstrumentGroup.Ride,
        _ => false,
    };

    public static bool IsSetOn(this NoteType type, Note note) => type switch
    {
        // Normal is a plain hit: normal dynamic, no ornament or hi-hat state, default zone (#98).
        NoteType.Normal => note.Dynamic == Dynamic.Normal && note.Articulation == Articulation.None && note.Zone == Zone.Default,
        NoteType.Accent => note.Dynamic == Dynamic.Accent,
        NoteType.Ghost => note.Dynamic == Dynamic.Ghost,
        NoteType.Flam => note.Articulation.HasFlag(Articulation.Flam),
        NoteType.Drag => note.Articulation.HasFlag(Articulation.Drag),
        NoteType.Buzz => note.Articulation.HasFlag(Articulation.Buzz),
        NoteType.OpenHiHat => note.Articulation.HasFlag(Articulation.Open),
        NoteType.ClosedHiHat => note.Articulation.HasFlag(Articulation.Closed),
        NoteType.Rimshot => note.Zone == Zone.Rim,
        NoteType.CrossStick => note.Zone == Zone.CrossStick,
        NoteType.Bell => note.Zone == Zone.Bell,
        NoteType.Choke => note.Articulation.HasFlag(Articulation.Choke),
        _ => false,
    };

    /// <summary>A new note of this type; a type that does not apply to the instrument gives a plain note.</summary>
    public static Note Create(this NoteType type, long offset, DrumInstrument instrument) =>
        type.AppliesTo(instrument) ? Set(new Note(offset, instrument), type, on: true) : new Note(offset, instrument);

    /// <summary>Switches the type on (left click with the brush, #96); unchanged if it does not apply to the instrument.</summary>
    public static Note Apply(this NoteType type, Note note) =>
        type.AppliesTo(note.Instrument) && !type.IsSetOn(note) ? Set(note, type, on: true) : note;

    /// <summary>Switches the type on or off (off for normal does nothing); unchanged if it does not apply to the instrument.</summary>
    public static Note Toggle(this NoteType type, Note note) =>
        type.AppliesTo(note.Instrument) ? Set(note, type, !type.IsSetOn(note)) : note;

    private static Note Set(Note note, NoteType type, bool on) => type switch
    {
        NoteType.Normal => note with { Dynamic = Dynamic.Normal, Articulation = Articulation.None, Zone = Zone.Default },
        NoteType.Accent => note with { Dynamic = on ? Dynamic.Accent : Dynamic.Normal },
        NoteType.Ghost => note with { Dynamic = on ? Dynamic.Ghost : Dynamic.Normal },
        NoteType.Flam => Flag(note, Articulation.Flam, Ornaments, on),
        NoteType.Drag => Flag(note, Articulation.Drag, Ornaments, on),
        NoteType.Buzz => Flag(note, Articulation.Buzz, Ornaments, on),
        NoteType.OpenHiHat => Flag(note, Articulation.Open, HiHatStates, on),
        NoteType.ClosedHiHat => Flag(note, Articulation.Closed, HiHatStates, on),
        NoteType.Rimshot => note with { Zone = on ? Zone.Rim : Zone.Default },
        NoteType.CrossStick => note with { Zone = on ? Zone.CrossStick : Zone.Default },
        NoteType.Bell => note with { Zone = on ? Zone.Bell : Zone.Default },
        NoteType.Choke => Flag(note, Articulation.Choke, Articulation.Choke, on),
        _ => note,
    };

    private static Note Flag(Note note, Articulation flag, Articulation group, bool on) =>
        note with { Articulation = (note.Articulation & ~group) | (on ? flag : Articulation.None) };
}

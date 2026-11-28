using Drumpilot.Core.Music;

namespace Drumpilot.Midi;

public enum KitEventKind
{
    /// <summary>A pad was hit.</summary>
    Hit,

    /// <summary>A cymbal was grabbed (poly aftertouch on its note).</summary>
    Choke,

    /// <summary>The hi-hat pedal moved (the profile's controller).</summary>
    Pedal,
}

/// <summary>Where the hi-hat pedal is (#77): half-open only with a profile calibrated for it.</summary>
public enum HiHatPedalState
{
    Open,
    HalfOpen,
    Closed,
}

/// <summary>
/// A MIDI message read through a mapping profile (#25). <see cref="Pad"/> is null for notes the profile does not know (judging
/// counts them as wrong). <see cref="Velocity"/> is normalised to the pad's range; <see cref="Raw"/> keeps the original value.
/// </summary>
public sealed record KitEvent(KitEventKind Kind, long Timestamp, int Note, int Raw, MappedPad? Pad, int Velocity, bool HiHatOpen = false)
{
    /// <summary>#77: the pedal was half-open (only with a profile calibrated for it).</summary>
    public bool HiHatHalfOpen { get; init; }

    /// <summary>#77: a hi-hat hit measured by a pedal calibrated for three levels, so judging tells half-open from open.</summary>
    public bool HiHatThreeLevels { get; init; }

    private const Articulation Opened = Articulation.Open | Articulation.HalfOpen;

    /// <summary>
    /// The pad as notated: an open hi-hat (by note or pedal) carries <see cref="Articulation.Open"/>, a half-open one (#77)
    /// <see cref="Articulation.HalfOpen"/>.
    /// </summary>
    public MappedPad? Played => Pad is null ? null
        : HiHatOpen ? Pad with { Articulation = (Pad.Articulation & ~Opened) | Articulation.Open }
        : HiHatHalfOpen ? Pad with { Articulation = (Pad.Articulation & ~Opened) | Articulation.HalfOpen }
        : Pad with { Articulation = Pad.Articulation & ~Opened };
}

/// <summary>
/// Turns MIDI messages into kit events with a mapping profile: note-on → hit, poly aftertouch → choke, the pedal controller → pedal
/// position (attached to hi-hat hits as open/closed, architecture.md#midi). Note-offs, clock, reset controllers and other
/// controllers give nothing. Called on the MIDI driver thread; the profile can be swapped at any time.
/// </summary>
public sealed class KitInput(MappingProfile profile)
{
    private volatile MappingProfile _profile = profile;
    private int _pedal = -1;

    public MappingProfile Profile
    {
        get => _profile;
        set => _profile = value;
    }

    /// <summary>The last pedal value (0 = open … 127 = closed), or null before the pedal sent anything.</summary>
    public int? Pedal => Volatile.Read(ref _pedal) is var p and >= 0 ? p : null;

    public KitEvent? Read(MidiMessage message)
    {
        var profile = _profile;
        switch (message.Kind)
        {
            case MidiMessageKind.NoteOn:
            {
                var mapping = profile.Find(message.Note);
                var pad = mapping?.Pad;
                var hiHat = pad is { Instrument: DrumInstrument.HiHat };
                // The pedal decides (#118); without pedal data, the module's open note. Half-open only from a calibrated pedal (#77).
                var state = !hiHat ? HiHatPedalState.Closed
                    : Pedal is { } pedal ? profile.PedalState(pedal)
                    : mapping!.IsOpenNote(message.Note) ? HiHatPedalState.Open : HiHatPedalState.Closed;
                return new KitEvent(KitEventKind.Hit, message.Timestamp, message.Note, message.Value, pad,
                    mapping?.Normalize(message.Value) ?? message.Value, state == HiHatPedalState.Open)
                {
                    HiHatHalfOpen = state == HiHatPedalState.HalfOpen,
                    HiHatThreeLevels = hiHat && Pedal is not null && profile.JudgesHalfOpen,
                };
            }
            case MidiMessageKind.PolyAftertouch when message.Value > 0 && profile.Map(message.Note) is { } choked:
                return new KitEvent(KitEventKind.Choke, message.Timestamp, message.Note, message.Value, choked, message.Value);
            case MidiMessageKind.ControlChange when message.Note == profile.HiHatController:
                Volatile.Write(ref _pedal, message.Value);
                return new KitEvent(KitEventKind.Pedal, message.Timestamp, message.Note, message.Value, null, message.Value,
                    message.Value < profile.HiHatOpenBelow);
            default:
                return null;
        }
    }
}

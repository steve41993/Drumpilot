using Drumpilot.Core.Music;

namespace Drumpilot.Midi;

/// <summary>A built-in mapping for a family of drum modules (#76): their default note map. Untested without the hardware.</summary>
/// <param name="Modules">The modules it covers, e.g. "TD-07, TD-17, TD-27, V71".</param>
public sealed record MappingPreset(string Modules, MappingProfile Profile)
{
    public string Name => Profile.Name;
}

/// <summary>
/// Mapping presets for common drum modules (#76) and a drum plug-in's default map (#230), on Drumpilot's voices like <see cref="MappingProfile.GeneralMidi"/>: rims and edges
/// count as the pad, toms 3 and 4 as the floor tom, the first two crashes (and china, splash) as the crash, the hi-hat foot splash as the
/// hi-hat foot; aux pads and choke notes are left out; a hi-hat's open notes count as open until the pedal sends. Choosing one stores
/// an editable copy for the input. Each preset follows the maker's published note chart, named on it (#216); a module without one (the
/// Alesis Strike, Yamaha's DTX-PRO and DTX-PROX) gets no preset.
/// </summary>
public static class MappingPresets
{
    /// <summary>Source: Roland's "Default MIDI Note Map" support pages. Roland V-Drums: TD-07, TD-17, TD-27, TD-50 and V71 share one default map (the TD-50 and V71 add a fourth tom; the
    /// TD-07's toms have no rim).</summary>
    public static MappingPreset RolandVDrums { get; } = new("TD-07, TD-17, TD-27, TD-50, TD-50X, V71",
        new MappingProfile("Roland V-Drums",
        [
            new(new(DrumInstrument.Kick), [36]),
            new(new(DrumInstrument.Snare), [38]),
            new(new(DrumInstrument.Snare, Zone.Rim), [40]),
            new(new(DrumInstrument.Snare, Zone.CrossStick), [37]),
            // Bow and edge, open and closed; the pedal (CC 4) decides open or closed.
            new(new(DrumInstrument.HiHat), [42, 22, 46, 26], OpenNotes: [46, 26]),
            new(new(DrumInstrument.HiHatPedal), [44]),
            new(new(DrumInstrument.Tom1), [48, 50]),
            new(new(DrumInstrument.Tom2), [45, 47]),
            new(new(DrumInstrument.FloorTom), [43, 58, 41, 39]),
            new(new(DrumInstrument.Crash1), [49, 55, 57, 52]),
            new(new(DrumInstrument.Ride), [51, 59]),
            new(new(DrumInstrument.Ride, Zone.Bell), [53]),
        ]));

    /// <summary>Source: Alesis, Nitro and Surge Drum Module User Guide v1.2, Appendix "Pad MIDI Note Numbers" (p. 38).</summary>
    public static MappingPreset AlesisNitro { get; } = new("Nitro, Surge",
        new MappingProfile("Alesis Nitro / Surge",
        [
            new(new(DrumInstrument.Kick), [36]),
            new(new(DrumInstrument.Snare), [38]),
            new(new(DrumInstrument.Snare, Zone.Rim), [40]),
            new(new(DrumInstrument.HiHat), [42, 46, 23], OpenNotes: [46]), // closed, open, half-open
            new(new(DrumInstrument.HiHatPedal), [44, 21]), // pedal, splash
            new(new(DrumInstrument.Tom1), [48, 50]),
            new(new(DrumInstrument.Tom2), [45, 47]),
            new(new(DrumInstrument.FloorTom), [43, 58, 41, 39]),
            new(new(DrumInstrument.Crash1), [49, 57]),
            new(new(DrumInstrument.Ride), [51]),
        ]));

    /// <summary>Source: Alesis support, "Alesis Crimson Mesh Kit | Frequently Asked Questions", the default trigger MIDI note
    /// assignments.</summary>
    public static MappingPreset AlesisCrimson { get; } = new("Crimson (Crimson Mesh Kit)",
        new MappingProfile("Alesis Crimson",
        [
            new(new(DrumInstrument.Kick), [36]),
            new(new(DrumInstrument.Snare), [38]),
            new(new(DrumInstrument.Snare, Zone.Rim), [40]),
            new(new(DrumInstrument.HiHat), [42, 46], OpenNotes: [46]),
            new(new(DrumInstrument.HiHatPedal), [44, 21]), // pedal, splash
            new(new(DrumInstrument.Tom1), [48, 50]),
            new(new(DrumInstrument.Tom2), [45, 47]),
            new(new(DrumInstrument.FloorTom), [43, 58, 41, 39]),
            new(new(DrumInstrument.Crash1), [49, 55, 57, 52]),
            new(new(DrumInstrument.Ride), [51, 59]),
            new(new(DrumInstrument.Ride, Zone.Bell), [53]),
        ]));

    /// <summary>Source: Alesis support, "Alesis Crimson II Kit | Frequently Asked Questions" (and the chart in "Mapping the Crimson
    /// II Hi-Hat in Logic Pro X"), the default trigger MIDI note assignments. The hi-hat sends one note open and closed; the pedal
    /// (CC 4) decides.</summary>
    public static MappingPreset AlesisCrimsonII { get; } = new("Crimson II",
        new MappingProfile("Alesis Crimson II",
        [
            new(new(DrumInstrument.Kick), [36]),
            new(new(DrumInstrument.Snare), [38]),
            new(new(DrumInstrument.Snare, Zone.Rim), [40]),
            new(new(DrumInstrument.HiHat), [8]),
            new(new(DrumInstrument.HiHatPedal), [22, 23]), // pedal, splash
            new(new(DrumInstrument.Tom1), [50, 82]),
            new(new(DrumInstrument.Tom2), [47, 80]),
            new(new(DrumInstrument.FloorTom), [43, 75, 41, 73]),
            new(new(DrumInstrument.Crash1), [49, 57]), // the edges send the same notes
            new(new(DrumInstrument.Ride), [51, 59]),
            new(new(DrumInstrument.Ride, Zone.Bell), [53]),
        ]));

    /// <summary>Source: Yamaha, DTX402K / DTX432K / DTX452K MIDI Reference, "MIDI Note Numbers Assigned to Pads" (p. 2). The
    /// KP65's extra pad (57) is left out like other aux pads.</summary>
    public static MappingPreset YamahaDtx4 { get; } = new("DTX4 series (DTX402K, DTX432K, DTX452K)",
        new MappingProfile("Yamaha DTX4 series",
        [
            new(new(DrumInstrument.Kick), [36]),
            new(new(DrumInstrument.Snare), [38]),
            new(new(DrumInstrument.Snare, Zone.Rim), [40]),
            new(new(DrumInstrument.Snare, Zone.CrossStick), [37]),
            new(new(DrumInstrument.HiHat), [42, 46], OpenNotes: [46]),
            new(new(DrumInstrument.HiHatPedal), [44, 83]), // foot close, splash
            new(new(DrumInstrument.Tom1), [48]),
            new(new(DrumInstrument.Tom2), [47]),
            new(new(DrumInstrument.FloorTom), [43]),
            new(new(DrumInstrument.Crash1), [49]),
            new(new(DrumInstrument.Ride), [51]),
        ]));

    /// <summary>Source: Yamaha, DTX502 Reference Manual, "MIDI Note Numbers Assigned to Pads" (p. 11), preset kits 1 to 49. The
    /// snares-off notes count as the snare; pads 8 and 10 to 12 are left out like other aux pads.</summary>
    public static MappingPreset YamahaDtx5 { get; } = new("DTX5 series (DTX502 module)",
        new MappingProfile("Yamaha DTX5 series",
        [
            new(new(DrumInstrument.Kick), [36]),
            new(new(DrumInstrument.Snare), [38, 31]),
            new(new(DrumInstrument.Snare, Zone.Rim), [40, 34]),
            new(new(DrumInstrument.Snare, Zone.CrossStick), [37, 27]),
            new(new(DrumInstrument.HiHat), [42, 46, 78, 79, 85, 86], OpenNotes: [46, 78, 85]), // bow, edge, cup (PCY100)
            new(new(DrumInstrument.HiHatPedal), [44, 83]), // foot close, splash
            new(new(DrumInstrument.Tom1), [48]),
            new(new(DrumInstrument.Tom2), [47]),
            new(new(DrumInstrument.FloorTom), [43]),
            new(new(DrumInstrument.Crash1), [59, 49, 55]), // bow, edge, cup
            new(new(DrumInstrument.Ride), [51, 52]),
            new(new(DrumInstrument.Ride, Zone.Bell), [53]),
            new(new(DrumInstrument.Kick2), [35]), // with double bass on, from the hi-hat controller
        ]));

    /// <summary>Source: EFNOTE 3 / 5 / 7 series Reference Guide (Ver 1.1), "About the MIDI messages" (p. 12). Crash 3 (27, 28) is
    /// left out like a third crash elsewhere.</summary>
    public static MappingPreset Efnote { get; } = new("EFNOTE 3, 5, 7",
        new MappingProfile("EFNOTE",
        [
            new(new(DrumInstrument.Kick), [36]),
            new(new(DrumInstrument.Snare), [38]),
            new(new(DrumInstrument.Snare, Zone.Rim), [40]),
            new(new(DrumInstrument.Snare, Zone.CrossStick), [37]),
            new(new(DrumInstrument.HiHat), [42, 46, 22, 26], OpenNotes: [46, 26]),
            new(new(DrumInstrument.HiHatPedal), [44]),
            new(new(DrumInstrument.Tom1), [48, 50]),
            new(new(DrumInstrument.Tom2), [45, 47]),
            new(new(DrumInstrument.FloorTom), [43, 58, 41, 39]),
            new(new(DrumInstrument.Crash1), [49, 55, 54, 57, 52, 56]),
            new(new(DrumInstrument.Ride), [51, 59]),
            new(new(DrumInstrument.Ride, Zone.Bell), [53]),
        ]));

    /// <summary>Source: 2BOX DrumIt Five MKII manual (Operating System 1.36), "Channel overview" (p. 11): note names with C4 = 60.
    /// The hi-hat sends bow, edge and foot as A2, A#2, B2; open or closed comes from the hi-hat control.</summary>
    public static MappingPreset TwoBoxDrumItFive { get; } = new("DrumIt Five MKII",
        new MappingProfile("2box DrumIt Five MKII",
        [
            new(new(DrumInstrument.Kick), [36]),
            new(new(DrumInstrument.Snare), [41]),
            new(new(DrumInstrument.Snare, Zone.Rim), [42]),
            new(new(DrumInstrument.HiHat), [45, 46]), // bow, edge
            new(new(DrumInstrument.HiHatPedal), [47]),
            new(new(DrumInstrument.Tom1), [50, 51]),
            new(new(DrumInstrument.Tom2), [53, 54]),
            new(new(DrumInstrument.FloorTom), [57, 58, 60, 61]),
            new(new(DrumInstrument.Crash1), [65, 64, 66, 77, 76, 78]), // cymbal 1 and 3: bow, bell, edge
            new(new(DrumInstrument.Ride), [72, 73]), // cymbal 2: bow, edge
            new(new(DrumInstrument.Ride, Zone.Bell), [71]),
        ]));

    /// <summary>Source: Toontrack, Superior Drummer 3 "MIDI Mapping Layout" (printed from the plug-in: Help → Show MIDI Mapping
    /// Layout), #230. For a kit set to the plug-in's default map, e.g. when it plays the kit as a VST3 instrument (#110). Every
    /// articulation counts as its drum (off-centre, edge, roll, flam and muted hits as the snare; rimshot and rim only as the tom);
    /// racktom 3 is tom 2 as in General MIDI, both floor toms the floor tom, cymbals 1–5 the crash; mute hits (chokes), the brush swirls
    /// and brush triggers are left out. Each voice's first note is the one the song's drums are sent on (36, 38, 40, 37, 42 and 46, 44,
    /// 48, 47, 43, 49, 51, 53).</summary>
    public static MappingPreset SuperiorDrummer3 { get; } = new("Superior Drummer 3’s default MIDI map (for a kit set to it)",
        new MappingProfile("Superior Drummer 3",
        [
            new(new(DrumInstrument.Kick), [36, 35, 34]), // open, hit, open
            new(new(DrumInstrument.Snare), [38, 125, 33, 39, 68, 70, 69, 6]), // center, off center, edge, closed roll, muted, muted accent, flam, zone trigger
            new(new(DrumInstrument.Snare, Zone.Rim), [40, 71]), // rimshot, rim only
            new(new(DrumInstrument.Snare, Zone.CrossStick), [37, 76]),
            new(new(DrumInstrument.HiHat),
            [
                42, 11, 61, 22, 63, 62, 119, // closed tip, closed edge, tight tip and edge, closed bell
                8, 7, 9, 19, 18, 20, 65, // tip, edge, bell and shaft triggers (the pedal decides), sequenced hits
                46, 64, 24, 25, 26, 60, // open edge 2, 0, 1, 2, 3, 4
                12, 13, 14, 15, 16, 17, // open tip 0–5
                120, 121, 122, 123, 124, // open bell 0–4
            ], OpenNotes: [46, 64, 24, 25, 26, 60, 12, 13, 14, 15, 16, 17, 120, 121, 122, 123, 124]),
            new(new(DrumInstrument.HiHatPedal), [44, 21, 10, 23]), // closed pedal, open pedal
            new(new(DrumInstrument.Tom1), [48, 82, 81]), // racktom 1: center, rimshot, rim only
            new(new(DrumInstrument.Tom2), [47, 80, 79, 45, 78, 77]), // racktoms 2 and 3
            new(new(DrumInstrument.FloorTom), [43, 75, 74, 41, 73, 72]), // floortoms 1 and 2
            new(new(DrumInstrument.Crash1),
            [
                49, 27, 28, 89, 90, 91, 92, 93, // cymbal 2: crash, bow tip, bell shank, bow tip, bell shank, crash, bow shank, bell tip
                84, 85, 86, 87, 88, // cymbal 1
                57, 31, 32, 101, 102, 103, 104, 105, // cymbal 4
                55, 96, 97, 98, 99, 100, // cymbal 3
                52, 108, 109, 110, 111, 112, // cymbal 5
            ]),
            new(new(DrumInstrument.Ride), [51, 113, 29, 116, 59, 115]), // bow tip, bow shank, edge
            new(new(DrumInstrument.Ride, Zone.Bell), [53, 114, 30, 117]), // bell shank, bell tip
        ]));

    public static IReadOnlyList<MappingPreset> All { get; } =
        [RolandVDrums, AlesisNitro, AlesisCrimson, AlesisCrimsonII, YamahaDtx4, YamahaDtx5, Efnote, TwoBoxDrumItFive, SuperiorDrummer3];
}
